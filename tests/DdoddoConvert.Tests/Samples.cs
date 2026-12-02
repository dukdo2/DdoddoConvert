using System.Security.Cryptography;
using DdoddoConvert.Core;
using ImageMagick;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Storage;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DdoddoConvert.Tests;

/// <summary>Makes the input files for the tests (outside OneDrive), once per run.</summary>
static class Samples
{
    public static readonly string Root = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA")!, "DdoddoConvert.build", "testdata");
    public static readonly string In = Path.Combine(Root, "in");
    public static readonly string Out = Path.Combine(Root, "out");
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<string>>> made = new();

    static Samples()
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, true);
        Directory.CreateDirectory(In);
        Directory.CreateDirectory(Out);
    }

    public static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>A sample file of the given format; other formats are made by converting a base sample.</summary>
    public static async Task<string> Get(string id)
    {
        // Lazy per format (no global lock: making one sample may need another, e.g. mp4 needs wav).
        return await made.GetOrAdd(id, k => new Lazy<Task<string>>(() => Make(k))).Value;
    }

    static async Task<string> Make(string id)
    {
        var f = FormatCatalog.Get(id);
        string path = Path.Combine(In, "sample 샘플" + f.OutputExtension);
        switch (id)
        {
            case "png": MakePng(path); return path;
            case "gif": MakeAnimatedGif(path); return path;
            case "wav": MakeWav(path, 2.0); return path;
            case "mp4": await MakeMp4(path); return path;
            case "docx": Office.MakeDocx(path); return path;
            case "xlsx": Office.MakeXlsx(path); return path;
            case "csv":
                File.WriteAllText(path, "이름,점수\n가나다,10\nabc,20\n", new System.Text.UTF8Encoding(false));
                return path;
            case "pptx": Office.MakePptx(path); return path;
            case "hwp": HangulSamples.MakeHwp(path, File.ReadAllBytes(await Get("png"))); return path;
            case "hwpx": HangulSamples.MakeHwpx(path, File.ReadAllBytes(await Get("png"))); return path;
        }
        // Everything else: convert from the base sample of its category with the app's own engines.
        string baseId = f.Category switch
        {
            Category.Image => "png",
            Category.Audio => "wav",
            Category.Video => "mp4",
            _ => f.Family switch { DocFamily.Word => "docx", DocFamily.Excel => "xlsx", _ => "pptx" },
        };
        if (f.Category == Category.Image && id is "heic")
        {
            // Magick.NET reads HEIC but cannot write it: use the Windows HEIF encoder (needs the HEIF/HEVC extensions).
            await MakeHeicWithWindows(await Get("png"), path);
            return path;
        }
        var src = await Get(baseId);
        var r = await new Converter().ConvertAsync(src, FormatCatalog.Get(baseId), f, In);
        if (!r.Success) throw new InvalidOperationException($"sample {id}: {r.Message}");
        var final = Path.Combine(In, "sample 샘플" + f.OutputExtension);
        if (r.Output != final) File.Move(r.Output!, final);
        return final;
    }

    static async Task MakeHeicWithWindows(string png, string path)
    {
        using var input = await (await StorageFile.GetFileFromPathAsync(png)).OpenReadAsync();
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(input);
        var bitmap = await decoder.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(path)!);
        var file = await folder.CreateFileAsync(Path.GetFileName(path), CreationCollisionOption.ReplaceExisting);
        using var output = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.HeifEncoderId, output);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
    }

    static void MakePng(string path)
    {
        using var img = new MagickImage("gradient:red-blue", 320, 200);
        img.Alpha(AlphaAction.Set);
        // Transparent corner, so alpha handling is exercised.
        img.Draw(new ImageMagick.Drawing.Drawables().FillColor(MagickColors.Transparent).Rectangle(0, 0, 80, 60));
        img.Write(path, MagickFormat.Png);
    }

    static void MakeAnimatedGif(string path)
    {
        using var frames = new MagickImageCollection();
        foreach (var c in new[] { MagickColors.Red, MagickColors.Green, MagickColors.Blue })
        {
            var fr = new MagickImage(c, 64, 64) { AnimationDelay = 20 };
            frames.Add(fr);
        }
        frames.Write(path, MagickFormat.Gif);
    }

    public static void MakeWav(string path, double seconds)
    {
        const int rate = 44100, ch = 2;
        int n = (int)(rate * seconds);
        using var w = new BinaryWriter(File.Create(path));
        int data = n * ch * 2;
        w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)ch); w.Write(rate);
        w.Write(rate * ch * 2); w.Write((short)(ch * 2)); w.Write((short)16);
        w.Write("data"u8); w.Write(data);
        for (int i = 0; i < n; i++)
        {
            short s = (short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 8000);
            w.Write(s); w.Write(s);
        }
    }

    static async Task MakeMp4(string path)
    {
        var comp = new MediaComposition();
        comp.Clips.Add(MediaClip.CreateFromColor(Windows.UI.Color.FromArgb(255, 30, 120, 200), TimeSpan.FromSeconds(2)));
        var wav = await Get("wav");
        var audio = await BackgroundAudioTrack.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(wav));
        comp.BackgroundAudioTracks.Add(audio);
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(path)!);
        var file = await folder.CreateFileAsync(Path.GetFileName(path), CreationCollisionOption.ReplaceExisting);
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Vga);
        var result = await comp.RenderToFileAsync(file, MediaTrimmingPreference.Fast, profile);
        if (result != Windows.Media.Transcoding.TranscodeFailureReason.None) throw new InvalidOperationException("mp4 sample: " + result);
    }
}
