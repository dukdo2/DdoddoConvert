using System.IO.Compression;
using System.Security;
using System.Text;

namespace DdoddoConvert.Core.Engines.Hangul;

/// <summary>What is kept from a Hangul document: paragraphs, tables and pictures, in order.</summary>
internal abstract record Block;
internal sealed record CharStyle
{
    /// <summary>Font name for Korean text; <see cref="FontNameLatin"/> is used for Latin text when given.</summary>
    public string FontName { get; init; } = "";
    public string FontNameLatin { get; init; } = "";
    public int SizeHalfPoints { get; init; } = 20;   // 20 = 10 pt
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public bool Strikeout { get; init; }
    public bool Subscript { get; init; }
    public bool Superscript { get; init; }
    public string ColorHex { get; init; } = "";   // RRGGBB, empty = automatic
    public string ShadeHex { get; init; } = "";   // RRGGBB background, empty = none
    public static readonly CharStyle Default = new();
}

internal sealed record ParaStyle
{
    public string Align { get; init; } = "";      // left, center, right, both
    public int LeftMarginTwips { get; init; }
    public int RightMarginTwips { get; init; }
    public int FirstLineIndentTwips { get; init; }   // negative = hanging
    public int SpaceBeforeTwips { get; init; }
    public int SpaceAfterTwips { get; init; }
    public int LineSpacingPercent { get; init; }  // 0 = leave to the default
    public static readonly ParaStyle Default = new();
}

internal sealed record TextRun(string Text, CharStyle Style);

internal sealed record PageSetup(int WidthTwips, int HeightTwips, int LeftTwips, int RightTwips, int TopTwips, int BottomTwips,
    int HeaderTwips, int FooterTwips, int GutterTwips, bool Landscape);

internal sealed record Para(List<TextRun> Runs, ParaStyle Style) : Block
{
    public Para(string text) : this([new TextRun(text, CharStyle.Default)], ParaStyle.Default) { }
    public Para(string text, bool bold, string align)
        : this([new TextRun(text, bold ? new CharStyle { Bold = true } : CharStyle.Default)], new ParaStyle { Align = align }) { }
    public string Text => string.Concat(Runs.Select(r => r.Text));

    /// <summary>The same paragraph with a mark in front of its text.</summary>
    public Para Prefixed(string prefix) =>
        this with { Runs = [new TextRun(prefix, Runs.Count > 0 ? Runs[0].Style : CharStyle.Default), .. Runs] };

    /// <summary>Joins neighbouring runs of one style, drops empty ones and trailing line breaks.</summary>
    public static Para Make(IEnumerable<TextRun> runs, ParaStyle style)
    {
        var list = new List<TextRun>();
        foreach (var r in runs)
        {
            if (r.Text.Length == 0) continue;
            if (list.Count > 0 && list[^1].Style == r.Style) list[^1] = list[^1] with { Text = list[^1].Text + r.Text };
            else list.Add(r);
        }
        while (list.Count > 0)
        {
            var t = list[^1].Text.TrimEnd('\n');
            if (t.Length == 0) list.RemoveAt(list.Count - 1);
            else { list[^1] = list[^1] with { Text = t }; break; }
        }
        return new Para(list, style);
    }
}

internal sealed record Picture(byte[] Data, string Ext, int WidthTwips = 0, int HeightTwips = 0) : Block;
internal sealed record Table(List<Cell> Cells) : Block;
internal sealed record Cell(int Row, int Col, int RowSpan, int ColSpan, int WidthTwips, List<Block> Blocks, string BgColorHex = "", string VerticalAlign = "",
    CellBorders? Borders = null, CellPadding? Padding = null);

/// <summary>One side of a cell: Style is a DOCX line name ("single", "dashed", "dotted", "double", ...) or "nil" for no line; Size in 1/8 point.</summary>
internal sealed record Border(string Style, int Size, string ColorHex)
{
    public static readonly Border None = new("nil", 0, "");
}

internal sealed record CellBorders(Border Left, Border Right, Border Top, Border Bottom);

/// <summary>Space between a cell's edge and its text, in twips.</summary>
internal sealed record CellPadding(int Left, int Right, int Top, int Bottom)
{
    public bool IsEmpty => Left <= 0 && Right <= 0 && Top <= 0 && Bottom <= 0;
}

internal sealed class HangulDoc
{
    public List<Block> Blocks { get; } = [];
    public PageSetup? Page { get; set; }
    /// <summary>The page header and footer (the first one of each in the document), as paragraphs.</summary>
    public List<Para> HeaderParas { get; } = [];
    public List<Para> FooterParas { get; } = [];
    public string HeaderText => string.Join("\n", HeaderParas.Select(p => p.Text));
    public string FooterText => string.Join("\n", FooterParas.Select(p => p.Text));

    /// <summary>Header and footer hold text only: tables become one line per row, pictures are left out.</summary>
    internal static List<Para> FlattenToParas(IEnumerable<Block> blocks)
    {
        var list = new List<Para>();
        foreach (var b in blocks)
        {
            switch (b)
            {
                case Para p when p.Text.Trim().Length > 0: list.Add(p); break;
                case Table t:
                    foreach (var row in t.Cells.GroupBy(c => c.Row).OrderBy(g => g.Key))
                    {
                        var text = string.Join("\t", row.OrderBy(c => c.Col).Select(c => string.Join(" ", FlattenToParas(c.Blocks).Select(p => p.Text.Replace('\n', ' ')))));
                        if (text.Trim('\t', ' ').Length > 0) list.Add(new Para(text));
                    }
                    break;
            }
        }
        return list;
    }

    public int PictureCount => Count(Blocks, b => b is Picture);
    public int TableCount => Count(Blocks, b => b is Table);
    public int TextLength => Sum(Blocks);

    static int Count(IEnumerable<Block> blocks, Func<Block, bool> f) =>
        blocks.Sum(b => (f(b) ? 1 : 0) + (b is Table t ? t.Cells.Sum(c => Count(c.Blocks, f)) : 0));
    static int Sum(IEnumerable<Block> blocks) =>
        blocks.Sum(b => b switch { Para p => p.Text.Length, Table t => t.Cells.Sum(c => Sum(c.Blocks)), _ => 0 });

    // ---------- plain text ----------

    public string ToText()
    {
        var sb = new StringBuilder();
        WriteText(sb, Blocks);
        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    static void WriteText(StringBuilder sb, List<Block> blocks)
    {
        foreach (var b in blocks)
        {
            switch (b)
            {
                case Para p: sb.AppendLine(p.Text.Replace("\n", Environment.NewLine)); break;
                case Table t:
                    foreach (var row in t.Cells.GroupBy(c => c.Row).OrderBy(g => g.Key))
                    {
                        var cells = row.OrderBy(c => c.Col).Select(c =>
                        {
                            var inner = new StringBuilder();
                            WriteText(inner, c.Blocks);
                            return inner.ToString().Trim().Replace("\r\n", " ").Replace("\n", " ");
                        });
                        sb.AppendLine(string.Join("\t", cells));
                    }
                    sb.AppendLine();
                    break;
            }
        }
    }

    // ---------- DOCX ----------

    // A4 with 2 cm side margins: 21 cm - 4 cm = 17 cm of text width.
    const int TextWidthTwips = 9638;
    const long MaxPictureEmu = 6120000;   // 17 cm

    public void SaveDocx(string path)
    {
        var media = new List<(string Name, byte[] Data)>();
        var body = new StringBuilder();
        int docPrId = 1;
        var pg = Page is { } g && g.WidthTwips > 2000 && g.HeightTwips > 2000 && g.LeftTwips + g.RightTwips < g.WidthTwips - 1000
            && g.TopTwips + g.BottomTwips < g.HeightTwips - 1000 ? g : null;
        int textWidth = pg is null ? TextWidthTwips : pg.WidthTwips - pg.LeftTwips - pg.RightTwips - pg.GutterTwips;
        WriteBlocks(body, Blocks, media, ref docPrId, textWidth);
        bool hasHeader = HeaderParas.Count > 0, hasFooter = FooterParas.Count > 0;
        // Header and footer references come first inside the section properties.
        var refs = (hasHeader ? "<w:headerReference w:type=\"default\" r:id=\"rIdHeader1\"/>" : "") +
                   (hasFooter ? "<w:footerReference w:type=\"default\" r:id=\"rIdFooter1\"/>" : "");
        if (pg is null)
            body.Append("<w:sectPr>").Append(refs).Append("<w:pgSz w:w=\"11906\" w:h=\"16838\"/>")
                .Append("<w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" w:left=\"1134\" w:header=\"567\" w:footer=\"567\" w:gutter=\"0\"/></w:sectPr>");
        else
        {
            int w = pg.WidthTwips, h = pg.HeightTwips;
            if (pg.Landscape && w < h) (w, h) = (h, w);
            body.Append("<w:sectPr>").Append(refs).Append($"<w:pgSz w:w=\"{w}\" w:h=\"{h}\"{(pg.Landscape ? " w:orient=\"landscape\"" : "")}/>")
                .Append($"<w:pgMar w:top=\"{pg.TopTwips}\" w:right=\"{pg.RightTwips}\" w:bottom=\"{pg.BottomTwips}\" w:left=\"{pg.LeftTwips}\" w:header=\"{pg.HeaderTwips}\" w:footer=\"{pg.FooterTwips}\" w:gutter=\"{pg.GutterTwips}\"/></w:sectPr>");
        }

        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var exts = media.Select(m => Path.GetExtension(m.Name).TrimStart('.')).Distinct();
        Put(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            string.Concat(exts.Select(e => $"<Default Extension=\"{e}\" ContentType=\"{MediaType(e)}\"/>")) +
            "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
            "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>" +
            (hasHeader ? "<Override PartName=\"/word/header1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml\"/>" : "") +
            (hasFooter ? "<Override PartName=\"/word/footer1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml\"/>" : "") +
            "</Types>");
        Put(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
            "</Relationships>");
        var rels = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rIdStyles\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
        for (int i = 0; i < media.Count; i++)
            rels.Append($"<Relationship Id=\"rIdImg{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/{media[i].Name}\"/>");
        if (hasHeader)
            rels.Append("<Relationship Id=\"rIdHeader1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/header\" Target=\"header1.xml\"/>");
        if (hasFooter)
            rels.Append("<Relationship Id=\"rIdFooter1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer\" Target=\"footer1.xml\"/>");
        rels.Append("</Relationships>");
        Put(zip, "word/_rels/document.xml.rels", rels.ToString());
        if (hasHeader) Put(zip, "word/header1.xml", PartXml("hdr", HeaderParas));
        if (hasFooter) Put(zip, "word/footer1.xml", PartXml("ftr", FooterParas));
        Put(zip, "word/styles.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
            "<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Malgun Gothic\" w:eastAsia=\"Malgun Gothic\" w:hAnsi=\"Malgun Gothic\" w:cs=\"Malgun Gothic\"/>" +
            "<w:sz w:val=\"20\"/><w:szCs w:val=\"20\"/><w:lang w:val=\"ko-KR\" w:eastAsia=\"ko-KR\"/></w:rPr></w:rPrDefault>" +
            "<w:pPrDefault><w:pPr><w:spacing w:after=\"0\" w:line=\"288\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>" +
            "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>" +
            "<w:style w:type=\"table\" w:default=\"1\" w:styleId=\"TableNormal\"><w:name w:val=\"Normal Table\"/><w:tblPr><w:tblInd w:w=\"0\" w:type=\"dxa\"/>" +
            "<w:tblCellMar><w:top w:w=\"28\" w:type=\"dxa\"/><w:left w:w=\"85\" w:type=\"dxa\"/><w:bottom w:w=\"28\" w:type=\"dxa\"/><w:right w:w=\"85\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr></w:style>" +
            "</w:styles>");
        Put(zip, "word/document.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
            "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
            "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
            "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
            "<w:body>" + body + "</w:body></w:document>");
        foreach (var (name, data) in media)
        {
            var e = zip.CreateEntry("word/media/" + name, CompressionLevel.NoCompression);
            using var s = e.Open();
            s.Write(data);
        }
    }

    /// <summary>A header or footer part: the paragraphs only (a part must hold at least one).</summary>
    static string PartXml(string root, List<Para> paras)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append($"<w:{root} xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        foreach (var p in paras) WritePara(sb, p);
        if (paras.Count == 0) sb.Append("<w:p/>");
        sb.Append($"</w:{root}>");
        return sb.ToString();
    }

    static void WriteBlocks(StringBuilder sb, List<Block> blocks, List<(string, byte[])> media, ref int docPrId, int widthTwips)
    {
        foreach (var b in blocks)
        {
            switch (b)
            {
                case Para p: WritePara(sb, p); break;
                case Picture pic: WritePicture(sb, pic, media, ref docPrId, widthTwips); break;
                case Table t: WriteTable(sb, t, media, ref docPrId, widthTwips); sb.Append("<w:p/>"); break;
            }
        }
    }

    static void WritePara(StringBuilder sb, Para p)
    {
        sb.Append("<w:p>");
        var st = p.Style;
        var ppr = new StringBuilder();
        if (st.SpaceBeforeTwips > 0 || st.SpaceAfterTwips > 0 || st.LineSpacingPercent > 0)
        {
            ppr.Append("<w:spacing");
            if (st.SpaceBeforeTwips > 0) ppr.Append($" w:before=\"{st.SpaceBeforeTwips}\"");
            if (st.SpaceAfterTwips > 0) ppr.Append($" w:after=\"{st.SpaceAfterTwips}\"");
            if (st.LineSpacingPercent > 0) ppr.Append($" w:line=\"{st.LineSpacingPercent * 240 / 100}\" w:lineRule=\"auto\"");
            ppr.Append("/>");
        }
        if (st.LeftMarginTwips != 0 || st.RightMarginTwips != 0 || st.FirstLineIndentTwips != 0)
        {
            ppr.Append($"<w:ind w:left=\"{Math.Max(0, st.LeftMarginTwips)}\" w:right=\"{Math.Max(0, st.RightMarginTwips)}\"");
            if (st.FirstLineIndentTwips > 0) ppr.Append($" w:firstLine=\"{st.FirstLineIndentTwips}\"");
            else if (st.FirstLineIndentTwips < 0) ppr.Append($" w:hanging=\"{-st.FirstLineIndentTwips}\"");
            ppr.Append("/>");
        }
        if (st.Align is "center" or "right" or "both") ppr.Append($"<w:jc w:val=\"{st.Align}\"/>");
        if (ppr.Length > 0) sb.Append("<w:pPr>").Append(ppr).Append("</w:pPr>");

        foreach (var run in p.Runs)
        {
            var rpr = RunProps(run.Style);
            var lines = run.Text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) sb.Append("<w:r>").Append(rpr).Append("<w:br/></w:r>");
                var parts = lines[i].Split('\t');
                for (int j = 0; j < parts.Length; j++)
                {
                    if (j > 0) sb.Append("<w:r>").Append(rpr).Append("<w:tab/></w:r>");
                    if (parts[j].Length == 0) continue;
                    sb.Append("<w:r>").Append(rpr);
                    sb.Append("<w:t xml:space=\"preserve\">").Append(Xml(parts[j])).Append("</w:t></w:r>");
                }
            }
        }
        sb.Append("</w:p>");
    }

    /// <summary>The run properties, in the order the WordprocessingML schema asks for.</summary>
    static string RunProps(CharStyle c)
    {
        var sb = new StringBuilder();
        if (c.FontName.Length > 0 || c.FontNameLatin.Length > 0)
        {
            var ea = Xml(c.FontName.Length > 0 ? c.FontName : c.FontNameLatin);
            var la = Xml(c.FontNameLatin.Length > 0 ? c.FontNameLatin : c.FontName);
            sb.Append($"<w:rFonts w:ascii=\"{la}\" w:hAnsi=\"{la}\" w:eastAsia=\"{ea}\" w:cs=\"{la}\"/>");
        }
        if (c.Bold) sb.Append("<w:b/>");
        if (c.Italic) sb.Append("<w:i/>");
        if (c.Strikeout) sb.Append("<w:strike/>");
        if (c.ColorHex.Length == 6) sb.Append($"<w:color w:val=\"{c.ColorHex}\"/>");
        if (c.SizeHalfPoints > 0 && c.SizeHalfPoints != 20) sb.Append($"<w:sz w:val=\"{c.SizeHalfPoints}\"/><w:szCs w:val=\"{c.SizeHalfPoints}\"/>");
        if (c.Underline) sb.Append("<w:u w:val=\"single\"/>");
        if (c.ShadeHex.Length == 6) sb.Append($"<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"{c.ShadeHex}\"/>");
        if (c.Superscript) sb.Append("<w:vertAlign w:val=\"superscript\"/>");
        else if (c.Subscript) sb.Append("<w:vertAlign w:val=\"subscript\"/>");
        return sb.Length == 0 ? "" : "<w:rPr>" + sb + "</w:rPr>";
    }

    static void WritePicture(StringBuilder sb, Picture pic, List<(string, byte[])> media, ref int docPrId, int widthTwips)
    {
        var ext = NormalizeExt(pic.Ext);
        if (ext is null) return;
        long cx, cy;
        if (pic.WidthTwips > 0 && pic.HeightTwips > 0) { cx = pic.WidthTwips * 635L; cy = pic.HeightTwips * 635L; }
        else
        {
            try
            {
                var info = new ImageMagick.MagickImageInfo(pic.Data);
                cx = (long)info.Width * 9525; cy = (long)info.Height * 9525;   // 96 dpi
            }
            catch (ImageMagick.MagickException) { return; }   // unreadable picture: leave it out
        }
        long max = Math.Min(MaxPictureEmu, widthTwips * 635L);
        if (cx > max) { cy = cy * max / cx; cx = max; }
        if (cx <= 0 || cy <= 0) return;
        media.Add(($"image{media.Count + 1}.{ext}", pic.Data));
        int rid = media.Count, id = docPrId++;
        sb.Append("<w:p><w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\">")
          .Append($"<wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:docPr id=\"{id}\" name=\"Picture {id}\"/>")
          .Append("<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic>")
          .Append($"<pic:nvPicPr><pic:cNvPr id=\"{id}\" name=\"image{rid}.{ext}\"/><pic:cNvPicPr/></pic:nvPicPr>")
          .Append($"<pic:blipFill><a:blip r:embed=\"rIdImg{rid}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>")
          .Append($"<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>")
          .Append("</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>");
    }

    static void WriteTable(StringBuilder sb, Table t, List<(string, byte[])> media, ref int docPrId, int widthTwips)
    {
        var cells = t.Cells.Where(c => c.Row >= 0 && c.Col >= 0).ToList();
        if (cells.Count == 0) return;
        foreach (var c in cells.ToList())
            if (c.RowSpan < 1 || c.ColSpan < 1) { cells.Remove(c); cells.Add(c with { RowSpan = Math.Max(1, c.RowSpan), ColSpan = Math.Max(1, c.ColSpan) }); }
        int rows = cells.Max(c => c.Row + c.RowSpan), cols = cells.Max(c => c.Col + c.ColSpan);
        if (rows > 2000 || cols > 200) return;

        // Column widths from single-column cells; columns left unknown share what is left.
        var colW = new int[cols];
        foreach (var c in cells.Where(c => c.ColSpan == 1 && c.WidthTwips > 0)) colW[c.Col] = Math.Max(colW[c.Col], c.WidthTwips);
        foreach (var c in cells.Where(c => c.ColSpan > 1 && c.WidthTwips > 0))
        {
            var unknown = Enumerable.Range(c.Col, c.ColSpan).Where(i => colW[i] == 0).ToList();
            int known = Enumerable.Range(c.Col, c.ColSpan).Sum(i => colW[i]);
            foreach (var i in unknown) colW[i] = Math.Max(1, (c.WidthTwips - known) / unknown.Count);
        }
        int missing = colW.Count(w => w == 0);
        if (missing > 0)
        {
            int rest = Math.Max(missing * 600, widthTwips - colW.Sum());
            for (int i = 0; i < cols; i++) if (colW[i] == 0) colW[i] = rest / missing;
        }
        double scale = colW.Sum() > widthTwips ? (double)widthTwips / colW.Sum() : 1;
        for (int i = 0; i < cols; i++) colW[i] = Math.Max(100, (int)(colW[i] * scale));

        var at = new Cell?[rows, cols];
        var origin = new bool[rows, cols];
        foreach (var c in cells.OrderBy(c => c.Row).ThenBy(c => c.Col))
        {
            if (at[c.Row, c.Col] is not null) continue;   // overlapping cells in a damaged table
            origin[c.Row, c.Col] = true;
            for (int r = c.Row; r < Math.Min(rows, c.Row + c.RowSpan); r++)
                for (int k = c.Col; k < Math.Min(cols, c.Col + c.ColSpan); k++)
                    at[r, k] ??= c;
        }

        sb.Append("<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/><w:tblLayout w:type=\"fixed\"/><w:tblBorders>");
        foreach (var side in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
            sb.Append($"<w:{side} w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"000000\"/>");
        sb.Append("</w:tblBorders></w:tblPr><w:tblGrid>");
        foreach (var w in colW) sb.Append($"<w:gridCol w:w=\"{w}\"/>");
        sb.Append("</w:tblGrid>");
        for (int r = 0; r < rows; r++)
        {
            sb.Append("<w:tr>");
            for (int k = 0; k < cols; )
            {
                var c = at[r, k];
                if (c is null)
                {
                    sb.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{colW[k]}\" w:type=\"dxa\"/></w:tcPr><w:p/></w:tc>");
                    k++;
                    continue;
                }
                int span = Math.Min(c.ColSpan, cols - c.Col);
                int width = Enumerable.Range(c.Col, span).Sum(i => colW[i]);
                sb.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{width}\" w:type=\"dxa\"/>");
                if (span > 1) sb.Append($"<w:gridSpan w:val=\"{span}\"/>");
                bool start = r == c.Row;
                if (c.RowSpan > 1) sb.Append(start ? "<w:vMerge w:val=\"restart\"/>" : "<w:vMerge/>");
                // Schema order inside tcPr: borders, shading, margins, vertical alignment.
                if (c.Borders is { } cb)
                {
                    sb.Append("<w:tcBorders>");
                    AppendBorder(sb, "top", cb.Top);
                    AppendBorder(sb, "left", cb.Left);
                    AppendBorder(sb, "bottom", cb.Bottom);
                    AppendBorder(sb, "right", cb.Right);
                    sb.Append("</w:tcBorders>");
                }
                if (c.BgColorHex.Length == 6) sb.Append($"<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"{c.BgColorHex}\"/>");
                if (c.Padding is { IsEmpty: false } pad)
                {
                    sb.Append("<w:tcMar>");
                    sb.Append($"<w:top w:w=\"{Math.Clamp(pad.Top, 0, 5000)}\" w:type=\"dxa\"/>");
                    sb.Append($"<w:left w:w=\"{Math.Clamp(pad.Left, 0, 5000)}\" w:type=\"dxa\"/>");
                    sb.Append($"<w:bottom w:w=\"{Math.Clamp(pad.Bottom, 0, 5000)}\" w:type=\"dxa\"/>");
                    sb.Append($"<w:right w:w=\"{Math.Clamp(pad.Right, 0, 5000)}\" w:type=\"dxa\"/>");
                    sb.Append("</w:tcMar>");
                }
                if (c.VerticalAlign is "center" or "bottom") sb.Append($"<w:vAlign w:val=\"{c.VerticalAlign}\"/>");
                sb.Append("</w:tcPr>");
                int before = sb.Length;
                if (start) WriteBlocks(sb, c.Blocks, media, ref docPrId, Math.Max(600, width - 170));
                // A cell must end with a paragraph.
                if (sb.Length == before || !EndsWithParagraph(sb)) sb.Append("<w:p/>");
                sb.Append("</w:tc>");
                k = c.Col + span;
            }
            sb.Append("</w:tr>");
        }
        sb.Append("</w:tbl>");
    }

    static void AppendBorder(StringBuilder sb, string side, Border b)
    {
        if (b.Style == "nil" || b.Size <= 0) { sb.Append($"<w:{side} w:val=\"nil\"/>"); return; }
        var color = b.ColorHex.Length == 6 ? b.ColorHex : "auto";
        sb.Append($"<w:{side} w:val=\"{b.Style}\" w:sz=\"{Math.Clamp(b.Size, 2, 96)}\" w:space=\"0\" w:color=\"{color}\"/>");
    }

    static bool EndsWithParagraph(StringBuilder sb)
    {
        const string end = "</w:p>", empty = "<w:p/>";
        string tail = sb.Length >= 6 ? sb.ToString(sb.Length - 6, 6) : "";
        return tail == end || tail == empty;
    }

    static string? NormalizeExt(string ext) => ext.TrimStart('.').ToLowerInvariant() switch
    {
        "jpg" or "jpeg" => "jpeg",
        "png" => "png",
        "gif" => "gif",
        "bmp" => "bmp",
        "tif" or "tiff" => "tiff",
        "emf" => "emf",
        "wmf" => "wmf",
        _ => null,
    };

    static string MediaType(string ext) => ext switch
    {
        "jpeg" => "image/jpeg",
        "png" => "image/png",
        "gif" => "image/gif",
        "bmp" => "image/bmp",
        "tiff" => "image/tiff",
        "emf" => "image/x-emf",
        "wmf" => "image/x-wmf",
        _ => "application/octet-stream",
    };

    static string Xml(string s)
    {
        // Characters XML 1.0 does not allow are dropped.
        var clean = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (ch is '\t' or '\n' or '\r' || (ch >= 0x20 && ch != 0xFFFE && ch != 0xFFFF)) clean.Append(ch);
        return SecurityElement.Escape(clean.ToString()) ?? "";
    }

    static void Put(ZipArchive zip, string name, string text)
    {
        var e = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
        w.Write(text);
    }
}
