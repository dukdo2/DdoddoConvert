using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace DdoddoConvert.Core.Engines;

/// <summary>
/// Optional: used only when ffmpeg.exe is next to the program (ffmpeg\ffmpeg.exe) or on PATH.
/// Covers every audio/video format in the catalog.
/// </summary>
public sealed partial class FfmpegEngine : IEngine
{
    readonly Lazy<string?> exe;

    public FfmpegEngine(string? explicitPath = null) =>
        exe = new(() => explicitPath is not null ? (File.Exists(explicitPath) ? explicitPath : null) : Find());

    public string? ExePath => exe.Value;
    public bool IsAvailable => exe.Value is not null;

    static string? Find()
    {
        var baseDir = AppContext.BaseDirectory;
        foreach (var p in new[] { Path.Combine(baseDir, "ffmpeg", "ffmpeg.exe"), Path.Combine(baseDir, "ffmpeg.exe") })
            if (File.Exists(p)) return p;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim('"'), "ffmpeg.exe");
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    /// <summary>Size preset for the next video conversions (set by the window before a batch).</summary>
    public VideoOptions Options { get; set; } = VideoOptions.Default;

    public bool CanConvert(FileFormat from, FileFormat to) => IsAvailable && (from.Category, to.Category) switch
    {
        (Category.Audio, Category.Audio) => from != to && FormatCatalog.AudioOut.Contains(to.Id),
        // The same video format is allowed when a smaller size is chosen: that is how a video gets smaller.
        (Category.Video, Category.Video) => FormatCatalog.VideoOut.Contains(to.Id) && (from != to || Options.Active),
        (Category.Video, Category.Audio) => FormatCatalog.AudioOut.Contains(to.Id),   // the sound of a video ("-vn")
        (Category.Video, Category.Image) => to.Id == "gif",                            // an animated picture
        _ => false,
    };

    /// <summary>Longest GIF made from a video, in seconds (a GIF grows very large otherwise).</summary>
    internal const int MaxGifSeconds = 30;

    /// <summary>The ffmpeg arguments of one conversion.</summary>
    internal static List<string> BuildArgs(string input, FileFormat to, string output, VideoOptions options)
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-n", "-i", input };
        if (to.Id == "gif")
        {
            // A palette made from the video itself keeps the colours; 12 pictures a second and at most 480 lines
            // (or the chosen size) keep the file at a size that can be shared.
            int h = options.MaxHeight > 0 ? options.MaxHeight : 480;
            args.AddRange(["-t", MaxGifSeconds.ToString(CultureInfo.InvariantCulture), "-an", "-vf",
                $"fps=12,scale=-2:'min({h},ih)':flags=lanczos,split[s0][s1];[s0]palettegen=stats_mode=diff[p];[s1][p]paletteuse=dither=bayer:bayer_scale=5",
                "-loop", "0"]);
        }
        else
        {
            args.AddRange(["-map_metadata", "0"]);
            if (to.Category == Category.Video) args.AddRange(["-map", "0:v:0", "-map", "0:a?"]);
            var codec = Codec(to);
            if (to.Category == Category.Video && options.Active) codec = Smaller(codec, options.Size);
            if (to.Category == Category.Video && options.MaxHeight > 0)
                args.AddRange(["-vf", $"scale=-2:'min({options.MaxHeight},ih)'"]);
            args.AddRange(codec);
        }
        args.AddRange(["-progress", "pipe:1", "-nostats", output]);
        return args;
    }

    /// <summary>The codec settings with a stronger compression for the smaller sizes.</summary>
    static string[] Smaller(string[] codec, VideoSizeChoice size)
    {
        bool very = size == VideoSizeChoice.Small480;
        var c = (string[])codec.Clone();
        void Set(string key, string normal, string veryValue)
        {
            int i = Array.IndexOf(c, key);
            if (i >= 0 && i + 1 < c.Length) c[i + 1] = very ? veryValue : normal;
        }
        Set("-crf", c.Contains("libvpx-vp9") ? "36" : "25", c.Contains("libvpx-vp9") ? "40" : "28");
        Set("-q:v", "5", "7");
        if (c.Contains("wmv2")) Set("-b:v", "2M", "1M");
        return c;
    }

    internal static string[] Codec(FileFormat to) => to.Id switch
    {
        "mp3" => ["-vn", "-c:a", "libmp3lame", "-q:a", "2"],
        "wav" => ["-vn", "-c:a", "pcm_s16le"],
        "m4a" => ["-vn", "-c:a", "aac", "-b:a", "192k"],
        "flac" => ["-vn", "-c:a", "flac"],
        "wma" => ["-vn", "-c:a", "wmav2", "-b:a", "192k"],
        "ogg" => ["-vn", "-c:a", "libvorbis", "-q:a", "5"],
        "opus" => ["-vn", "-c:a", "libopus", "-b:a", "128k"],
        "mp4" or "mov" => ["-c:v", "libx264", "-crf", "20", "-preset", "medium", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart"],
        "mkv" => ["-c:v", "libx264", "-crf", "20", "-preset", "medium", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k"],
        "webm" => ["-c:v", "libvpx-vp9", "-crf", "32", "-b:v", "0", "-row-mt", "1", "-c:a", "libopus", "-b:a", "128k"],
        "avi" => ["-c:v", "mpeg4", "-q:v", "3", "-c:a", "libmp3lame", "-q:a", "2"],
        "wmv" => ["-c:v", "wmv2", "-b:v", "4M", "-c:a", "wmav2", "-b:a", "192k"],
        _ => throw new ArgumentException(to.Id),
    };

    public async Task<IReadOnlyList<string>?> ConvertAsync(string input, FileFormat from, string output, FileFormat to, IProgress<double>? progress, CancellationToken ct)
    {
        var args = BuildArgs(input, to, output, Options);
        var (code, err) = await RunAsync(args, progress, ct);
        if (code != 0)
            throw new ConversionException(Loc.Get("ffmpeg.convertFail", LastLine(err)));
        return null;
    }

    public async Task VerifyAsync(string output, FileFormat to, CancellationToken ct)
    {
        // Decode the first seconds; a broken file makes ffmpeg exit with an error.
        var (code, err) = await RunAsync(["-hide_banner", "-nostdin", "-v", "error", "-t", "3", "-i", output, "-f", "null", "-"], null, ct);
        if (code != 0) throw new ConversionException(Loc.Get("ffmpeg.reopenFail", LastLine(err)));
    }

    static string LastLine(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";

    async Task<(int code, string stderr)> RunAsync(IEnumerable<string> args, IProgress<double>? progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe.Value!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi) ?? throw new ConversionException(Loc.Get("ffmpeg.startFail"));
        var err = new System.Text.StringBuilder();
        TimeSpan total = TimeSpan.Zero;
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (err) { if (err.Length < 64 * 1024) err.AppendLine(e.Data); }
            var m = DurationRx().Match(e.Data);
            if (m.Success && total == TimeSpan.Zero)
                TimeSpan.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out total);
        };
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null || progress is null || total <= TimeSpan.Zero) return;
            if (e.Data.StartsWith("out_time_us=") && long.TryParse(e.Data.AsSpan(12), out var us) && us > 0)
                progress.Report(Math.Clamp(us / (total.TotalMilliseconds * 1000.0), 0, 1));
        };
        proc.BeginErrorReadLine();
        proc.BeginOutputReadLine();
        try { await proc.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { proc.Kill(true); } catch { }
            await proc.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        lock (err) return (proc.ExitCode, err.ToString());
    }

    [GeneratedRegex(@"Duration:\s*(\d+:\d+:\d+(?:\.\d+)?)")]
    private static partial Regex DurationRx();
}
