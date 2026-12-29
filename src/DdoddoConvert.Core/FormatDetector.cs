using System.IO.Compression;
using System.Text;

namespace DdoddoConvert.Core;

public sealed record DetectedFile(string Path, FileFormat? Format, FileFormat? NamedFormat, string? Error, long SizeBytes = 0)
{
    /// <summary>The name says one format but the content is another (e.g. a PNG named .jpg).</summary>
    public bool ExtensionMismatch => Format is not null && NamedFormat is not null && !SameKind(Format, NamedFormat);

    static bool SameKind(FileFormat a, FileFormat b) =>
        a == b || (a.Id, b.Id) is ("mp4", "m4v") or ("m4v", "mp4") or ("xlsx", "xlsm") or ("xlsm", "xlsx");
}

/// <summary>Finds the real format of a file from its first bytes, falling back to the extension.</summary>
public static class FormatDetector
{
    public static DetectedFile Detect(string path)
    {
        var named = FormatCatalog.FromExtension(path);
        if (named is not null && !FormatCatalog.IsInput(named)) named = null;
        byte[] head;
        long size;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return new(path, null, named, Loc.Get("file.notFound"));
            size = info.Length;
            if (size == 0) return new(path, null, named, Loc.Get("file.empty"));
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            head = new byte[Math.Min(64 * 1024, size)];
            fs.ReadExactly(head);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(path, null, named, Loc.Get("msg.fileInUse"));
        }

        string? id = Sniff(head, path, named);
        var real = id is null ? named : FormatCatalog.Get(id);
        if (real is null) return new(path, null, null, Loc.Get("file.unsupported"), size);
        return new(path, real, named, null, size);
    }

    static bool At(byte[] b, int offset, string ascii) =>
        b.Length >= offset + ascii.Length && Encoding.ASCII.GetString(b, offset, ascii.Length) == ascii;
    static bool At(byte[] b, int offset, params byte[] sig) =>
        b.Length >= offset + sig.Length && b.AsSpan(offset, sig.Length).SequenceEqual(sig);

    internal static string? Sniff(byte[] b, string path, FileFormat? named)
    {
        if (At(b, 0, 0x89, 0x50, 0x4E, 0x47)) return "png";
        if (At(b, 0, 0xFF, 0xD8, 0xFF)) return "jpg";
        if (At(b, 0, "GIF8")) return "gif";
        if (At(b, 0, "BM") && b.Length > 14 && BitConverter.ToUInt32(b, 2) > 14) return "bmp";
        if (At(b, 0, 0x49, 0x49, 0x2A, 0x00) || At(b, 0, 0x4D, 0x4D, 0x00, 0x2A)) return "tiff";
        if (At(b, 0, 0x00, 0x00, 0x01, 0x00) && b.Length > 6 && b[4] + b[5] > 0) return "ico";
        if (At(b, 0, "RIFF"))
        {
            if (At(b, 8, "WEBP")) return "webp";
            if (At(b, 8, "WAVE")) return "wav";
            if (At(b, 8, "AVI ")) return "avi";
        }
        if (At(b, 4, "ftyp")) return IsoBrand(b, named);
        if (At(b, 0, 0x1A, 0x45, 0xDF, 0xA3)) return Contains(b, 64 * 1024, "webm") ? "webm" : "mkv";
        if (At(b, 0, 0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11))
            return named?.Id is "wma" or "wmv" ? named.Id : (b.AsSpan().IndexOf(AsfVideoStream) >= 0 ? "wmv" : "wma");
        if (At(b, 0, "fLaC")) return "flac";
        if (At(b, 0, "OggS")) return Contains(b, 512, "OpusHead") ? "opus" : "ogg";
        if (At(b, 0, "ID3")) return "mp3";
        if (b.Length > 1 && b[0] == 0xFF && (b[1] & 0xF6) == 0xF0) return "aac";   // ADTS
        if (b.Length > 1 && b[0] == 0xFF && (b[1] & 0xE0) == 0xE0) return "mp3";   // MPEG audio frame
        if (At(b, 0, "%PDF")) return "pdf";
        if (At(b, 0, "{\\rtf")) return "rtf";
        if (At(b, 0, 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1)) return OleKind(b, named);
        if (At(b, 0, "PK\x03\x04")) return ZipKind(path, named);
        // Plain text: only trust the name (txt or csv) when there are no binary bytes.
        if (named?.Id is "txt" or "csv" && LooksLikeText(b)) return named.Id;
        return null;
    }

    // ASF "Video Media" stream type GUID BC19EFC0-5B4D-11CF-A8FD-00805F5C442B as stored on disk.
    static readonly byte[] AsfVideoStream = [0xC0, 0xEF, 0x19, 0xBC, 0x4D, 0x5B, 0xCF, 0x11, 0xA8, 0xFD, 0x00, 0x80, 0x5F, 0x5C, 0x44, 0x2B];

    static string? IsoBrand(byte[] b, FileFormat? named)
    {
        var brands = new List<string>();
        if (b.Length >= 12) brands.Add(Encoding.ASCII.GetString(b, 8, 4));
        int size = b.Length >= 4 ? (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3] : 0;
        for (int i = 16; i + 4 <= Math.Min(size, b.Length); i += 4) brands.Add(Encoding.ASCII.GetString(b, i, 4));
        bool Has(params string[] xs) => brands.Any(x => xs.Contains(x));
        if (Has("avif", "avis")) return "avif";
        if (Has("heic", "heix", "heim", "heis", "hevc", "hevx", "mif1", "msf1")) return "heic";
        if (brands[0] == "qt  ") return "mov";
        if (Has("M4A ", "M4B ", "M4P ")) return "m4a";
        if (brands[0] == "M4V ") return "m4v";
        // Generic mp4 brands: an .m4a name with no video track is still audio.
        if (named?.Id == "m4a" || (named?.Category != Category.Video && !Contains(b, b.Length, "vide"))) return "m4a";
        return named?.Id is "m4v" or "mov" ? named.Id : "mp4";
    }

    static string? OleKind(byte[] b, FileFormat? named)
    {
        // HWP 5: a "FileHeader" stream that starts with "HWP Document File" (the name alone is not enough).
        if (Contains(b, b.Length, "HwpSummaryInformation", utf16: true)) return "hwp";
        if (named?.Id is "doc" or "xls" or "ppt") return named.Id;
        // Stream names are stored in UTF-16 in the directory sectors.
        if (Contains(b, b.Length, "WordDocument", utf16: true)) return "doc";
        if (Contains(b, b.Length, "Workbook", utf16: true) || Contains(b, b.Length, "Book", utf16: true)) return "xls";
        if (Contains(b, b.Length, "PowerPoint Document", utf16: true)) return "ppt";
        // The directory can sit past the first 64 KB in big files: trust an .hwp name for a compound file.
        if (named?.Id == "hwp") return "hwp";
        return null;
    }

    static string? ZipKind(string path, FileFormat? named)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var mimetype = zip.GetEntry("mimetype");
            if (mimetype is not null)
            {
                using var r = new StreamReader(mimetype.Open());
                var m = r.ReadToEnd().Trim();
                if (m.Contains("hwp+zip", StringComparison.OrdinalIgnoreCase)) return "hwpx";
                if (m.EndsWith("opendocument.text")) return "odt";
                if (m.EndsWith("opendocument.spreadsheet")) return "ods";
                if (m.EndsWith("opendocument.presentation")) return "odp";
            }
            if (zip.GetEntry("word/document.xml") is not null) return "docx";
            if (zip.GetEntry("xl/workbook.xml") is not null)
                return zip.GetEntry("xl/vbaProject.bin") is not null || named?.Id == "xlsm" ? "xlsm" : "xlsx";
            if (zip.GetEntry("ppt/presentation.xml") is not null) return "pptx";
            if (zip.GetEntry("Contents/content.hpf") is not null || zip.GetEntry("Contents/section0.xml") is not null) return "hwpx";
        }
        catch (InvalidDataException) { }
        return null;   // an ordinary zip is not something we convert
    }

    static bool LooksLikeText(byte[] b)
    {
        int n = Math.Min(b.Length, 8192);
        if (n >= 2 && ((b[0] == 0xFF && b[1] == 0xFE) || (b[0] == 0xFE && b[1] == 0xFF))) return true;   // UTF-16 BOM
        for (int i = 0; i < n; i++)
            if (b[i] == 0) return false;
        return true;
    }

    static bool Contains(byte[] b, int limit, string text, bool utf16 = false)
    {
        var needle = utf16 ? Encoding.Unicode.GetBytes(text) : Encoding.ASCII.GetBytes(text);
        return b.AsSpan(0, Math.Min(limit, b.Length)).IndexOf(needle) >= 0;
    }
}
