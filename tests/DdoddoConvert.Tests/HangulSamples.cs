using System.IO.Compression;
using System.Text;

namespace DdoddoConvert.Tests;

/// <summary>
/// Small Hangul documents made from code (no 한글 program needed): a paragraph, a 2 x 2 table whose
/// first row is one merged cell, and a picture.
/// </summary>
static class HangulSamples
{
    public const string Text = "한글 시험 문서 abc";
    public static readonly string[] CellTexts = ["병합된 칸", "왼쪽 칸", "오른쪽 칸"];

    // ---------- HWPX ----------

    public static void MakeHwpx(string path, byte[] png)
    {
        using var fs = new FileStream(path, FileMode.Create);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        Put(zip, "mimetype", "application/hwp+zip", CompressionLevel.NoCompression);
        Put(zip, "META-INF/manifest.xml", """<?xml version="1.0" encoding="UTF-8"?><odf:manifest xmlns:odf="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0"/>""");
        Put(zip, "Contents/content.hpf", """
            <?xml version="1.0" encoding="UTF-8"?>
            <opf:package xmlns:opf="http://www.idpf.org/2007/opf/"><opf:manifest>
            <opf:item id="header" href="Contents/header.xml" media-type="application/xml"/>
            <opf:item id="image1" href="BinData/image1.png" media-type="image/png" isEmbeded="1"/>
            <opf:item id="section0" href="Contents/section0.xml" media-type="application/xml"/>
            </opf:manifest><opf:spine><opf:itemref idref="header" linear="yes"/><opf:itemref idref="section0" linear="yes"/></opf:spine></opf:package>
            """);
        Put(zip, "Contents/section0.xml", $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <hs:sec xmlns:hs="http://www.hancom.co.kr/hwpml/2011/section" xmlns:hp="http://www.hancom.co.kr/hwpml/2011/paragraph" xmlns:hc="http://www.hancom.co.kr/hwpml/2011/core">
            <hp:p><hp:run><hp:t>{Text}</hp:t></hp:run></hp:p>
            <hp:p><hp:run><hp:tbl rowCnt="2" colCnt="2">
              <hp:tr><hp:tc><hp:subList><hp:p><hp:run><hp:t>{CellTexts[0]}</hp:t></hp:run></hp:p></hp:subList>
                <hp:cellAddr colAddr="0" rowAddr="0"/><hp:cellSpan colSpan="2" rowSpan="1"/><hp:cellSz width="42520" height="2000"/></hp:tc></hp:tr>
              <hp:tr><hp:tc><hp:subList><hp:p><hp:run><hp:t>{CellTexts[1]}</hp:t></hp:run></hp:p></hp:subList>
                <hp:cellAddr colAddr="0" rowAddr="1"/><hp:cellSpan colSpan="1" rowSpan="1"/><hp:cellSz width="21260" height="2000"/></hp:tc>
                <hp:tc><hp:subList><hp:p><hp:run><hp:t>{CellTexts[2]}</hp:t></hp:run></hp:p></hp:subList>
                <hp:cellAddr colAddr="1" rowAddr="1"/><hp:cellSpan colSpan="1" rowSpan="1"/><hp:cellSz width="21260" height="2000"/></hp:tc></hp:tr>
            </hp:tbl></hp:run></hp:p>
            <hp:p><hp:run><hp:pic><hp:curSz width="14400" height="9000"/><hc:img binaryItemIDRef="image1"/></hp:pic></hp:run></hp:p>
            </hs:sec>
            """);
        var e = zip.CreateEntry("BinData/image1.png", CompressionLevel.NoCompression);
        using var s = e.Open();
        s.Write(png);
    }

    static void Put(ZipArchive zip, string name, string text, CompressionLevel level = CompressionLevel.Optimal)
    {
        var e = zip.CreateEntry(name, level);
        using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
        w.Write(text);
    }

    // ---------- HWP 5 ----------

    public static void MakeHwp(string path, byte[] png)
    {
        var header = new byte[256];
        Encoding.ASCII.GetBytes("HWP Document File").CopyTo(header, 0);
        BitConverter.GetBytes(0x05000300u).CopyTo(header, 32);   // version 5.0.3.0, not compressed, no password

        var docInfo = new MemoryStream();
        // BIN_DATA: embedded (type 1), id 1, extension "png".
        Rec(docInfo, 0x12, 0, [.. U16(1), .. U16(1), .. U16(3), .. Encoding.Unicode.GetBytes("png")]);

        var body = new MemoryStream();
        Paragraph(body, 0, Text + "\r");
        // Table paragraph: one extended control (code 11, 8 units) then the paragraph end.
        Rec(body, 0x42, 0, ParaHeader());
        Rec(body, 0x43, 1, ControlText());
        Rec(body, 0x47, 1, CtrlId("tbl "));
        Rec(body, 0x4D, 2, [.. U32(0), .. U16(2), .. U16(2)]);
        Cell(body, 0, 0, 2, 42520, CellTexts[0]);
        Cell(body, 0, 1, 1, 21260, CellTexts[1]);
        Cell(body, 1, 1, 1, 21260, CellTexts[2]);
        // Picture paragraph: a drawing object ("gso ") 14400 x 9000 HWPUNIT holding picture BinData 1.
        Rec(body, 0x42, 0, ParaHeader());
        Rec(body, 0x43, 1, ControlText());
        var gso = new byte[46];
        CtrlId("gso ").CopyTo(gso, 0);
        BitConverter.GetBytes(14400u).CopyTo(gso, 16);
        BitConverter.GetBytes(9000u).CopyTo(gso, 20);
        Rec(body, 0x47, 1, gso);
        Rec(body, 0x4C, 2, new byte[200]);
        var pic = new byte[80];
        BitConverter.GetBytes((ushort)1).CopyTo(pic, 71);
        Rec(body, 0x55, 3, pic);

        Cfb.Write(path,
        [
            ("FileHeader", header),
            ("DocInfo", docInfo.ToArray()),
            ("BodyText/Section0", body.ToArray()),
            ("BinData/BIN0001.png", png),
            ("\u0005HwpSummaryInformation", new byte[64]),
        ]);
    }

    static void Cell(Stream s, int col, int row, int colSpan, int width, string text)
    {
        var d = new byte[34];
        BitConverter.GetBytes((short)1).CopyTo(d, 0);
        BitConverter.GetBytes((ushort)col).CopyTo(d, 8);
        BitConverter.GetBytes((ushort)row).CopyTo(d, 10);
        BitConverter.GetBytes((ushort)colSpan).CopyTo(d, 12);
        BitConverter.GetBytes((ushort)1).CopyTo(d, 14);
        BitConverter.GetBytes((uint)width).CopyTo(d, 16);
        Rec(s, 0x48, 2, d);
        Paragraph(s, 2, text + "\r");
    }

    static void Paragraph(Stream s, int level, string text)
    {
        Rec(s, 0x42, level, ParaHeader());
        Rec(s, 0x43, level + 1, Encoding.Unicode.GetBytes(text));
    }

    static byte[] ParaHeader() => new byte[22];

    static byte[] ControlText()
    {
        var units = new ushort[] { 11, 0, 0, 0, 0, 0, 0, 11, 13 };
        return units.SelectMany(u => BitConverter.GetBytes(u)).ToArray();
    }

    static byte[] CtrlId(string id) => [(byte)id[3], (byte)id[2], (byte)id[1], (byte)id[0]];

    static void Rec(Stream s, int tag, int level, byte[] data)
    {
        s.Write(BitConverter.GetBytes((uint)(tag | (level << 10) | (data.Length << 20))));
        s.Write(data);
    }

    static byte[] U16(int v) => BitConverter.GetBytes((ushort)v);
    static byte[] U32(uint v) => BitConverter.GetBytes(v);

    /// <summary>A minimal compound file writer (512-byte sectors, no mini stream: the cutoff is set to 0).</summary>
    static class Cfb
    {
        const uint End = 0xFFFFFFFE, Free = 0xFFFFFFFF, FatSect = 0xFFFFFFFD, None = 0xFFFFFFFF;

        sealed class Node
        {
            public string Name = "";
            public int Type;               // 1 storage, 2 stream, 5 root
            public byte[] Data = [];
            public List<Node> Kids = [];
            public int Index;
            public uint Start = End;
        }

        public static void Write(string path, (string Path, byte[] Data)[] streams)
        {
            var root = new Node { Name = "Root Entry", Type = 5 };
            foreach (var (p, bytes) in streams)
            {
                var parts = p.Split('/');
                var at = root;
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    var next = at.Kids.FirstOrDefault(k => k.Name == parts[i]);
                    if (next is null) { next = new Node { Name = parts[i], Type = 1 }; at.Kids.Add(next); }
                    at = next;
                }
                at.Kids.Add(new Node { Name = parts[^1], Type = 2, Data = bytes });
            }
            var all = new List<Node>();
            void Flatten(Node n) { n.Index = all.Count; all.Add(n); foreach (var k in n.Kids) Flatten(k); }
            Flatten(root);

            int dirSectors = (all.Count * 128 + 511) / 512;
            var fat = new List<uint> { FatSect };
            int firstDir = fat.Count;
            for (int i = 0; i < dirSectors; i++) fat.Add(i == dirSectors - 1 ? End : (uint)(fat.Count + 1));
            var data = new MemoryStream();
            foreach (var n in all.Where(n => n.Type == 2 && n.Data.Length > 0))
            {
                int count = (n.Data.Length + 511) / 512;
                n.Start = (uint)fat.Count;
                for (int i = 0; i < count; i++) fat.Add(i == count - 1 ? End : (uint)(fat.Count + 1));
                data.Write(n.Data);
                data.Write(new byte[count * 512 - n.Data.Length]);
            }
            if (fat.Count > 128) throw new InvalidOperationException("sample too big for one FAT sector");
            while (fat.Count < 128) fat.Add(Free);

            var h = new byte[512];
            new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(h, 0);
            BitConverter.GetBytes((ushort)0x3E).CopyTo(h, 0x18);
            BitConverter.GetBytes((ushort)3).CopyTo(h, 0x1A);
            BitConverter.GetBytes((ushort)0xFFFE).CopyTo(h, 0x1C);
            BitConverter.GetBytes((ushort)9).CopyTo(h, 0x1E);
            BitConverter.GetBytes((ushort)6).CopyTo(h, 0x20);
            BitConverter.GetBytes(1u).CopyTo(h, 0x2C);
            BitConverter.GetBytes((uint)firstDir).CopyTo(h, 0x30);
            BitConverter.GetBytes(0u).CopyTo(h, 0x38);          // mini stream cutoff 0: every stream in normal sectors
            BitConverter.GetBytes(End).CopyTo(h, 0x3C);
            BitConverter.GetBytes(End).CopyTo(h, 0x44);
            for (int i = 0; i < 109; i++) BitConverter.GetBytes(i == 0 ? 0u : Free).CopyTo(h, 0x4C + i * 4);

            var dir = new byte[dirSectors * 512];
            for (int i = all.Count * 128; i < dir.Length; i += 128)
            {
                BitConverter.GetBytes(None).CopyTo(dir, i + 68);
                BitConverter.GetBytes(None).CopyTo(dir, i + 72);
                BitConverter.GetBytes(None).CopyTo(dir, i + 76);
            }
            foreach (var n in all)
            {
                int o = n.Index * 128;
                var name = Encoding.Unicode.GetBytes(n.Name);
                name.CopyTo(dir, o);
                BitConverter.GetBytes((ushort)(name.Length + 2)).CopyTo(dir, o + 64);
                dir[o + 66] = (byte)n.Type;
                dir[o + 67] = 1;   // black
                // Siblings as a chain of right links (a valid, if unbalanced, tree).
                var parent = all.FirstOrDefault(p => p.Kids.Contains(n));
                int pos = parent?.Kids.IndexOf(n) ?? -1;
                uint right = parent is not null && pos + 1 < parent.Kids.Count ? (uint)parent.Kids[pos + 1].Index : None;
                BitConverter.GetBytes(None).CopyTo(dir, o + 68);
                BitConverter.GetBytes(right).CopyTo(dir, o + 72);
                BitConverter.GetBytes(n.Kids.Count > 0 ? (uint)n.Kids[0].Index : None).CopyTo(dir, o + 76);
                BitConverter.GetBytes(n.Start).CopyTo(dir, o + 116);
                BitConverter.GetBytes((uint)n.Data.Length).CopyTo(dir, o + 120);
            }

            using var fs = new FileStream(path, FileMode.Create);
            fs.Write(h);
            foreach (var f in fat) fs.Write(BitConverter.GetBytes(f));
            fs.Write(dir);
            data.Position = 0;
            data.CopyTo(fs);
        }
    }
}
