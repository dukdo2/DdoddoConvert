using System.IO.Compression;
using System.Xml.Linq;
using DdoddoConvert.Core.Engines.Hangul;
using Xunit;

namespace DdoddoConvert.Tests;

/// <summary>HWP and HWPX documents with formatting keep it in the DOCX: word/document.xml is parsed and checked.</summary>
public class HangulFormatTests : IDisposable
{
    static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    readonly string dir = Path.Combine(Path.GetTempPath(), "DdoddoFmt-" + Guid.NewGuid().ToString("N"));

    public HangulFormatTests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    XDocument ToDocx(string ext)
    {
        var src = Path.Combine(dir, "styled." + ext);
        if (ext == "hwp") HangulSamples.MakeStyledHwp(src); else HangulSamples.MakeStyledHwpx(src);
        var doc = ext == "hwp" ? HwpReader.Read(src) : HwpxReader.Read(src);
        var docx = Path.Combine(dir, "out-" + ext + ".docx");
        doc.SaveDocx(docx);
        using var zip = ZipFile.OpenRead(docx);
        using var s = zip.GetEntry("word/document.xml")!.Open();
        return XDocument.Load(s);   // throws when the XML is not well formed
    }

    static XElement Run(XDocument d, string text) =>
        d.Descendants(W + "r").First(r => string.Concat(r.Elements(W + "t").Select(t => t.Value)) == text);

    static XElement? Rpr(XElement run, string name) => run.Element(W + "rPr")?.Element(W + name);
    static string? Val(XElement? e, string attr = "val") => (string?)e?.Attribute(W + attr);

    static XElement ParaOf(XDocument d, string firstRunText) => Run(d, firstRunText).Parent!;

    [Theory]
    [InlineData("hwp")]
    [InlineData("hwpx")]
    public void Character_formatting_is_kept_per_run(string ext)
    {
        var d = ToDocx(ext);
        var plain = Run(d, "AAAA ");
        Assert.Null(Rpr(plain, "b"));
        Assert.Null(Rpr(plain, "i"));
        Assert.Equal("Arial", Val(Rpr(plain, "rFonts"), "ascii"));
        Assert.Equal("Batang", Val(Rpr(plain, "rFonts"), "eastAsia"));

        Assert.NotNull(Rpr(Run(d, "BBBB "), "b"));

        var styled = Run(d, "CCCC ");
        Assert.NotNull(Rpr(styled, "i"));
        Assert.Equal("single", Val(Rpr(styled, "u")));
        Assert.Equal("FF0000", Val(Rpr(styled, "color")));

        var big = Run(d, "DDDD ");
        Assert.Equal("40", Val(Rpr(big, "sz")));
        Assert.Equal("40", Val(Rpr(big, "szCs")));
        Assert.Equal("Gungsuh", Val(Rpr(big, "rFonts"), "eastAsia"));

        var shaded = Run(d, "EEEE");
        Assert.Equal("FFFF00", Val(Rpr(shaded, "shd"), "fill"));
        Assert.Equal("superscript", Val(Rpr(shaded, "vertAlign")));
        if (ext == "hwpx") Assert.NotNull(Rpr(shaded, "strike"));
    }

    [Fact]
    public void Hwp_run_split_counts_inline_control_units()
    {
        // "AB", a tab that takes 8 code units, then "CD" in the italic shape starting at unit 10.
        var d = ToDocx("hwp");
        Assert.Null(Rpr(Run(d, "AB"), "i"));
        Assert.NotNull(Rpr(Run(d, "CD"), "i"));
        Assert.Contains(d.Descendants(W + "tab"), _ => true);
    }

    [Fact]
    public void Hwpx_runs_split_by_character_shape()
    {
        var d = ToDocx("hwpx");
        Assert.Null(Rpr(Run(d, "AB"), "i"));
        Assert.NotNull(Rpr(Run(d, "CD"), "i"));
    }

    [Theory]
    [InlineData("hwp")]
    [InlineData("hwpx")]
    public void Paragraph_formatting_is_kept(string ext)
    {
        var d = ToDocx(ext);
        Assert.Equal("center", Val(ParaOf(d, "AAAA ").Element(W + "pPr")?.Element(W + "jc")));

        var ppr = ParaOf(d, "AB").Element(W + "pPr")!;
        Assert.Equal("right", Val(ppr.Element(W + "jc")));
        var ind = ppr.Element(W + "ind")!;
        Assert.Equal("2000", Val(ind, "left"));
        Assert.Equal("400", Val(ind, "right"));
        Assert.Equal("200", Val(ind, "hanging"));
        var spacing = ppr.Element(W + "spacing")!;
        Assert.Equal("1000", Val(spacing, "before"));
        Assert.Equal("600", Val(spacing, "after"));
        Assert.Equal("384", Val(spacing, "line"));   // 160 %
        Assert.Equal("auto", Val(spacing, "lineRule"));
    }

    [Theory]
    [InlineData("hwp")]
    [InlineData("hwpx")]
    public void Cell_shading_vertical_alignment_and_page_are_kept(string ext)
    {
        var d = ToDocx(ext);
        var tcPr = d.Descendants(W + "tc").First().Element(W + "tcPr")!;
        Assert.Equal("00FF00", Val(tcPr.Element(W + "shd"), "fill"));
        Assert.Equal("center", Val(tcPr.Element(W + "vAlign")));

        var sect = d.Descendants(W + "sectPr").Last();
        var pg = sect.Element(W + "pgSz")!;
        Assert.Equal("landscape", Val(pg, "orient"));
        Assert.True(int.Parse(Val(pg, "w")!) > int.Parse(Val(pg, "h")!));
        Assert.Equal("1700", Val(sect.Element(W + "pgMar"), "left"));
    }

    [Fact]
    public void Short_or_odd_style_records_do_not_fail()
    {
        var fonts = new HangulStyleMapper.FontTable();
        Assert.Equal(CharStyle.Default, HangulStyleMapper.ReadCharShape([1, 2, 3], fonts));
        Assert.NotNull(HangulStyleMapper.ReadCharShape(new byte[44], fonts));
        Assert.Equal(ParaStyle.Default, HangulStyleMapper.ReadParaShape([1]));
        Assert.NotNull(HangulStyleMapper.ReadParaShape(new byte[10]));
        Assert.Equal("", HangulStyleMapper.ReadBorderFillColor([1, 2]));
        Assert.Null(HangulStyleMapper.ReadPageDef([1, 2, 3]));
    }
}
