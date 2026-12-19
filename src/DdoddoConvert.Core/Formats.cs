namespace DdoddoConvert.Core;

public enum Category { Image, Audio, Video, Document }

/// <summary>Which Office program reads a document format (decides the outputs it can have).</summary>
public enum DocFamily { None, Word, Excel, PowerPoint, Hangul }

public sealed record FileFormat(string Id, string Name, Category Category, string[] Extensions, DocFamily Family = DocFamily.None)
{
    /// <summary>Extension written for outputs, with the dot (".jpg").</summary>
    public string OutputExtension => "." + Extensions[0];
    public override string ToString() => Id;
}

public static class FormatCatalog
{
    static FileFormat F(string id, string name, Category c, params string[] ext) => new(id, name, c, ext);
    static FileFormat D(string id, string name, DocFamily fam, params string[] ext) => new(id, name, Category.Document, ext, fam);

    public static readonly IReadOnlyList<FileFormat> All =
    [
        F("png", "PNG", Category.Image, "png"),
        F("jpg", "JPG", Category.Image, "jpg", "jpeg", "jpe", "jfif"),
        F("webp", "WEBP", Category.Image, "webp"),
        F("bmp", "BMP", Category.Image, "bmp", "dib"),
        F("gif", "GIF", Category.Image, "gif"),
        F("tiff", "TIFF", Category.Image, "tiff", "tif"),
        F("ico", "ICO", Category.Image, "ico"),
        F("heic", "HEIC", Category.Image, "heic", "heif"),
        F("avif", "AVIF", Category.Image, "avif"),

        F("mp3", "MP3", Category.Audio, "mp3"),
        F("wav", "WAV", Category.Audio, "wav"),
        F("m4a", "M4A", Category.Audio, "m4a"),
        F("aac", "AAC", Category.Audio, "aac"),
        F("flac", "FLAC", Category.Audio, "flac"),
        F("wma", "WMA", Category.Audio, "wma"),
        F("ogg", "OGG", Category.Audio, "ogg", "oga"),
        F("opus", "OPUS", Category.Audio, "opus"),

        F("mp4", "MP4", Category.Video, "mp4"),
        F("mov", "MOV", Category.Video, "mov"),
        F("m4v", "M4V", Category.Video, "m4v"),
        F("avi", "AVI", Category.Video, "avi"),
        F("mkv", "MKV", Category.Video, "mkv"),
        F("wmv", "WMV", Category.Video, "wmv"),
        F("webm", "WEBM", Category.Video, "webm"),

        D("docx", "DOCX", DocFamily.Word, "docx"),
        D("doc", "DOC", DocFamily.Word, "doc"),
        D("rtf", "RTF", DocFamily.Word, "rtf"),
        D("odt", "ODT", DocFamily.Word, "odt"),
        D("txt", "TXT", DocFamily.Word, "txt"),
        D("pdf", "PDF", DocFamily.Word, "pdf"),
        D("html", "HTML", DocFamily.Word, "html", "htm"),
        D("xps", "XPS", DocFamily.Word, "xps"),
        D("xlsx", "XLSX", DocFamily.Excel, "xlsx"),
        D("xlsm", "XLSM", DocFamily.Excel, "xlsm"),
        D("xls", "XLS", DocFamily.Excel, "xls"),
        D("csv", "CSV", DocFamily.Excel, "csv"),
        D("ods", "ODS", DocFamily.Excel, "ods"),
        D("pptx", "PPTX", DocFamily.PowerPoint, "pptx"),
        D("ppt", "PPT", DocFamily.PowerPoint, "ppt"),
        D("odp", "ODP", DocFamily.PowerPoint, "odp"),
        D("hwp", "HWP", DocFamily.Hangul, "hwp"),
        D("hwpx", "HWPX", DocFamily.Hangul, "hwpx"),
    ];

    static readonly Dictionary<string, FileFormat> byId = All.ToDictionary(f => f.Id);
    static readonly Dictionary<string, FileFormat> byExt =
        All.SelectMany(f => f.Extensions.Select(e => (e, f))).ToDictionary(x => x.e, x => x.f);

    public static FileFormat Get(string id) => byId[id];
    public static FileFormat? FromExtension(string pathOrExt)
    {
        var e = Path.GetExtension(pathOrExt);
        if (string.IsNullOrEmpty(e)) e = pathOrExt;
        return byExt.GetValueOrDefault(e.TrimStart('.').ToLowerInvariant());
    }

    /// <summary>Formats that can be read as input (xps, html are output only).</summary>
    public static bool IsInput(FileFormat f) => f.Id is not ("xps" or "html");

    /// <summary>Formats that are only read, never written (Hangul documents).</summary>
    public static bool IsOutput(FileFormat f) => f.Family != DocFamily.Hangul;

    // Outputs per input group, in the order shown on screen.
    internal static readonly string[] ImageOut = ["png", "jpg", "webp", "bmp", "gif", "tiff", "ico", "avif"];
    internal static readonly string[] AudioOut = ["mp3", "wav", "m4a", "flac", "wma", "ogg", "opus"];
    internal static readonly string[] VideoOut = ["mp4", "mkv", "mov", "avi", "wmv", "webm"];
    internal static readonly string[] WordOut = ["docx", "pdf", "doc", "rtf", "odt", "txt", "html", "xps"];
    internal static readonly string[] ExcelOut = ["xlsx", "xls", "csv", "ods", "pdf"];
    internal static readonly string[] PowerPointOut = ["pptx", "ppt", "odp", "pdf"];

    public static string CategoryName(Category c) => c switch
    {
        Category.Image => Loc.Get("cat.image"),
        Category.Audio => Loc.Get("cat.audio"),
        Category.Video => Loc.Get("cat.video"),
        _ => Loc.Get("cat.document"),
    };

    public static string FamilyName(DocFamily f) => f switch
    {
        DocFamily.Word => "Word",
        DocFamily.Excel => "Excel",
        DocFamily.PowerPoint => "PowerPoint",
        DocFamily.Hangul => Loc.Get("family.hangul"),
        _ => "",
    };
}
