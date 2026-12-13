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
    });

    public PageOptions ToPageOptions() => new(
        PageOrientation switch { "portrait" => PageOrientationChoice.Portrait, "landscape" => PageOrientationChoice.Landscape, _ => PageOrientationChoice.Keep },
        PageFit switch { "width" => PageFitChoice.Width, "page" => PageFitChoice.Page, _ => PageFitChoice.Keep },
        PaperSize switch { "a4" => PaperChoice.A4, "a3" => PaperChoice.A3, "letter" => PaperChoice.Letter, _ => PaperChoice.Keep });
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
public sealed record ImageOptions(int? MaxSide = null, int? Quality = null)
{
    public const int Normal = 80, Small = 65;
    public static readonly ImageOptions Default = new();
    /// <summary>Changes the picture itself, so even the same format is worth writing again.</summary>
    public bool Active => MaxSide is > 0 || Quality is not null;
}
