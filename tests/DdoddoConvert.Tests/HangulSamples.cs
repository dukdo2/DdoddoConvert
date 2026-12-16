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

    // ---------- documents with formatting ----------

    /// <summary>
    /// An HWP 5 file with styles: fonts Batang and Gungsuh (Hangul) and Arial (English), five character shapes
    /// (plain, bold, italic + underline + red, 20 pt in the second font, yellow shade + superscript), three
    /// paragraph shapes, a green shaded and vertically centred cell and a landscape page.
    /// </summary>
    public static void MakeStyledHwp(string path)
    {
        var header = new byte[256];
        Encoding.ASCII.GetBytes("HWP Document File").CopyTo(header, 0);
        BitConverter.GetBytes(0x05000300u).CopyTo(header, 32);

        var docInfo = new MemoryStream();
        Rec(docInfo, 0x11, 0, [.. U32(0), .. U32(2), .. U32(1), .. U32(0), .. U32(0), .. U32(0), .. U32(0), .. U32(0)]);
        foreach (var face in new[] { "Batang", "Gungsuh", "Arial" })
            Rec(docInfo, 0x13, 0, [0, .. U16(face.Length), .. Encoding.Unicode.GetBytes(face)]);
        var fill = new byte[48];
        BitConverter.GetBytes(1u).CopyTo(fill, 32);
        BitConverter.GetBytes(0x0000FF00u).CopyTo(fill, 36);   // green (COLORREF 0x00BBGGRR)
        Rec(docInfo, 0x14, 0, fill);
        Rec(docInfo, 0x15, 0, CharShape(0, 1000, 0, 0));
        Rec(docInfo, 0x15, 0, CharShape(0, 1000, 2, 0));                                // bold
        Rec(docInfo, 0x15, 0, CharShape(0, 1000, 1 | (1u << 2), 0x000000FFu));          // italic, underline, red
        Rec(docInfo, 0x15, 0, CharShape(1, 2000, 0, 0));                                // 20 pt, second font
        Rec(docInfo, 0x15, 0, CharShape(0, 1000, 1u << 15, 0, 0x0000FFFFu));            // superscript, yellow shade
        Rec(docInfo, 0x19, 0, ParaShape(1, 0, 0, 0, 0, 0, 0));
        Rec(docInfo, 0x19, 0, ParaShape(3, 0, 0, 0, 0, 0, 0));                          // centred
        Rec(docInfo, 0x19, 0, ParaShape(2, 20000, 4000, -2000, 10000, 6000, 160));     // right, indents, spacing

        var body = new MemoryStream();
        // Paragraph with the section definition (landscape A4) and centred text in five styles.
        Rec(body, 0x42, 0, ParaHeader(1));
        Rec(body, 0x43, 1, [.. SecdText(), .. Encoding.Unicode.GetBytes("AAAA BBBB CCCC DDDD EEEE\r")]);
        Rec(body, 0x44, 1, [.. Pair(0, 0), .. Pair(5 + 8, 1), .. Pair(10 + 8, 2), .. Pair(15 + 8, 3), .. Pair(20 + 8, 4)]);
        var secd = new byte[40];
        CtrlId("secd").CopyTo(secd, 0);
        Rec(body, 0x47, 1, secd);
        var page = new byte[40];
        BitConverter.GetBytes(59528u).CopyTo(page, 0);
        BitConverter.GetBytes(84188u).CopyTo(page, 4);
        BitConverter.GetBytes(8504u).CopyTo(page, 8);
        BitConverter.GetBytes(8504u).CopyTo(page, 12);
        BitConverter.GetBytes(5668u).CopyTo(page, 16);
        BitConverter.GetBytes(4252u).CopyTo(page, 20);
        BitConverter.GetBytes(4252u).CopyTo(page, 24);
        BitConverter.GetBytes(4252u).CopyTo(page, 28);
        BitConverter.GetBytes(1u).CopyTo(page, 36);   // landscape
        Rec(body, 0x59, 2, page);
        // "AB", a tab (8 code units), "CD" in the italic shape from unit 10.
        Rec(body, 0x42, 0, ParaHeader(2));
        var text2 = new List<byte>();
        text2.AddRange(Encoding.Unicode.GetBytes("AB"));
        text2.AddRange(U16(9));
        for (int i = 0; i < 7; i++) text2.AddRange(U16(0));
        text2.AddRange(Encoding.Unicode.GetBytes("CD\r"));
        Rec(body, 0x43, 1, text2.ToArray());
        Rec(body, 0x44, 1, [.. Pair(0, 0), .. Pair(10, 2)]);
        // Table with one cell: green fill, centred vertically.
        Rec(body, 0x42, 0, ParaHeader(0));
        Rec(body, 0x43, 1, ControlText());
        Rec(body, 0x47, 1, CtrlId("tbl "));
        Rec(body, 0x4D, 2, [.. U32(0), .. U16(1), .. U16(1)]);
        var cell = new byte[34];
        BitConverter.GetBytes((short)1).CopyTo(cell, 0);
        BitConverter.GetBytes(1u << 5).CopyTo(cell, 2);
        BitConverter.GetBytes((ushort)1).CopyTo(cell, 12);
        BitConverter.GetBytes((ushort)1).CopyTo(cell, 14);
        BitConverter.GetBytes(40000u).CopyTo(cell, 16);
        BitConverter.GetBytes((ushort)1).CopyTo(cell, 32);
        Rec(body, 0x48, 2, cell);
        Paragraph(body, 2, "Cell\r");

        Cfb.Write(path,
        [
            ("FileHeader", header),
            ("DocInfo", docInfo.ToArray()),
            ("BodyText/Section0", body.ToArray()),
        ]);
    }

    static byte[] CharShape(int hangulFont, int baseSize, uint attrs, uint color, uint shade = 0xFFFFFFFF)
    {
        var d = new byte[72];
        BitConverter.GetBytes((ushort)hangulFont).CopyTo(d, 0);
        BitConverter.GetBytes((ushort)0).CopyTo(d, 2);
        for (int i = 14; i < 42; i++) d[i] = i is >= 28 and < 35 ? (byte)100 : (byte)100;
        BitConverter.GetBytes(baseSize).CopyTo(d, 42);
        BitConverter.GetBytes(attrs).CopyTo(d, 46);
        BitConverter.GetBytes(color).CopyTo(d, 52);
        BitConverter.GetBytes(0u).CopyTo(d, 56);
        BitConverter.GetBytes(shade).CopyTo(d, 60);
        return d;
    }

    static byte[] ParaShape(int align, int left, int right, int indent, int before, int after, int linePercent)
    {
        var d = new byte[54];
        BitConverter.GetBytes((uint)(align << 2)).CopyTo(d, 0);
        BitConverter.GetBytes(left).CopyTo(d, 4);
        BitConverter.GetBytes(right).CopyTo(d, 8);
        BitConverter.GetBytes(indent).CopyTo(d, 12);
        BitConverter.GetBytes(before).CopyTo(d, 16);
        BitConverter.GetBytes(after).CopyTo(d, 20);
        BitConverter.GetBytes(linePercent).CopyTo(d, 24);
        return d;
    }

    static byte[] ParaHeader(int paraShape)
    {
        var d = new byte[22];
        BitConverter.GetBytes((ushort)paraShape).CopyTo(d, 8);
        return d;
    }

    static byte[] Pair(int pos, int id) => [.. U32((uint)pos), .. U32((uint)id)];

    /// <summary>Control code 2 (section definition, 8 code units).</summary>
    static byte[] SecdText() => new ushort[] { 2, 0, 0, 0, 0, 0, 0, 2 }.SelectMany(u => BitConverter.GetBytes(u)).ToArray();

    /// <summary>
    /// An HWPX file with styles in Contents/header.xml: the same shapes as <see cref="MakeStyledHwp"/>, referenced
    /// by paraPrIDRef and charPrIDRef.
    /// </summary>
    public static void MakeStyledHwpx(string path)
    {
        using var fs = new FileStream(path, FileMode.Create);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        Put(zip, "mimetype", "application/hwp+zip", CompressionLevel.NoCompression);
        Put(zip, "Contents/content.hpf", """
            <?xml version="1.0" encoding="UTF-8"?>
            <opf:package xmlns:opf="http://www.idpf.org/2007/opf/"><opf:manifest>
            <opf:item id="header" href="Contents/header.xml" media-type="application/xml"/>
            <opf:item id="section0" href="Contents/section0.xml" media-type="application/xml"/>
            </opf:manifest><opf:spine><opf:itemref idref="header" linear="yes"/><opf:itemref idref="section0" linear="yes"/></opf:spine></opf:package>
            """);
        Put(zip, "Contents/header.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <hh:head xmlns:hh="http://www.hancom.co.kr/hwpml/2011/head" xmlns:hc="http://www.hancom.co.kr/hwpml/2011/core"><hh:refList>
            <hh:fontfaces>
              <hh:fontface lang="HANGUL"><hh:font id="0" face="Batang"/><hh:font id="1" face="Gungsuh"/></hh:fontface>
              <hh:fontface lang="LATIN"><hh:font id="0" face="Arial"/></hh:fontface>
            </hh:fontfaces>
            <hh:borderFills><hh:borderFill id="1"><hc:fillBrush><hc:winBrush faceColor="#00FF00" hatchColor="#000000" alpha="0"/></hc:fillBrush></hh:borderFill></hh:borderFills>
            <hh:charProperties>
              <hh:charPr id="0" height="1000" textColor="#000000" shadeColor="none"><hh:fontRef hangul="0" latin="0"/></hh:charPr>
              <hh:charPr id="1" height="1000" textColor="#000000" shadeColor="none"><hh:fontRef hangul="0" latin="0"/><hh:bold/></hh:charPr>
              <hh:charPr id="2" height="1000" textColor="#FF0000" shadeColor="none"><hh:fontRef hangul="0" latin="0"/><hh:italic/><hh:underline type="BOTTOM" shape="SOLID" color="#000000"/><hh:strikeout shape="NONE"/></hh:charPr>
              <hh:charPr id="3" height="2000" textColor="#000000" shadeColor="none"><hh:fontRef hangul="1" latin="0"/></hh:charPr>
              <hh:charPr id="4" height="1000" textColor="#000000" shadeColor="#FFFF00"><hh:fontRef hangul="0" latin="0"/><hh:supscript/><hh:strikeout shape="SOLID"/></hh:charPr>
            </hh:charProperties>
            <hh:paraProperties>
              <hh:paraPr id="0"><hh:align horizontal="JUSTIFY"/></hh:paraPr>
              <hh:paraPr id="1"><hh:align horizontal="CENTER"/></hh:paraPr>
              <hh:paraPr id="2"><hh:align horizontal="RIGHT"/>
                <hh:margin><hc:intent value="-1000" unit="HWPUNIT"/><hc:left value="10000" unit="HWPUNIT"/><hc:right value="2000" unit="HWPUNIT"/><hc:prev value="5000" unit="HWPUNIT"/><hc:next value="3000" unit="HWPUNIT"/></hh:margin>
                <hh:lineSpacing type="PERCENT" value="160" unit="HWPUNIT"/></hh:paraPr>
            </hh:paraProperties>
            </hh:refList></hh:head>
            """);
        Put(zip, "Contents/section0.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <hs:sec xmlns:hs="http://www.hancom.co.kr/hwpml/2011/section" xmlns:hp="http://www.hancom.co.kr/hwpml/2011/paragraph">
            <hp:p paraPrIDRef="1">
              <hp:run charPrIDRef="0"><hp:secPr><hp:pagePr landscape="WIDELY" width="84188" height="59528"><hp:margin left="8504" right="8504" top="5668" bottom="4252" header="4252" footer="4252" gutter="0"/></hp:pagePr></hp:secPr><hp:t>AAAA </hp:t></hp:run>
              <hp:run charPrIDRef="1"><hp:t>BBBB </hp:t></hp:run>
              <hp:run charPrIDRef="2"><hp:t>CCCC </hp:t></hp:run>
              <hp:run charPrIDRef="3"><hp:t>DDDD </hp:t></hp:run>
              <hp:run charPrIDRef="4"><hp:t>EEEE</hp:t></hp:run>
            </hp:p>
            <hp:p paraPrIDRef="2"><hp:run charPrIDRef="0"><hp:t>AB</hp:t></hp:run><hp:run charPrIDRef="2"><hp:t>CD</hp:t></hp:run></hp:p>
            <hp:p paraPrIDRef="0"><hp:run charPrIDRef="0"><hp:tbl rowCnt="1" colCnt="1">
              <hp:tr><hp:tc borderFillIDRef="1"><hp:subList vertAlign="CENTER"><hp:p paraPrIDRef="0"><hp:run charPrIDRef="0"><hp:t>Cell</hp:t></hp:run></hp:p></hp:subList>
                <hp:cellAddr colAddr="0" rowAddr="0"/><hp:cellSpan colSpan="1" rowSpan="1"/><hp:cellSz width="40000" height="2000"/></hp:tc></hp:tr>
            </hp:tbl></hp:run></hp:p>
            </hs:sec>
            """);
    }

    public const string HeaderLine = "머리말 문구", FooterLine = "꼬리말 문구";

    /// <summary>
    /// An HWP 5 file (1.2.0 tests): a header and a footer control, and a table of two cells. The first cell has its own padding
    /// and the border/fill 1 (left solid 0.5 mm red, right double 0.2 mm blue, top dashed 0.12 mm green, bottom none); the second
    /// has no padding of its own (the table's) and no border/fill.
    /// </summary>
    public static void MakeBorderedHwp(string path)
    {
        var header = new byte[256];
        Encoding.ASCII.GetBytes("HWP Document File").CopyTo(header, 0);
        BitConverter.GetBytes(0x05000300u).CopyTo(header, 32);

        var docInfo = new MemoryStream();
        var bf = new byte[48];
        bf[2] = 1; bf[3] = 8; bf[4] = 2; bf[5] = 0;                       // kinds: left, right, top, bottom
        bf[6] = 7; bf[7] = 3; bf[8] = 1; bf[9] = 0;                       // widths: 0.5, 0.2, 0.12, 0.1 mm
        BitConverter.GetBytes(0x000000FFu).CopyTo(bf, 10);                // left red (COLORREF 0x00BBGGRR)
        BitConverter.GetBytes(0x00FF0000u).CopyTo(bf, 14);                // right blue
        BitConverter.GetBytes(0x0000FF00u).CopyTo(bf, 18);                // top green
        Rec(docInfo, 0x14, 0, bf);

        var body = new MemoryStream();
        Rec(body, 0x42, 0, ParaHeader());
        var text = new List<byte>();
        foreach (var code in new ushort[] { 16, 16, 11 })
        {
            text.AddRange(U16(code));
            for (int i = 0; i < 6; i++) text.AddRange(U16(0));
            text.AddRange(U16(code));
        }
        text.AddRange(U16(13));
        Rec(body, 0x43, 1, text.ToArray());
        Rec(body, 0x47, 1, [.. CtrlId("head"), .. U32(0)]);
        Rec(body, 0x48, 2, new byte[8]);
        Paragraph(body, 2, HeaderLine + "\r");
        Rec(body, 0x47, 1, [.. CtrlId("foot"), .. U32(0)]);
        Rec(body, 0x48, 2, new byte[8]);
        Paragraph(body, 2, FooterLine + "\r");
        Rec(body, 0x47, 1, CtrlId("tbl "));
        Rec(body, 0x4D, 2, [.. U32(0), .. U16(1), .. U16(2), .. U16(0), .. U16(1000), .. U16(1000), .. U16(1000), .. U16(1000)]);
        for (int col = 0; col < 2; col++)
        {
            var d = new byte[34];
            BitConverter.GetBytes((short)1).CopyTo(d, 0);
            BitConverter.GetBytes((ushort)col).CopyTo(d, 8);
            BitConverter.GetBytes((ushort)1).CopyTo(d, 12);
            BitConverter.GetBytes((ushort)1).CopyTo(d, 14);
            BitConverter.GetBytes(20000u).CopyTo(d, 16);
            if (col == 0)
            {
                // padding left, right, top, bottom in HWPUNIT: 100, 120, 140, 160 twips; border/fill number 1.
                U16(500).CopyTo(d, 24); U16(600).CopyTo(d, 26); U16(700).CopyTo(d, 28); U16(800).CopyTo(d, 30);
                BitConverter.GetBytes((ushort)1).CopyTo(d, 32);
            }
            Rec(body, 0x48, 2, d);
            Paragraph(body, 2, (col == 0 ? "A" : "B") + "\r");
        }
        Cfb.Write(path,
        [
            ("FileHeader", header),
            ("DocInfo", docInfo.ToArray()),
            ("BodyText/Section0", body.ToArray()),
        ]);
    }

    /// <summary>The same document as <see cref="MakeBorderedHwp"/> in HWPX.</summary>
    public static void MakeBorderedHwpx(string path)
    {
        using var fs = new FileStream(path, FileMode.Create);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        Put(zip, "mimetype", "application/hwp+zip", CompressionLevel.NoCompression);
        Put(zip, "Contents/content.hpf", """
            <?xml version="1.0" encoding="UTF-8"?>
            <opf:package xmlns:opf="http://www.idpf.org/2007/opf/"><opf:manifest>
            <opf:item id="header" href="Contents/header.xml" media-type="application/xml"/>
            <opf:item id="section0" href="Contents/section0.xml" media-type="application/xml"/>
            </opf:manifest><opf:spine><opf:itemref idref="header" linear="yes"/><opf:itemref idref="section0" linear="yes"/></opf:spine></opf:package>
            """);
        Put(zip, "Contents/header.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <hh:head xmlns:hh="http://www.hancom.co.kr/hwpml/2011/head" xmlns:hc="http://www.hancom.co.kr/hwpml/2011/core"><hh:refList>
            <hh:borderFills><hh:borderFill id="1">
              <hh:leftBorder type="SOLID" width="0.5 mm" color="#FF0000"/><hh:rightBorder type="DOUBLE_SLIM" width="0.2 mm" color="#0000FF"/>
              <hh:topBorder type="DASH" width="0.12 mm" color="#00FF00"/><hh:bottomBorder type="NONE" width="0.1 mm" color="#000000"/>
            </hh:borderFill></hh:borderFills>
            </hh:refList></hh:head>
            """);
        Put(zip, "Contents/section0.xml", $$"""
            <?xml version="1.0" encoding="UTF-8"?>
            <hs:sec xmlns:hs="http://www.hancom.co.kr/hwpml/2011/section" xmlns:hp="http://www.hancom.co.kr/hwpml/2011/paragraph">
            <hp:p><hp:run>
              <hp:ctrl><hp:header applyPageType="BOTH"><hp:subList><hp:p><hp:run><hp:t>{{HeaderLine}}</hp:t></hp:run></hp:p></hp:subList></hp:header></hp:ctrl>
              <hp:ctrl><hp:footer applyPageType="BOTH"><hp:subList><hp:p><hp:run><hp:t>{{FooterLine}}</hp:t></hp:run></hp:p></hp:subList></hp:footer></hp:ctrl>
              <hp:tbl rowCnt="1" colCnt="2"><hp:inMargin left="1000" right="1000" top="1000" bottom="1000"/>
                <hp:tr>
                  <hp:tc borderFillIDRef="1"><hp:subList><hp:p><hp:run><hp:t>A</hp:t></hp:run></hp:p></hp:subList>
                    <hp:cellAddr colAddr="0" rowAddr="0"/><hp:cellSpan colSpan="1" rowSpan="1"/><hp:cellSz width="20000" height="2000"/>
                    <hp:cellMargin left="500" right="600" top="700" bottom="800"/></hp:tc>
                  <hp:tc borderFillIDRef="9"><hp:subList><hp:p><hp:run><hp:t>B</hp:t></hp:run></hp:p></hp:subList>
                    <hp:cellAddr colAddr="1" rowAddr="0"/><hp:cellSpan colSpan="1" rowSpan="1"/><hp:cellSz width="20000" height="2000"/></hp:tc>
                </hp:tr>
              </hp:tbl>
            </hp:run></hp:p>
            </hs:sec>
            """);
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
