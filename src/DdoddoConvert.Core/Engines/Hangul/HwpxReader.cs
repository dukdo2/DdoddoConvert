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
            var doc = new HangulDoc();
            foreach (var name in sections)
            {
                var entry = zip.GetEntry(name) ?? zip.GetEntry("Contents/" + name.Split('/')[^1]);
                if (entry is null) continue;
                var root = Load(entry).Root;
                if (root is null) continue;
                foreach (var p in root.Elements().Where(e => e.Name.LocalName == "p")) ReadParagraph(p, doc.Blocks, ctx);
            }
            return doc;
        }
    }

    sealed record Ctx(ZipArchive Zip, Dictionary<string, string> Items);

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
        var sb = new StringBuilder();
        bool hadObject = false;
        void Flush()
        {
            var text = sb.ToString().TrimEnd('\n');
            if (text.Trim().Length > 0) output.Add(new Para(text));
            sb.Clear();
        }

        foreach (var run in p.Elements().Where(e => e.Name.LocalName == "run"))
        {
            foreach (var x in run.Elements())
            {
                switch (x.Name.LocalName)
                {
                    case "t":
                        foreach (var node in x.Nodes())
                        {
                            if (node is XText t) sb.Append(t.Value);
                            else if (node is XElement e)
                                switch (e.Name.LocalName)
                                {
                                    case "tab": sb.Append('\t'); break;
                                    case "lineBreak": sb.Append('\n'); break;
                                    case "nbSpace" or "fwSpace": sb.Append(' '); break;
                                    case "hyphen": sb.Append('-'); break;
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
                        foreach (var note in x.Elements().Where(e => e.Name.LocalName is "footNote" or "endNote"))
                        {
                            var notes = new List<Block>();
                            foreach (var np in note.Descendants().Where(e => e.Name.LocalName == "p")) ReadParagraph(np, notes, ctx);
                            Flush();
                            foreach (var n in notes) output.Add(n is Para para ? para with { Text = "※ " + para.Text } : n);
                        }
                        break;   // header, footer, column and page settings are left out
                }
            }
        }
        var rest = sb.ToString().TrimEnd('\n');
        if (rest.Trim().Length > 0 || !hadObject) output.Add(new Para(rest));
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
                foreach (var sub in tc.Elements().Where(e => e.Name.LocalName == "subList"))
                    foreach (var p in sub.Elements().Where(e => e.Name.LocalName == "p")) ReadParagraph(p, blocks, ctx);
                cells.Add(new Cell(row, col, rowSpan, colSpan, Int(sz, "width") / 5, blocks));
                colIndex = col + colSpan;
            }
            rowIndex++;
        }
        if (cells.Count > 0) output.Add(new Table(cells));
    }

    static int Int(XElement? e, string attr, int fallback = 0) =>
        e is not null && int.TryParse((string?)e.Attribute(attr), out var v) ? v : fallback;
}
