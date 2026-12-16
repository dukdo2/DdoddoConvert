using System.IO.Compression;
using System.Text;

namespace DdoddoConvert.Core.Engines.Hangul;

/// <summary>
/// Reads the text, tables and pictures of an HWP 5 document (한글 2002 and later, ".hwp").
/// Character and paragraph formatting (fonts, sizes, bold/italic/underline, colours, alignment, indents,
/// line spacing), cell shading and the page setup are kept; positions of floating objects are not.
/// Format: 한글문서파일형식 5.0 (Hancom, published for anyone to implement).
/// </summary>
internal static class HwpReader
{
    const int Begin = 0x10;
    const int TagBinData = Begin + 2;
    const int TagParaHeader = Begin + 50, TagParaText = Begin + 51, TagCharShape = Begin + 52, TagCtrlHeader = Begin + 55,
        TagListHeader = Begin + 56, TagShapeComponent = Begin + 60, TagTable = Begin + 61, TagPicture = Begin + 69, TagEquation = Begin + 72;
    const int TagDocMappings = Begin + 1, TagDocFaceName = Begin + 3, TagDocBorderFill = Begin + 4, TagDocCharShape = Begin + 5,
        TagDocParaShape = Begin + 9, TagPageDef = Begin + 73;

    sealed class Rec
    {
        public int Tag, Level;
        public byte[] Data = [];
        public List<Rec> Children = [];
    }

    public static HangulDoc Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Cfb cfb;
        try { cfb = new Cfb(bytes); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
        { throw new ConversionException("한글 문서를 읽지 못했습니다. 파일이 손상되었을 수 있습니다.", ex); }

        var header = cfb.Read("FileHeader");
        if (header is null || header.Length < 40 || !Encoding.ASCII.GetString(header, 0, 17).StartsWith("HWP Document File"))
            throw new ConversionException("한글 문서(HWP 5.0 이후)가 아닙니다. 한글 97 이전 문서는 바꿀 수 없습니다.");
        uint props = BitConverter.ToUInt32(header, 36);
        bool compressed = (props & 1) != 0;
        if ((props & 2) != 0) throw new ConversionException("암호가 걸린 한글 문서는 바꿀 수 없습니다.");
        if ((props & 4) != 0) throw new ConversionException("배포용 한글 문서는 내용이 잠겨 있어 바꿀 수 없습니다.");

        var docInfo = Records(Unpack(cfb.Read("DocInfo"), compressed));
        var ctx = new Ctx(cfb, compressed);
        int binIndex = 0;
        var pendingCharShapes = new List<byte[]>();
        foreach (var r in docInfo)
        {
            if (r.Tag == TagBinData && r.Data.Length >= 2)
            {
                binIndex++;
                int type = BitConverter.ToUInt16(r.Data, 0) & 0xF;
                if (type == 1 && r.Data.Length >= 6)      // embedded: id, extension
                {
                    int id = BitConverter.ToUInt16(r.Data, 2);
                    var ext = Str(r.Data, 4);
                    ctx.BinData[binIndex] = (id, ext);
                }
            }
            else if (r.Tag == TagDocMappings) HangulStyleMapper.ReadMappings(r.Data, ctx.Fonts);
            else if (r.Tag == TagDocFaceName) ctx.Fonts.Faces.Add(HangulStyleMapper.ReadFaceName(r.Data));
            else if (r.Tag == TagDocBorderFill)
            {
                ctx.FillColors.Add(HangulStyleMapper.ReadBorderFillColor(r.Data));
                ctx.Borders.Add(HangulStyleMapper.ReadBorders(r.Data));
            }
            else if (r.Tag == TagDocCharShape) pendingCharShapes.Add(r.Data);
            else if (r.Tag == TagDocParaShape) ctx.ParaStyles.Add(HangulStyleMapper.ReadParaShape(r.Data));
        }
        // Face names come before the shapes in DocInfo, but the table is complete only here.
        foreach (var d in pendingCharShapes) ctx.CharStyles.Add(HangulStyleMapper.ReadCharShape(d, ctx.Fonts));

        var doc = new HangulDoc();
        for (int s = 0; ; s++)
        {
            var section = cfb.Read($"BodyText/Section{s}");
            if (section is null) break;
            var tree = Tree(Records(Unpack(section, compressed)));
            ReadParagraphs(tree, 0, tree.Count, doc.Blocks, ctx);
        }
        doc.Page = ctx.Page;
        doc.HeaderParas.AddRange(ctx.Header);
        doc.FooterParas.AddRange(ctx.Footer);
        return doc;
    }

    sealed class Ctx(Cfb cfb, bool compressed)
    {
        public readonly List<CellBorders?> Borders = [];
        public List<Para> Header = [], Footer = [];
        public readonly Cfb Cfb = cfb;
        public readonly bool Compressed = compressed;
        public readonly Dictionary<int, (int Id, string Ext)> BinData = [];
        public readonly HangulStyleMapper.FontTable Fonts = new();
        public readonly List<CharStyle> CharStyles = [];
        public readonly List<ParaStyle> ParaStyles = [];
        public readonly List<string> FillColors = [];
        public PageSetup? Page;
    }

    static byte[] Unpack(byte[]? data, bool compressed)
    {
        if (data is null) return [];
        if (!compressed) return data;
        try
        {
            using var z = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress);
            using var ms = new MemoryStream();
            z.CopyTo(ms);
            return ms.ToArray();
        }
        catch (InvalidDataException ex) { throw new ConversionException("한글 문서를 읽지 못했습니다. 파일이 손상되었을 수 있습니다.", ex); }
    }

    static List<Rec> Records(byte[] data)
    {
        var list = new List<Rec>();
        int pos = 0;
        while (pos + 4 <= data.Length)
        {
            uint h = BitConverter.ToUInt32(data, pos);
            pos += 4;
            int size = (int)(h >> 20);
            if (size == 0xFFF)
            {
                if (pos + 4 > data.Length) break;
                size = BitConverter.ToInt32(data, pos);
                pos += 4;
            }
            if (size < 0 || pos + size > data.Length) break;
            list.Add(new Rec { Tag = (int)(h & 0x3FF), Level = (int)((h >> 10) & 0x3FF), Data = data.AsSpan(pos, size).ToArray() });
            pos += size;
        }
        return list;
    }

    /// <summary>Nests each record under the closest earlier record of a lower level.</summary>
    static List<Rec> Tree(List<Rec> flat)
    {
        var roots = new List<Rec>();
        var stack = new List<Rec>();
        foreach (var r in flat)
        {
            while (stack.Count > 0 && stack[^1].Level >= r.Level) stack.RemoveAt(stack.Count - 1);
            if (stack.Count == 0) roots.Add(r); else stack[^1].Children.Add(r);
            stack.Add(r);
        }
        return roots;
    }

    /// <summary>Paragraphs among siblings[from..to): each PARA_HEADER with its text and controls.</summary>
    static void ReadParagraphs(List<Rec> siblings, int from, int to, List<Block> output, Ctx ctx)
    {
        for (int i = from; i < to; i++)
            if (siblings[i].Tag == TagParaHeader) ReadParagraph(siblings[i], output, ctx);
    }

    static void ReadParagraph(Rec para, List<Block> output, Ctx ctx)
    {
        var textRec = para.Children.FirstOrDefault(c => c.Tag == TagParaText);
        var controls = para.Children.Where(c => c.Tag == TagCtrlHeader).ToList();
        int nextControl = 0;

        var style = ParaStyle.Default;
        if (para.Data.Length >= 10)
        {
            int ps = BitConverter.ToUInt16(para.Data, 8);
            if (ps < ctx.ParaStyles.Count) style = ctx.ParaStyles[ps];
        }

        // (position in the paragraph text in code units, character shape) pairs, in order.
        var marks = new List<(uint Pos, int Id)>();
        var shapes = para.Children.FirstOrDefault(c => c.Tag == TagCharShape);
        if (shapes is not null)
            for (int k = 0; k + 8 <= shapes.Data.Length; k += 8)
                marks.Add((BitConverter.ToUInt32(shapes.Data, k), (int)BitConverter.ToUInt32(shapes.Data, k + 4)));
        marks.Sort((a, b) => a.Pos.CompareTo(b.Pos));
        CharStyle StyleOf(int id) => id >= 0 && id < ctx.CharStyles.Count ? ctx.CharStyles[id] : CharStyle.Default;

        var runs = new List<TextRun>();
        var sb = new StringBuilder();
        int mark = 0;
        var current = marks.Count > 0 ? StyleOf(marks[0].Id) : CharStyle.Default;
        void CloseRun()
        {
            if (sb.Length > 0) runs.Add(new TextRun(sb.ToString(), current));
            sb.Clear();
        }
        // Text at code unit "unit": a new run starts where the character shape changes.
        void Add(string text, int unit)
        {
            while (mark + 1 < marks.Count && marks[mark + 1].Pos <= (uint)unit) mark++;
            var st = marks.Count > 0 ? StyleOf(marks[mark].Id) : CharStyle.Default;
            if (st != current) { CloseRun(); current = st; }
            sb.Append(text);
        }
        void Flush(bool always)
        {
            CloseRun();
            var para2 = Para.Make(runs, style);
            if (always || para2.Text.Trim().Length > 0) output.Add(para2);
            runs.Clear();
        }
        bool HasText() => sb.Length > 0 || runs.Count > 0;

        bool hadObject = false;
        if (textRec is not null)
        {
            var d = textRec.Data;
            for (int p = 0; p + 1 < d.Length; )
            {
                int unit = p / 2;   // ordinary characters are one code unit, inline and extended controls eight
                char ch = (char)BitConverter.ToUInt16(d, p);
                if (ch >= 32) { Add(ch.ToString(), unit); p += 2; continue; }
                switch (ch)
                {
                    case '\n': Add("\n", unit); p += 2; break;      // line break
                    case '\r': p += 2; break;                        // end of paragraph
                    case (char)24: Add("-", unit); p += 2; break;    // hyphen
                    case (char)30 or (char)31: Add(" ", unit); p += 2; break;   // non-breaking / fixed-width space
                    case (char)0 or (char)25 or (char)26 or (char)27 or (char)28 or (char)29: p += 2; break;
                    case '\t': Add("\t", unit); p += 16; break;      // inline control, 8 code units
                    case (char)4 or (char)5 or (char)6 or (char)7 or (char)8 or (char)19 or (char)20: p += 16; break;
                    default:
                        // Extended control (table, picture, text box, footnote, ...): one CTRL_HEADER each, in order.
                        p += 16;
                        if (nextControl < controls.Count)
                        {
                            var ctrl = controls[nextControl++];
                            if (HasText()) Flush(false);
                            if (ReadControl(ctrl, output, ctx)) hadObject = true;
                        }
                        break;
                }
            }
        }
        if (HasText() || (!hadObject && textRec is not null)) Flush(!hadObject);
        else if (textRec is null && !hadObject) output.Add(Para.Make([], style));
        // Controls without a marker in the text (should not happen) are still read.
        while (nextControl < controls.Count) ReadControl(controls[nextControl++], output, ctx);
    }

    static string CtrlId(Rec ctrl) => ctrl.Data.Length < 4 ? "" :
        new string([(char)ctrl.Data[3], (char)ctrl.Data[2], (char)ctrl.Data[1], (char)ctrl.Data[0]]);

    /// <summary>Returns true when something was added (a table, a picture, the text of a box).</summary>
    static bool ReadControl(Rec ctrl, List<Block> output, Ctx ctx)
    {
        var id = CtrlId(ctrl);
        switch (id)
        {
            case "tbl ": return ReadTable(ctrl, output, ctx);
            case "gso ":
            {
                int before = output.Count;
                ReadShape(ctrl.Children, output, ctx);
                // One picture: use its size on the page (ctrl id, properties, y, x, then width and height in HWPUNIT).
                var added = output.Skip(before).OfType<Picture>().ToList();
                if (added.Count == 1 && ctrl.Data.Length >= 24)
                {
                    int w = (int)(BitConverter.ToUInt32(ctrl.Data, 16) / 5), h = (int)(BitConverter.ToUInt32(ctrl.Data, 20) / 5);
                    if (w is > 50 and < 40000 && h is > 50 and < 60000)
                        output[output.IndexOf(added[0])] = added[0] with { WidthTwips = w, HeightTwips = h };
                }
                return output.Count > before;
            }
            case "fn  " or "en  ":
            {
                // Footnotes and endnotes: their text after the paragraph, marked.
                var notes = new List<Block>();
                ReadLists(ctrl.Children, notes, ctx);
                foreach (var n in notes) output.Add(n is Para p ? p.Prefixed("※ ") : n);
                return notes.Count > 0;
            }
            case "head" or "foot":
            {
                // Page header and footer: the first of each is kept (as text), not the even/odd variants.
                var inner = new List<Block>();
                ReadLists(ctrl.Children, inner, ctx);
                var paras = HangulDoc.FlattenToParas(inner);
                if (id == "head" && ctx.Header.Count == 0) ctx.Header = paras;
                else if (id == "foot" && ctx.Footer.Count == 0) ctx.Footer = paras;
                return false;
            }
            case "secd":
            {
                var def = ctrl.Children.FirstOrDefault(c => c.Tag == TagPageDef);
                if (def is not null && ctx.Page is null) ctx.Page = HangulStyleMapper.ReadPageDef(def.Data);
                return false;
            }
            case "eqed":
            {
                // Equations: their script as text ("x = {-b +- sqrt {b^2 - 4ac}} over {2a}").
                var eq = ctrl.Children.FirstOrDefault(c => c.Tag == TagEquation);
                var script = eq is null ? "" : Str(eq.Data, 4).Trim();
                if (script.Length == 0) return false;
                output.Add(new Para("[수식] " + script));
                return true;
            }
            default: return false;   // header/footer, section and column settings, fields, page numbers
        }
    }

    /// <summary>Drawing objects: pictures, text boxes, and groups of them.</summary>
    static void ReadShape(List<Rec> children, List<Block> output, Ctx ctx)
    {
        foreach (var c in children)
        {
            if (c.Tag == TagPicture) AddPicture(c, output, ctx);
            else if (c.Tag == TagListHeader) { }   // its paragraphs follow as siblings and are read below
            if (c.Tag == TagShapeComponent) ReadShape(c.Children, output, ctx);
        }
        ReadLists(children, output, ctx);
    }

    static void ReadLists(List<Rec> children, List<Block> output, Ctx ctx)
    {
        ReadParagraphs(children, 0, children.Count, output, ctx);
        foreach (var c in children.Where(c => c.Tag == TagListHeader))
            ReadParagraphs(c.Children, 0, c.Children.Count, output, ctx);
    }

    static void AddPicture(Rec pic, List<Block> output, Ctx ctx)
    {
        // border color, thickness, properties (12) + 4 corner points (32) + crop (16) + padding (8)
        // + brightness, contrast, effect (3), then the BinData id.
        const int binIdOffset = 71;
        if (pic.Data.Length < binIdOffset + 2) return;
        int binItem = BitConverter.ToUInt16(pic.Data, binIdOffset);
        if (!ctx.BinData.TryGetValue(binItem, out var bin)) return;
        var name = $"BinData/BIN{bin.Id:X4}.{bin.Ext}";
        var raw = ctx.Cfb.Read(name) ?? ctx.Cfb.Names.Where(n => n.StartsWith($"BinData/BIN{bin.Id:X4}.", StringComparison.OrdinalIgnoreCase)).Select(ctx.Cfb.Read).FirstOrDefault();
        if (raw is null) return;
        byte[] data;
        try { data = ctx.Compressed ? Unpack(raw, true) : raw; }
        catch (ConversionException) { data = raw; }   // some pictures are stored uncompressed
        if (data.Length == 0) return;
        output.Add(new Picture(data, bin.Ext));
    }

    static bool ReadTable(Rec ctrl, List<Block> output, Ctx ctx)
    {
        var kids = ctrl.Children;
        var cells = new List<Cell>();
        // The table's own cell padding (used by cells that give none): TABLE record, 10 bytes in.
        var tableRec = kids.FirstOrDefault(k => k.Tag == TagTable);
        var tablePadding = tableRec is null ? null : HangulStyleMapper.ReadPadding(tableRec.Data, 10);
        for (int i = 0; i < kids.Count; i++)
        {
            if (kids[i].Tag != TagListHeader) continue;
            var d = kids[i].Data;
            if (d.Length < 20) continue;
            int col = BitConverter.ToUInt16(d, 8), row = BitConverter.ToUInt16(d, 10);
            int colSpan = BitConverter.ToUInt16(d, 12), rowSpan = BitConverter.ToUInt16(d, 14);
            int width = (int)(BitConverter.ToUInt32(d, 16) / 5);   // HWPUNIT (1/7200 in) -> twips
            int end = i + 1;
            while (end < kids.Count && kids[end].Tag != TagListHeader) end++;
            var blocks = new List<Block>();
            ReadParagraphs(kids, i + 1, end, blocks, ctx);
            ReadParagraphs(kids[i].Children, 0, kids[i].Children.Count, blocks, ctx);
            string bg = "", valign = "";
            CellBorders? borders = null;
            if (d.Length >= 34)
            {
                int fill = BitConverter.ToUInt16(d, 32) - 1;   // 1-based; 0 = none
                if (fill >= 0 && fill < ctx.FillColors.Count) bg = ctx.FillColors[fill];
                if (fill >= 0 && fill < ctx.Borders.Count) borders = ctx.Borders[fill];
            }
            if (d.Length >= 6) valign = ((BitConverter.ToUInt32(d, 2) >> 5) & 3) switch { 1 => "center", 2 => "bottom", _ => "" };
            // Cell padding: left, right, top, bottom (HWPUNIT) after the height; all zero means the table's own.
            var padding = HangulStyleMapper.ReadPadding(d, 24) ?? tablePadding;
            cells.Add(new Cell(row, col, rowSpan, colSpan, width, blocks, bg, valign, borders, padding));
        }
        if (cells.Count == 0) return false;
        output.Add(new Table(cells));
        return true;
    }

    static string Str(byte[] d, int off)
    {
        if (off + 2 > d.Length) return "";
        int n = BitConverter.ToUInt16(d, off);
        if (off + 2 + n * 2 > d.Length) return "";
        return Encoding.Unicode.GetString(d, off + 2, n * 2);
    }

    /// <summary>For investigating documents: record tags and control ids of every section.</summary>
    /// <summary>The short preview text 한글 keeps in every document (used by the tests to check nothing is missed).</summary>
    internal static string PreviewText(string path)
    {
        var cfb = new Cfb(File.ReadAllBytes(path));
        var b = cfb.Read("PrvText");
        return b is null ? "" : Encoding.Unicode.GetString(b);
    }

    internal static string Dump(string path)
    {
        var cfb = new Cfb(File.ReadAllBytes(path));
        bool compressed = (BitConverter.ToUInt32(cfb.Read("FileHeader")!, 36) & 1) != 0;
        var sb = new StringBuilder();
        sb.AppendLine("streams: " + string.Join(", ", cfb.Names));
        for (int s = 0; cfb.Read($"BodyText/Section{s}") is { } sec; s++)
        {
            var recs = Records(Unpack(sec, compressed));
            sb.AppendLine($"section {s}: " + string.Join(" ", recs.GroupBy(r => r.Tag).OrderBy(g => g.Key).Select(g => $"{g.Key}x{g.Count()}")));
            sb.AppendLine("  controls: " + string.Join(" ", recs.Where(r => r.Tag == TagCtrlHeader).Select(r => CtrlId(r)).GroupBy(x => x).Select(g => $"'{g.Key}'x{g.Count()}")));
        }
        return sb.ToString();
    }
}
