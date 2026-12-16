using System.Globalization;
using System.Text;

namespace DdoddoConvert.Core.Engines.Hangul;

/// <summary>
/// Turns the raw style records of HWP 5 (DocInfo) and HWPX (header.xml) into <see cref="CharStyle"/>,
/// <see cref="ParaStyle"/> and colours. Every reader tolerates short or odd records: what cannot be read
/// is left at its default instead of failing the conversion.
/// </summary>
internal static class HangulStyleMapper
{
    // ---------- HWP 5 ----------

    /// <summary>Font names per language group (Hangul, English, Hanja, Japanese, Other, Symbol, User).</summary>
    public sealed class FontTable
    {
        public readonly List<string> Faces = [];
        public int[] Counts = new int[7];

        public string Name(int lang, int id)
        {
            int start = 0;
            if (Counts.Sum() > 0)
            {
                for (int i = 0; i < lang; i++) start += Counts[i];
                if (id < 0 || id >= Counts[lang]) return "";
            }
            int at = start + id;
            return at >= 0 && at < Faces.Count ? Faces[at] : "";
        }
    }

    /// <summary>DocInfo ID_MAPPINGS: the number of fonts in each language group follows the picture count.</summary>
    public static void ReadMappings(byte[] data, FontTable fonts)
    {
        for (int i = 0; i < 7 && 4 * (i + 2) <= data.Length; i++)
            fonts.Counts[i] = Math.Max(0, BitConverter.ToInt32(data, 4 * (i + 1)));
    }

    public static string ReadFaceName(byte[] data)
    {
        if (data.Length < 3) return "";
        int n = BitConverter.ToUInt16(data, 1);
        if (n <= 0 || 3 + n * 2 > data.Length) return "";
        return Encoding.Unicode.GetString(data, 3, n * 2).TrimEnd('\0');
    }

    /// <summary>One DocInfo character shape (HWPTAG_CHAR_SHAPE).</summary>
    public static CharStyle ReadCharShape(byte[] d, FontTable fonts)
    {
        if (d.Length < 14) return CharStyle.Default;
        var hangul = fonts.Name(0, BitConverter.ToUInt16(d, 0));
        var latin = fonts.Name(1, BitConverter.ToUInt16(d, 2));
        if (hangul.Length == 0) hangul = latin;
        int size = 20;
        if (d.Length >= 46)
        {
            int baseSize = BitConverter.ToInt32(d, 42);                     // 1/100 pt
            int rel = d.Length > 28 && d[28] is >= 10 and <= 250 ? d[28] : 100;   // size of the Hangul font, percent
            long half = (long)baseSize * rel / 100 / 50;
            if (half is >= 2 and <= 2000) size = (int)half;
        }
        bool italic = false, bold = false, underline = false, strike = false, sup = false, sub = false;
        if (d.Length >= 50)
        {
            uint a = BitConverter.ToUInt32(d, 46);
            italic = (a & 1) != 0;
            bold = (a & 2) != 0;
            underline = ((a >> 2) & 3) == 1;     // 1 = under the text, 3 = over it
            sup = (a & (1u << 15)) != 0;
            sub = (a & (1u << 16)) != 0;
            strike = ((a >> 18) & 7) != 0;
        }
        string color = d.Length >= 56 ? Rgb(BitConverter.ToUInt32(d, 52)) : "";
        string shade = d.Length >= 64 ? Rgb(BitConverter.ToUInt32(d, 60)) : "";
        if (color == "000000") color = "";
        if (shade == "FFFFFF") shade = "";
        return new CharStyle
        {
            FontName = hangul, FontNameLatin = latin, SizeHalfPoints = size, Bold = bold, Italic = italic, Underline = underline,
            Strikeout = strike, Subscript = sub && !sup, Superscript = sup, ColorHex = color, ShadeHex = shade,
        };
    }

    /// <summary>One DocInfo paragraph shape (HWPTAG_PARA_SHAPE). Lengths are stored in 1/14400 inch.</summary>
    public static ParaStyle ReadParaShape(byte[] d)
    {
        if (d.Length < 4) return ParaStyle.Default;
        uint props = BitConverter.ToUInt32(d, 0);
        string align = ((props >> 2) & 7) switch { 3 => "center", 2 => "right", 0 => "both", 1 => "left", _ => "" };
        int Twips(int off) => d.Length >= off + 4 ? BitConverter.ToInt32(d, off) / 10 : 0;
        int percent = 0;
        if ((props & 3) == 0 && d.Length >= 28)
        {
            int v = BitConverter.ToInt32(d, 24);
            if (v is >= 50 and <= 500) percent = v;
        }
        return new ParaStyle
        {
            Align = align,
            LeftMarginTwips = Clamp(Twips(4)),
            RightMarginTwips = Clamp(Twips(8)),
            FirstLineIndentTwips = Clamp(Twips(12)),
            SpaceBeforeTwips = Math.Max(0, Clamp(Twips(16))),
            SpaceAfterTwips = Math.Max(0, Clamp(Twips(20))),
            LineSpacingPercent = percent,
        };
    }

    static int Clamp(int v) => Math.Clamp(v, -20000, 20000);

    /// <summary>Solid background colour of a border/fill record (HWPTAG_BORDER_FILL), empty when it has none.</summary>
    public static string ReadBorderFillColor(byte[] d)
    {
        // attributes (2), four borders of 6 bytes, the diagonal (6), then the fill: type, background, pattern colour.
        if (d.Length < 40) return "";
        uint type = BitConverter.ToUInt32(d, 32);
        if ((type & 1) == 0) return "";
        var c = Rgb(BitConverter.ToUInt32(d, 36));
        return c is "FFFFFF" or "" ? "" : c;
    }

    // Line widths of HWP 5, in millimetres, by their number (0-15).
    static readonly double[] HwpWidthsMm = [0.1, 0.12, 0.15, 0.2, 0.25, 0.3, 0.4, 0.5, 0.6, 0.7, 1.0, 1.5, 2.0, 3.0, 4.0, 5.0];

    /// <summary>
    /// The four cell borders of a border/fill record: after the 2 attribute bytes come the kinds (4 bytes: left, right,
    /// top, bottom), the widths (4 bytes) and the colours (4 x COLORREF). Null when the record is too short.
    /// </summary>
    public static CellBorders? ReadBorders(byte[] d)
    {
        if (d.Length < 26) return null;
        Border One(int i)
        {
            int kind = d[2 + i], width = d[6 + i];
            var style = HwpLineStyle(kind);
            if (style == "nil") return Border.None;
            var color = Rgb(BitConverter.ToUInt32(d, 10 + 4 * i));
            return new Border(style, MmToEighths(HwpWidthsMm[Math.Clamp(width, 0, HwpWidthsMm.Length - 1)], style), color.Length == 0 ? "000000" : color);
        }
        return new CellBorders(One(0), One(1), One(2), One(3));
    }

    static string HwpLineStyle(int kind) => kind switch
    {
        0 => "nil",
        1 => "single",
        2 or 6 => "dashed",
        3 or 7 => "dotted",
        4 => "dotDash",
        5 => "dotDotDash",
        8 or 11 or 12 => "double",   // double, and the double+thin pairs
        9 => "thinThickSmallGap",
        10 => "thickThinSmallGap",
        _ => "single",
    };

    /// <summary>Millimetres to 1/8 point (what DOCX border sizes use); at least 2, and 4 for double lines.</summary>
    static int MmToEighths(double mm, string style)
    {
        int v = (int)Math.Round(mm * 72.0 / 25.4 * 8);
        return Math.Max(style == "double" ? 4 : 2, v);
    }

    /// <summary>The padding of a cell (or the table's default): left, right, top, bottom, 2 bytes each, in HWPUNIT. Null when all zero.</summary>
    public static CellPadding? ReadPadding(byte[] data, int offset)
    {
        if (data.Length < offset + 8) return null;
        int V(int i) => Math.Clamp(BitConverter.ToUInt16(data, offset + 2 * i) / 5, 0, 5000);
        var p = new CellPadding(V(0), V(1), V(2), V(3));
        return p.IsEmpty ? null : p;
    }

    /// <summary>HWPX borders: kind ("SOLID", "DASH", "DOUBLE_SLIM"...), width ("0.12 mm") and colour ("#000000").</summary>
    public static Border HwpxBorder(string? type, string? width, string? color)
    {
        var t = (type ?? "").Trim().ToUpperInvariant();
        string style = t switch
        {
            "" or "NONE" => "nil",
            _ when t.Contains("DOUBLE") => "double",
            "DASH_DOT_DOT" => "dotDotDash",
            "DASH_DOT" => "dotDash",
            "DASH" or "LONG_DASH" => "dashed",
            "DOT" or "CIRCLE" => "dotted",
            _ => "single",
        };
        if (style == "nil") return Border.None;
        double mm = 0.12;
        if (width is not null)
        {
            var digits = new string(width.Trim().TakeWhile(ch => char.IsDigit(ch) || ch == '.').ToArray());
            if (double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed > 0) mm = Math.Min(parsed, 10);
        }
        var c = Hex(color);
        return new Border(style, MmToEighths(mm, style), c.Length == 0 ? "000000" : c);
    }

    /// <summary>The page definition inside a section definition (HWPTAG_PAGE_DEF), in HWPUNIT (1/7200 inch).</summary>
    public static PageSetup? ReadPageDef(byte[] d)
    {
        if (d.Length < 40) return null;
        int V(int i) => (int)Math.Min(int.MaxValue / 2, BitConverter.ToUInt32(d, i * 4)) / 5;
        return new PageSetup(V(0), V(1), V(2), V(3), V(4), V(5), V(6), V(7), V(8), (BitConverter.ToUInt32(d, 36) & 1) != 0);
    }

    /// <summary>COLORREF (0x00BBGGRR) as RRGGBB; "" for the "no colour" marker.</summary>
    public static string Rgb(uint colorRef)
    {
        if (colorRef == 0xFFFFFFFF || (colorRef >> 24) != 0) return "";
        return $"{colorRef & 0xFF:X2}{(colorRef >> 8) & 0xFF:X2}{(colorRef >> 16) & 0xFF:X2}";
    }

    // ---------- HWPX ----------

    /// <summary>"#RRGGBB" as RRGGBB; "" for "none" or anything else.</summary>
    public static string Hex(string? s)
    {
        if (s is null) return "";
        s = s.Trim();
        if (s.StartsWith('#')) s = s[1..];
        return s.Length == 6 && int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) ? s.ToUpperInvariant() : "";
    }
}
