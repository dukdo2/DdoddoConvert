using System.Text.Json;

namespace DdoddoConvert.Core;

/// <summary>Choices remembered between runs (on this PC only).</summary>
public sealed class AppSettings
{
    /// <summary>Last output format per kind of file ("Image" -> "webp").</summary>
    public Dictionary<string, string> LastTarget { get; set; } = [];
    public string? OtherFolder { get; set; }
    public bool UseOtherFolder { get; set; }
    public bool KeepFolders { get; set; } = true;
    public bool CombinePdf { get; set; } = true;
    /// <summary>Longest side of converted pictures in pixels; 0 keeps the size.</summary>
    public int ImageMaxSide { get; set; }
    /// <summary>"high", "normal" or "small" for JPG, WEBP and AVIF.</summary>
    public string ImageQuality { get; set; } = "high";
    /// <summary>Excel to PDF: "keep", "portrait" or "landscape".</summary>
    public string PageOrientation { get; set; } = "keep";
    /// <summary>Excel to PDF: "keep", "width" (all columns on one page wide) or "page" (each sheet on one page).</summary>
    public string PageFit { get; set; } = "keep";
    /// <summary>Excel to PDF: "keep", "a4", "a3" or "letter".</summary>
    public string PaperSize { get; set; } = "keep";
    /// <summary>Pictures: remove location, camera and other hidden information.</summary>
    public bool StripMetadata { get; set; }
    /// <summary>Pictures: make the background transparent (local AI model, downloaded on first use).</summary>
    public bool RemoveBackground { get; set; }
    /// <summary>Colours of the window: "system" (follow Windows), "light" or "dark".</summary>
    public string ThemeMode { get; set; } = "system";
    /// <summary>Videos: "keep", "720" (small) or "480" (very small).</summary>
    public string VideoSize { get; set; } = "keep";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        return new();
    }

    /// <summary>Writes a new file and then swaps it in, so a crash never leaves half a file.</summary>
    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public ImageOptions ToImageOptions() => new(ImageMaxSide > 0 ? ImageMaxSide : null, ImageQuality switch
    {
        "normal" => ImageOptions.Normal,
        "small" => ImageOptions.Small,
        _ => null,
    }, StripMetadata, RemoveBackground);

    public VideoOptions ToVideoOptions() => new(VideoSize switch { "720" => VideoSizeChoice.Small720, "480" => VideoSizeChoice.Small480, _ => VideoSizeChoice.Keep });

    public PageOptions ToPageOptions() => new(
        PageOrientation switch { "portrait" => PageOrientationChoice.Portrait, "landscape" => PageOrientationChoice.Landscape, _ => PageOrientationChoice.Keep },
        PageFit switch { "width" => PageFitChoice.Width, "page" => PageFitChoice.Page, _ => PageFitChoice.Keep },
        PaperSize switch { "a4" => PaperChoice.A4, "a3" => PaperChoice.A3, "letter" => PaperChoice.Letter, _ => PaperChoice.Keep });
}

/// <summary>The window colour choices kept in <see cref="AppSettings.ThemeMode"/>.</summary>
public static class ThemeModes
{
    public const string System = "system", Light = "light", Dark = "dark";

    /// <summary>Anything unknown (an old or edited settings file) means following Windows.</summary>
    public static string Normalize(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        Light => Light,
        Dark => Dark,
        _ => System,
    };

    /// <summary>True when the dark colours are to be used; <paramref name="systemIsDark"/> is only asked for when following Windows.</summary>
    public static bool IsDark(string? mode, Func<bool> systemIsDark) => Normalize(mode) switch
    {
        Dark => true,
        Light => false,
        _ => systemIsDark(),
    };
}

public enum PageOrientationChoice { Keep, Portrait, Landscape }
public enum PageFitChoice { Keep, Width, Page }
public enum PaperChoice { Keep, A4, A3, Letter }

/// <summary>Page setup applied to every sheet before an Excel workbook is saved as PDF. Keep leaves the workbook's own setting.</summary>
public sealed record PageOptions(
    PageOrientationChoice Orientation = PageOrientationChoice.Keep,
    PageFitChoice Fit = PageFitChoice.Keep,
    PaperChoice Paper = PaperChoice.Keep)
{
    public static readonly PageOptions Default = new();
    public bool Active => Orientation != PageOrientationChoice.Keep || Fit != PageFitChoice.Keep || Paper != PaperChoice.Keep;
}

/// <summary>Size and quality of converted pictures. Null keeps the picture's size / uses the format's default quality.</summary>
public sealed record ImageOptions(int? MaxSide = null, int? Quality = null, bool StripMetadata = false, bool RemoveBackground = false)
{
    public const int Normal = 80, Small = 65;
    public static readonly ImageOptions Default = new();
    /// <summary>Changes the picture itself, so even the same format is worth writing again.</summary>
    public bool Active => MaxSide is > 0 || Quality is not null || StripMetadata || RemoveBackground;
}

public enum VideoSizeChoice { Keep, Small720, Small480 }

/// <summary>Size and quality preset of converted videos: original, small (720p) or very small (480p). Needs ffmpeg.</summary>
public sealed record VideoOptions(VideoSizeChoice Size = VideoSizeChoice.Keep)
{
    public static readonly VideoOptions Default = new();
    /// <summary>Makes the file smaller, so even the same format is worth writing again.</summary>
    public bool Active => Size != VideoSizeChoice.Keep;
    /// <summary>Tallest picture in pixels (0 = as is).</summary>
    public int MaxHeight => Size switch { VideoSizeChoice.Small720 => 720, VideoSizeChoice.Small480 => 480, _ => 0 };
}
