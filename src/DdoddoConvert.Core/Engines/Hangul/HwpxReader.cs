using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace DdoddoConvert.Core.Engines.Hangul;

/// <summary>
/// Reads the text, tables and pictures of an HWPX document (한글 2014 and later, ".hwpx"; the
/// OWPML standard KS X 6101): a zip of XML files. Element names are matched without their
/// namespace so the 2011 and 2016 schema versions both work.
/// </summary>
internal static class HwpxReader
{
    public static HangulDoc Read(string path)
    {
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(path); }
        catch (InvalidDataException ex) { throw new ConversionException("한글 문서를 읽지 못했습니다. 파일이 손상되었을 수 있습니다.", ex); }
        using (zip)
        {
            if (zip.GetEntry("META-INF/manifest.xml") is { } manifest && Load(manifest).Descendants().Any(e => e.Name.LocalName == "encryption-data"))
                throw new ConversionException("암호가 걸린 한글 문서는 바꿀 수 없습니다.");

            // Pictures: id -> file, from the package list (content.hpf).
            var items = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sections = new List<string>();
            var hpf = zip.GetEntry("Contents/content.hpf");
            if (hpf is not null)
            {
                var opf = Load(hpf);
                foreach (var item in opf.Descendants().Where(e => e.Name.LocalName == "item"))
                {
                    var id = (string?)item.Attribute("id");
                    var href = (string?)item.Attribute("href");
                    if (id is null || href is null) continue;
                    items[id] = href;
                }
                foreach (var r in opf.Descendants().Where(e => e.Name.LocalName == "itemref"))
                    if ((string?)r.Attribute("idref") is { } idref && items.TryGetValue(idref, out var href) && href.Contains("section", StringComparison.OrdinalIgnoreCase))
                        sections.Add(href);
            }
            if (sections.Count == 0)
                sections = zip.Entries.Select(e => e.FullName)
                    .Where(n => n.StartsWith("Contents/section", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(n => int.TryParse(new string(n.Where(char.IsDigit).ToArray()), out var k) ? k : 0).ToList();
            if (sections.Count == 0) throw new ConversionException("한글 문서(HWPX)가 아니거나 내용이 없습니다.");

            var ctx = new Ctx(zip, items);
            ReadHeader(zip, ctx);
            var doc = new HangulDoc();
            foreach (var name in sections)
            {
                var entry = zip.GetEntry(name) ?? zip.GetEntry("Contents/" + name.Split('/')[^1]);
                if (entry is null) continue;
                var root = Load(entry).Root;
                if (root is null) continue;
                foreach (var p in root.Elements().Where(e => e.Name.LocalName == "p")) ReadParagraph(p, doc.Blocks, ctx);
            }
            doc.Page = ctx.Page;
            doc.HeaderParas.AddRange(ctx.Header);
            doc.FooterParas.AddRange(ctx.Footer);
            return doc;
        }
    }

    sealed record Ctx(ZipArchive Zip, Dictionary<string, string> Items)
    {
        public readonly Dictionary<string, CharStyle> CharStyles = [];
        public readonly Dictionary<string, ParaStyle> ParaStyles = [];
        public readonly Dictionary<string, string> FillColors = [];
        public readonly Dictionary<string, CellBorders> Borders = [];
        public List<Para> Header = [], Footer = [];
        public PageSetup? Page;
    }

    static XElement? Child(XElement? e, string name) => e?.Elements().FirstOrDefault(x => x.Name.LocalName == name);
    static string Attr(XElement? e, string name) => (string?)e?.Attribute(name) ?? "";

    /// <summary>Contents/header.xml: fonts, character shapes, paragraph shapes and cell fills, by id.</summary>
    static void ReadHeader(ZipArchive zip, Ctx ctx)
    {
        var entry = zip.GetEntry("Contents/header.xml");
        if (entry is null) return;
        XElement? root;
        try { root = Load(entry).Root; }
        catch (ConversionException) { return; }   // formatting is lost, the text is still read
        if (root is null) return;

        var faces = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var ff in root.Descendants().Where(e => e.Name.LocalName == "fontface"))
        {
            var map = new Dictionary<string, string>();
            foreach (var f in ff.Elements().Where(e => e.Name.LocalName == "font"))
                map[Attr(f, "id")] = Attr(f, "face");
            faces[Attr(ff, "lang")] = map;
        }
        string Face(string lang, string id) => faces.TryGetValue(lang, out var m) && m.TryGetValue(id, out var n) ? n : "";

        foreach (var cp in root.Descendants().Where(e => e.Name.LocalName == "charPr"))
        {
            var fr = Child(cp, "fontRef");
            var hangul = Face("HANGUL", Attr(fr, "hangul"));
            var latin = Face("LATIN", Attr(fr, "latin"));
            if (hangul.Length == 0) hangul = latin;
            int size = int.TryParse(Attr(cp, "height"), out var h) && h >= 100 ? h / 50 : 20;   // 1/100 pt -> half points
            var ul = Child(cp, "underline");
            var st = Child(cp, "strikeout");
            var color = HangulStyleMapper.Hex(Attr(cp, "textColor"));
            var shade = HangulStyleMapper.Hex(Attr(cp, "shadeColor"));
            var ulType = Attr(ul, "type").ToUpperInvariant();
            ctx.CharStyles[Attr(cp, "id")] = new CharStyle
            {
                FontName = hangul, FontNameLatin = latin, SizeHalfPoints = size,
                Bold = Child(cp, "bold") is not null, Italic = Child(cp, "italic") is not null,
                Underline = ul is not null && ulType is not ("NONE" or "TOP"),
                Strikeout = st is not null && Attr(st, "shape").ToUpperInvariant() is not ("" or "NONE"),
                Superscript = Child(cp, "supscript") is not null, Subscript = Child(cp, "subscript") is not null,
                ColorHex = color == "000000" ? "" : color, ShadeHex = shade == "FFFFFF" ? "" : shade,
            };
        }

        foreach (var pp in root.Descendants().Where(e => e.Name.LocalName == "paraPr"))
        {
            var align = Attr(Child(pp, "align"), "horizontal").ToUpperInvariant() switch
            { "JUSTIFY" or "DISTRIBUTE" or "DISTRIBUTE_SPACE" => "both", "CENTER" => "center", "RIGHT" => "right", "LEFT" => "left", _ => "" };
            // Margins may sit in a switch with a "default" and a newer "case" branch: the default one is read.
            var margins = pp.Descendants().Where(e => e.Name.LocalName == "margin").ToList();
            var margin = margins.FirstOrDefault(m => !m.Ancestors().Any(a => a.Name.LocalName == "case")) ?? margins.FirstOrDefault();
            int M(string n) => int.TryParse(Attr(Child(margin, n), "value"), out var v) ? Math.Clamp(v / 5, -20000, 20000) : 0;
            var ls = pp.Descendants().FirstOrDefault(e => e.Name.LocalName == "lineSpacing");
            int percent = 0;
            if (ls is not null && Attr(ls, "type").Equals("PERCENT", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(Attr(ls, "value"), out var pv) && pv is >= 50 and <= 500) percent = pv;
            ctx.ParaStyles[Attr(pp, "id")] = new ParaStyle
            {
                Align = align, LeftMarginTwips = M("left"), RightMarginTwips = M("right"), FirstLineIndentTwips = M("intent"),
                SpaceBeforeTwips = Math.Max(0, M("prev")), SpaceAfterTwips = Math.Max(0, M("next")), LineSpacingPercent = percent,
            };
        }

        foreach (var bf in root.Descendants().Where(e => e.Name.LocalName == "borderFill"))
        {
            var brush = bf.Descendants().FirstOrDefault(e => e.Name.LocalName == "winBrush");
            var c = HangulStyleMapper.Hex(Attr(brush, "faceColor"));
            ctx.FillColors[Attr(bf, "id")] = c == "FFFFFF" ? "" : c;
            Border Side(string name)
            {
                var e = Child(bf, name);
                return e is null ? Border.None : HangulStyleMapper.HwpxBorder(Attr(e, "type"), Attr(e, "width"), Attr(e, "color"));
            }
            if (Child(bf, "leftBorder") is not null || Child(bf, "topBorder") is not null)
                ctx.Borders[Attr(bf, "id")] = new CellBorders(Side("leftBorder"), Side("rightBorder"), Side("topBorder"), Side("bottomBorder"));
        }
    }

    static void ReadPage(XElement secPr, Ctx ctx)
    {
        var page = Child(secPr, "pagePr");
        if (page is null || ctx.Page is not null) return;
        var m = Child(page, "margin");
        int V(XElement? e, string a) => Math.Clamp(Int(e, a) / 5, 0, 60000);
        int w = V(page, "width"), h = V(page, "height");
        if (w <= 0 || h <= 0) return;
        // The "landscape" attribute is not trusted: the page is wide when its width is the larger side.
        ctx.Page = new PageSetup(w, h, V(m, "left"), V(m, "right"), V(m, "top"), V(m, "bottom"), V(m, "header"), V(m, "footer"), V(m, "gutter"), w > h);
    }

    static XDocument Load(ZipArchiveEntry entry)
    {
        using var s = entry.Open();
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var r = XmlReader.Create(s, settings);
        try { return XDocument.Load(r); }
        catch (XmlException ex) { throw new ConversionException("한글 문서를 읽지 못했습니다. 파일이 손상되었을 수 있습니다.", ex); }
    }

    static void ReadParagraph(XElement p, List<Block> output, Ctx ctx)
    {
        var pstyle = ctx.ParaStyles.TryGetValue(Attr(p, "paraPrIDRef"), out var ps) ? ps : ParaStyle.Default;
        var runs = new List<TextRun>();
        var current = CharStyle.Default;
        bool hadObject = false;
        void Add(string text) => runs.Add(new TextRun(text, current));
        void Flush()
        {
            var para = Para.Make(runs, pstyle);
            if (para.Text.Trim().Length > 0) output.Add(para);
            runs.Clear();
        }

        foreach (var run in p.Elements().Where(e => e.Name.LocalName == "run"))
        {
            current = ctx.CharStyles.TryGetValue(Attr(run, "charPrIDRef"), out var cs) ? cs : CharStyle.Default;
            foreach (var x in run.Elements())
            {
                switch (x.Name.LocalName)
                {
                    case "secPr": ReadPage(x, ctx); break;
                    case "t":
                        foreach (var node in x.Nodes())
                        {
                            if (node is XText t) Add(t.Value);
                            else if (node is XElement e)
                                switch (e.Name.LocalName)
                                {
                                    case "tab": Add("\t"); break;
                                    case "lineBreak": Add("\n"); break;
                                    case "nbSpace" or "fwSpace": Add(" "); break;
                                    case "hyphen": Add("-"); break;
                                }
                        }
                        break;
                    case "tbl":
                        Flush();
                        ReadTable(x, output, ctx);
                        hadObject = true;
                        break;
                    case "pic":
                        Flush();
                        if (AddPicture(x, output, ctx)) hadObject = true;
                        break;
                    case "rect" or "ellipse" or "polygon" or "curve" or "container" or "textart":
                        // Text boxes and groups: their paragraphs, and pictures inside groups.
                        Flush();
                        int before = output.Count;
                        ReadDrawing(x, output, ctx);
                        if (output.Count > before) hadObject = true;
                        break;
                    case "ctrl":
                        foreach (var sec in x.Elements().Where(e => e.Name.LocalName == "secPr")) ReadPage(sec, ctx);
                        foreach (var note in x.Elements().Where(e => e.Name.LocalName is "footNote" or "endNote"))
                        {
                            var notes = new List<Block>();
                            foreach (var np in note.Descendants().Where(e => e.Name.LocalName == "p")) ReadParagraph(np, notes, ctx);
                            Flush();
                            foreach (var n in notes) output.Add(n is Para para ? para.Prefixed("※ ") : n);
                        }
                        // The page header and footer (the first of each, as text).
                        foreach (var hf in x.Elements().Where(e => e.Name.LocalName is "header" or "footer"))
                        {
                            bool isHeader = hf.Name.LocalName == "header";
                            if ((isHeader ? ctx.Header : ctx.Footer).Count > 0) continue;
                            var inner = new List<Block>();
                            foreach (var sub in hf.Elements().Where(e => e.Name.LocalName == "subList"))
                                foreach (var hp in sub.Elements().Where(e => e.Name.LocalName == "p")) ReadParagraph(hp, inner, ctx);
                            var paras = HangulDoc.FlattenToParas(inner);
                            if (isHeader) ctx.Header = paras; else ctx.Footer = paras;
                        }
                        break;   // column and page settings are left out
                }
            }
        }
        var rest = Para.Make(runs, pstyle);
        if (rest.Text.Trim().Length > 0 || !hadObject) output.Add(rest);
    }

    static void ReadDrawing(XElement shape, List<Block> output, Ctx ctx)
    {
        foreach (var child in shape.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "drawText":
                    foreach (var sub in child.Elements().Where(e => e.Name.LocalName == "subList"))
                        foreach (var p in sub.Elements().Where(e => e.Name.LocalName == "p")) ReadParagraph(p, output, ctx);
                    break;
                case "pic": AddPicture(child, output, ctx); break;
                case "rect" or "ellipse" or "polygon" or "curve" or "container": ReadDrawing(child, output, ctx); break;
            }
        }
    }

    static bool AddPicture(XElement pic, List<Block> output, Ctx ctx)
    {
        var img = pic.Descendants().FirstOrDefault(e => e.Name.LocalName == "img");
        var id = (string?)img?.Attribute("binaryItemIDRef");
        if (id is null) return false;
        if (!ctx.Items.TryGetValue(id, out var href)) href = "BinData/" + id;
        var entry = ctx.Zip.GetEntry(href) ?? ctx.Zip.GetEntry("Contents/" + href)
            ?? ctx.Zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("BinData/" + id + ".", StringComparison.OrdinalIgnoreCase));
        if (entry is null || entry.Length == 0 || entry.Length > 200_000_000) return false;
        using var s = entry.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        // Size on the page (HWPUNIT, 1/7200 inch) when given.
        var size = pic.Elements().FirstOrDefault(e => e.Name.LocalName == "curSz") ?? pic.Elements().FirstOrDefault(e => e.Name.LocalName == "sz");
        int w = Int(size, "width") / 5, h = Int(size, "height") / 5;
        output.Add(new Picture(ms.ToArray(), Path.GetExtension(entry.FullName), w, h));
        return true;
    }

    static void ReadTable(XElement tbl, List<Block> output, Ctx ctx)
    {
        var cells = new List<Cell>();
        var tablePadding = Padding(tbl.Elements().FirstOrDefault(e => e.Name.LocalName == "inMargin"));
        int rowIndex = 0;
        foreach (var tr in tbl.Elements().Where(e => e.Name.LocalName == "tr"))
        {
            int colIndex = 0;
            foreach (var tc in tr.Elements().Where(e => e.Name.LocalName == "tc"))
            {
                var addr = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "cellAddr");
                var span = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "cellSpan");
                var sz = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "cellSz");
                int col = addr is null ? colIndex : Int(addr, "colAddr"), row = addr is null ? rowIndex : Int(addr, "rowAddr");
                int colSpan = Math.Max(1, Int(span, "colSpan", 1)), rowSpan = Math.Max(1, Int(span, "rowSpan", 1));
                var blocks = new List<Block>();
                string valign = "";
                foreach (var sub in tc.Elements().Where(e => e.Name.LocalName == "subList"))
                {
                    valign = Attr(sub, "vertAlign").ToUpperInvariant() switch { "CENTER" => "center", "BOTTOM" => "bottom", _ => valign };
                    foreach (var p in sub.Elements().Where(e => e.Name.LocalName == "p")) ReadParagraph(p, blocks, ctx);
                }
                var bg = ctx.FillColors.TryGetValue(Attr(tc, "borderFillIDRef"), out var fc) ? fc : "";
                var borders = ctx.Borders.TryGetValue(Attr(tc, "borderFillIDRef"), out var cb) ? cb : null;
                var padding = Padding(tc.Elements().FirstOrDefault(e => e.Name.LocalName == "cellMargin")) ?? tablePadding;
                cells.Add(new Cell(row, col, rowSpan, colSpan, Int(sz, "width") / 5, blocks, bg, valign, borders, padding));
                colIndex = col + colSpan;
            }
            rowIndex++;
        }
        if (cells.Count > 0) output.Add(new Table(cells));
    }

    /// <summary>A margin element (left, right, top, bottom in HWPUNIT) as twips; null when missing or all zero.</summary>
    static CellPadding? Padding(XElement? e)
    {
        if (e is null) return null;
        int V(string a) => Math.Clamp(Int(e, a) / 5, 0, 5000);
        var p = new CellPadding(V("left"), V("right"), V("top"), V("bottom"));
        return p.IsEmpty ? null : p;
    }

    static int Int(XElement? e, string attr, int fallback = 0) =>
        e is not null && int.TryParse((string?)e.Attribute(attr), out var v) ? v : fallback;
}
