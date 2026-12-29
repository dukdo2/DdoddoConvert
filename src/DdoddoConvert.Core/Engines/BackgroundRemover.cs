using System.Buffers;
using ImageMagick;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace DdoddoConvert.Core.Engines;

/// <summary>A grey picture the size of the model's output: 255 keeps a pixel, 0 makes it transparent.</summary>
public sealed record BackgroundMask(int Width, int Height, byte[] Alpha);

/// <summary>Tells which parts of a picture are the subject. The real one runs a model; tests give a fixed answer.</summary>
public interface IBackgroundMaskProvider
{
    BackgroundMask CreateMask(IMagickImage<byte> image, CancellationToken ct);
}

/// <summary>
/// Makes the background of a picture transparent. The mask comes from a small saliency model (U2-Net, "u2netp",
/// about 4.6 MB) run by ONNX Runtime on this PC; the picture never leaves it. The model file is not part of the
/// installer: it is downloaded once, the first time the option is used, and kept in the program's data folder.
/// </summary>
public static class BackgroundRemover
{
    static readonly object lifecycleGate = new();
    static int inFlight;
    static Timer? unloadTimer;
    static TimeSpan sessionIdleTimeout = TimeSpan.FromSeconds(120);

    /// <summary>How long an unused ONNX session remains loaded. Set to <see cref="Timeout.InfiniteTimeSpan"/> to disable idle unloading.</summary>
    public static TimeSpan SessionIdleTimeout
    {
        get { lock (lifecycleGate) return sessionIdleTimeout; }
        set
        {
            if (value < TimeSpan.Zero && value != Timeout.InfiniteTimeSpan) throw new ArgumentOutOfRangeException(nameof(value));
            lock (lifecycleGate)
            {
                sessionIdleTimeout = value;
                ScheduleUnloadLocked();
            }
        }
    }

    /// <summary>Whether the ONNX model session is currently loaded.</summary>
    public static bool IsSessionLoaded => OnnxMaskProvider.IsSessionLoaded;

    /// <summary>Unloads the ONNX model immediately when no background removal is running; safe to call repeatedly.</summary>
    public static void UnloadSession()
    {
        lock (lifecycleGate)
        {
            unloadTimer?.Dispose();
            unloadTimer = null;
            if (inFlight == 0) OnnxMaskProvider.UnloadSession();
        }
    }

    static void BeginRemoval()
    {
        lock (lifecycleGate)
        {
            unloadTimer?.Dispose();
            unloadTimer = null;
            inFlight++;
        }
    }

    static void EndRemoval()
    {
        lock (lifecycleGate)
        {
            inFlight--;
            if (inFlight == 0) ScheduleUnloadLocked();
        }
    }

    static void ScheduleUnloadLocked()
    {
        unloadTimer?.Dispose();
        unloadTimer = null;
        if (inFlight != 0 || sessionIdleTimeout == Timeout.InfiniteTimeSpan || !IsSessionLoaded) return;
        unloadTimer = new Timer(_ => UnloadSession(), null, sessionIdleTimeout, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Said before a long step (the download, loading the model), so the window can show it.</summary>
    public static event Action<string>? Notice;
    internal static void Say(string text) => Notice?.Invoke(text);

    /// <summary>The mask source used by <see cref="ImageEngine"/>; replaced in tests.</summary>
    public static IBackgroundMaskProvider Provider { get; set; } = new OnnxMaskProvider();

    /// <summary>Writes the mask into the picture's transparency. A picture that was already partly transparent stays so.</summary>
    public static void Apply(IMagickImage<byte> img, BackgroundMask mask)
    {
        if (mask.Width <= 0 || mask.Height <= 0 || mask.Alpha.Length != mask.Width * mask.Height)
            throw new ConversionException(Loc.Get("bg.badMask"));
        if (img.Width == 0 || img.Height == 0) return;

        using var grey = new MagickImage();
        grey.ReadPixels(mask.Alpha, new PixelReadSettings((uint)mask.Width, (uint)mask.Height, StorageType.Char, "I"));
        grey.Resize(new MagickGeometry(img.Width, img.Height) { IgnoreAspectRatio = true });
        grey.ColorSpace = ColorSpace.Gray;

        if (img.HasAlpha)
        {
            // Keep what was already see-through: the two transparencies multiply.
            using var old = img.Clone();
            old.Alpha(AlphaAction.Extract);
            old.ColorSpace = ColorSpace.Gray;
            grey.Composite(old, CompositeOperator.Multiply);
        }
        img.Alpha(AlphaAction.Set);
        img.Composite(grey, CompositeOperator.CopyAlpha);
    }

    /// <summary>The picture, with its background made transparent by <see cref="Provider"/>.</summary>
    public static void Remove(IMagickImage<byte> img, CancellationToken ct)
    {
        BeginRemoval();
        try { Apply(img, Provider.CreateMask(img, ct)); }
        finally { EndRemoval(); }
    }
}

/// <summary>Runs the u2netp model through ONNX Runtime; fetches the model file the first time.</summary>
public sealed class OnnxMaskProvider : IBackgroundMaskProvider
{
    public const string ModelFileName = "u2netp.onnx";
    public const string ModelUrl = "https://github.com/danielgatis/rembg/releases/download/v0.0.0/u2netp.onnx";
    const int Side = 320;
    const long MinBytes = 1_000_000, MaxBytes = 100_000_000;

    /// <summary>Where the model is kept: %LOCALAPPDATA%\DdoddoConvert\models.</summary>
    public static string ModelFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DdoddoConvert", "models");

    public static string ModelPath => Path.Combine(ModelFolder, ModelFileName);
    public static bool IsModelReady => IsPlausible(ModelPath);

    static readonly object gate = new();
    static InferenceSession? session;
    static string? sessionPath;

    internal static bool IsSessionLoaded { get { lock (gate) return session is not null; } }

    internal static void UnloadSession()
    {
        lock (gate)
        {
            session?.Dispose();
            session = null;
            sessionPath = null;
        }
    }

    static bool IsPlausible(string path)
    {
        try { var len = new FileInfo(path).Length; return len is >= MinBytes and <= MaxBytes; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public BackgroundMask CreateMask(IMagickImage<byte> image, CancellationToken ct)
    {
        var s = GetSession(ct);
        ct.ThrowIfCancellationRequested();
        // The input plane is borrowed from a shared pool instead of a new 1.2 MB array for every picture.
        var input = ArrayPool<float>.Shared.Rent(InputLength);
        try
        {
            Preprocess(image, input);
            var name = s.InputMetadata.Keys.First();
            var tensor = new DenseTensor<float>(input.AsMemory(0, InputLength), [1, 3, Side, Side]);
            lock (gate)   // one picture at a time: the session is shared and uses all cores already
            {
                using var results = s.Run([NamedOnnxValue.CreateFromTensor(name, tensor)]);
                // Read the answer where it lies (no copy into a new array).
                var output = results.First().AsTensor<float>();
                return new BackgroundMask(Side, Side, output is DenseTensor<float> dense ? ToMask(dense.Buffer.Span) : ToMask(output.ToArray()));
            }
        }
        catch (OnnxRuntimeException ex) { throw new ConversionException(Loc.Get("bg.runFail"), ex); }
        finally { ArrayPool<float>.Shared.Return(input); }
    }

    const int InputLength = 3 * Side * Side;

    /// <summary>320x320, RGB, each channel scaled by the picture's brightest value and then (v - mean) / deviation, planes in order R, G, B.</summary>
    internal static float[] Preprocess(IMagickImage<byte> image)
    {
        var data = new float[InputLength];
        Preprocess(image, data);
        return data;
    }

    /// <summary>Same, written into a buffer of at least 3 x 320 x 320 values (which may be larger and need not be empty).</summary>
    internal static void Preprocess(IMagickImage<byte> image, float[] destination)
    {
        using var small = image.Clone();
        if (small.ColorSpace == ColorSpace.CMYK) small.TransformColorSpace(ColorProfiles.SRGB);
        if (small.HasAlpha)
        {
            small.BackgroundColor = MagickColors.White;
            small.Alpha(AlphaAction.Remove);
        }
        small.Resize(new MagickGeometry(Side, Side) { IgnoreAspectRatio = true });
        using var pixels = small.GetPixels();
        var rgb = pixels.ToByteArray(PixelMapping.RGB) ?? throw new ConversionException(Loc.Get("img.readFail"));
        Normalize(rgb, destination);
    }

    internal static float[] Normalize(byte[] rgb)
    {
        var data = new float[InputLength];
        Normalize(rgb, data);
        return data;
    }

    internal static void Normalize(byte[] rgb, float[] data)
    {
        int n = Side * Side;
        if (data.Length < n * 3) throw new ArgumentException("buffer too small", nameof(data));
        if (rgb.Length < n * 3) throw new ConversionException(Loc.Get("img.readFail"));
        float max = 1;
        for (int i = 0; i < n * 3; i++) if (rgb[i] > max) max = rgb[i];
        ReadOnlySpan<float> mean = [0.485f, 0.456f, 0.406f];
        ReadOnlySpan<float> dev = [0.229f, 0.224f, 0.225f];
        for (int i = 0; i < n; i++)
            for (int c = 0; c < 3; c++)
                data[c * n + i] = (rgb[i * 3 + c] / max - mean[c]) / dev[c];
    }

    /// <summary>The model's answer, stretched to 0-255 (its own lowest value becomes 0, its highest 255).</summary>
    internal static byte[] ToMask(float[] output) => ToMask(output.AsSpan());

    internal static byte[] ToMask(ReadOnlySpan<float> output)
    {
        if (output.Length < Side * Side) throw new ConversionException(Loc.Get("bg.badOutput"));
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = 0; i < Side * Side; i++)
        {
            if (float.IsNaN(output[i])) throw new ConversionException(Loc.Get("bg.badOutput"));
            lo = Math.Min(lo, output[i]);
            hi = Math.Max(hi, output[i]);
        }
        float range = hi - lo;
        var mask = new byte[Side * Side];
        if (range <= 1e-6f) return mask;
        for (int i = 0; i < mask.Length; i++) mask[i] = (byte)Math.Clamp((output[i] - lo) / range * 255f + 0.5f, 0f, 255f);
        return mask;
    }

    InferenceSession GetSession(CancellationToken ct)
    {
        lock (gate)
        {
            var path = ModelPath;
            if (session is not null && sessionPath == path) return session;
            if (!IsPlausible(path)) Download(path, ct);
            BackgroundRemover.Say(Loc.Get("bg.loading"));
            try
            {
                session?.Dispose();
                session = new InferenceSession(path);
                sessionPath = path;
                return session;
            }
            catch (OnnxRuntimeException ex)
            {
                // A damaged download: remove it so the next try fetches it again.
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw new ConversionException(Loc.Get("bg.openFail"), ex);
            }
        }
    }

    static void Download(string path, CancellationToken ct)
    {
        BackgroundRemover.Say(Loc.Get("bg.downloading"));
        var part = path + ".part";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DdoddoConvert");
            using (var response = http.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, ct).GetAwaiter().GetResult())
            {
                response.EnsureSuccessStatusCode();
                using var src = response.Content.ReadAsStream(ct);
                using var dst = new FileStream(part, FileMode.Create, FileAccess.Write);
                src.CopyTo(dst);
            }
            if (!IsPlausible(part)) throw new ConversionException(Loc.Get("bg.badFile"));
            File.Move(part, path, overwrite: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            throw new ConversionException(Loc.Get("bg.downloadFail"), ex);
        }
        finally
        {
            try { File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
