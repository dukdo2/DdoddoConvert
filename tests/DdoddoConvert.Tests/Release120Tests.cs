using System.IO.Compression;
using System.Xml.Linq;
using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;
using DdoddoConvert.Core.Engines.Hangul;
using ImageMagick;
using ImageMagick.Drawing;
using Xunit;

namespace DdoddoConvert.Tests;

/// <summary>1.2.0: the dark theme setting, borders / padding / header and footer from HWP and HWPX, background removal.</summary>
public class Release120Tests : IDisposable
{
    static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    readonly string dir = Path.Combine(Path.GetTempPath(), "Ddoddo120-" + Guid.NewGuid().ToString("N"));

    public Release120Tests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    // ---------- theme setting ----------

    [Fact]
    public void Theme_defaults_to_system_and_survives_a_save_and_load()
    {
        Assert.Equal("system", new AppSettings().ThemeMode);
        var file = Path.Combine(dir, "settings.json");
        new AppSettings { ThemeMode = ThemeModes.Dark, RemoveBackground = true }.Save(file);
        var back = AppSettings.Load(file);
        Assert.Equal("dark", back.ThemeMode);
        Assert.True(back.RemoveBackground);
        Assert.True(back.ToImageOptions().RemoveBackground);

        new AppSettings { ThemeMode = ThemeModes.Light }.Save(file);
        Assert.Equal("light", AppSettings.Load(file).ThemeMode);
    }

    [Fact]
    public void An_old_settings_file_without_a_theme_follows_windows()
    {
        var file = Path.Combine(dir, "old.json");
        File.WriteAllText(file, """{ "ImageQuality": "normal", "StripMetadata": true }""");
        var s = AppSettings.Load(file);
        Assert.Equal("system", s.ThemeMode);
        Assert.False(s.RemoveBackground);
        Assert.Equal("normal", s.ImageQuality);
    }

    [Theory]
    [InlineData("dark", false, true)]
    [InlineData("light", true, false)]
    [InlineData("system", true, true)]
    [InlineData("system", false, false)]
    [InlineData("nonsense", true, true)]
    [InlineData(null, false, false)]
    public void Dark_is_chosen_by_the_setting_or_by_windows(string? mode, bool windowsIsDark, bool expected) =>
        Assert.Equal(expected, ThemeModes.IsDark(mode, () => windowsIsDark));

    [Fact]
    public void Windows_is_only_asked_when_following_it()
    {
        bool asked = false;
        ThemeModes.IsDark("dark", () => asked = true);
        ThemeModes.IsDark("light", () => asked = true);
        Assert.False(asked);
        ThemeModes.IsDark("system", () => asked = true);
        Assert.True(asked);
    }

    [Theory]
    [InlineData("DARK", "dark")]
    [InlineData(" Light ", "light")]
    [InlineData("", "system")]
    [InlineData("auto", "system")]
    public void Theme_names_are_cleaned_up(string given, string expected) => Assert.Equal(expected, ThemeModes.Normalize(given));

    // ---------- HWP / HWPX: borders, padding, header and footer in the DOCX ----------

    (XDocument Doc, ZipArchive Zip) ToDocx(string ext)
    {
        var src = Path.Combine(dir, "bordered." + ext);
        if (ext == "hwp") HangulSamples.MakeBorderedHwp(src); else HangulSamples.MakeBorderedHwpx(src);
        var doc = ext == "hwp" ? HwpReader.Read(src) : HwpxReader.Read(src);
        var docx = Path.Combine(dir, "out-" + ext + ".docx");
        doc.SaveDocx(docx);
        var zip = ZipFile.OpenRead(docx);
        return (Load(zip, "word/document.xml"), zip);
    }

    static XDocument Load(ZipArchive zip, string name)
    {
        using var s = (zip.GetEntry(name) ?? throw new Xunit.Sdk.XunitException("missing " + name)).Open();
        return XDocument.Load(s);   // throws when the XML is not well formed
    }

    static string? A(XElement? e, string attr) => (string?)e?.Attribute(W + attr);

    [Theory]
    [InlineData("hwp")]
    [InlineData("hwpx")]
    public void Cell_borders_keep_kind_width_and_colour(string ext)
    {
        var (d, zip) = ToDocx(ext);
        using (zip)
        {
            var cells = d.Descendants(W + "tc").ToList();
            Assert.Equal(2, cells.Count);
            var b = cells[0].Element(W + "tcPr")!.Element(W + "tcBorders")!;
            // left: solid 0.5 mm red = 11 eighths of a point
            Assert.Equal("single", A(b.Element(W + "left"), "val"));
            Assert.Equal("FF0000", A(b.Element(W + "left"), "color"));
            Assert.InRange(int.Parse(A(b.Element(W + "left"), "sz")!), 10, 12);
            // right: double blue
            Assert.Equal("double", A(b.Element(W + "right"), "val"));
            Assert.Equal("0000FF", A(b.Element(W + "right"), "color"));
            // top: dashed green, thin
            Assert.Equal("dashed", A(b.Element(W + "top"), "val"));
            Assert.Equal("00FF00", A(b.Element(W + "top"), "color"));
            Assert.InRange(int.Parse(A(b.Element(W + "top"), "sz")!), 2, 4);
            // bottom: none
            Assert.Equal("nil", A(b.Element(W + "bottom"), "val"));
            // tcPr children come in the order the schema asks for
            var names = cells[0].Element(W + "tcPr")!.Elements().Select(e => e.Name.LocalName).ToList();
            Assert.True(names.IndexOf("tcW") < names.IndexOf("tcBorders") && names.IndexOf("tcBorders") < names.IndexOf("tcMar"), string.Join(",", names));
            // the cell without a border/fill keeps the table's grid lines
            Assert.Null(cells[1].Element(W + "tcPr")!.Element(W + "tcBorders"));
        }
    }

    [Theory]
    [InlineData("hwp")]
    [InlineData("hwpx")]
    public void Cell_padding_comes_from_the_cell_or_else_the_table(string ext)
    {
        var (d, zip) = ToDocx(ext);
        using (zip)
        {
            var cells = d.Descendants(W + "tc").ToList();
            var own = cells[0].Element(W + "tcPr")!.Element(W + "tcMar")!;
            Assert.Equal("140", A(own.Element(W + "top"), "w"));      // 700 HWPUNIT
            Assert.Equal("100", A(own.Element(W + "left"), "w"));     // 500
            Assert.Equal("160", A(own.Element(W + "bottom"), "w"));   // 800
            Assert.Equal("120", A(own.Element(W + "right"), "w"));    // 600
            var table = cells[1].Element(W + "tcPr")!.Element(W + "tcMar")!;
            foreach (var side in new[] { "top", "left", "bottom", "right" })
                Assert.Equal("200", A(table.Element(W + side), "w"));   // 1000 HWPUNIT
        }
    }

    [Theory]
    [InlineData("hwp")]
    [InlineData("hwpx")]
    public void Header_and_footer_are_written_as_parts_and_referenced(string ext)
    {
        var (d, zip) = ToDocx(ext);
        using (zip)
        {
            var header = Load(zip, "word/header1.xml");
            var footer = Load(zip, "word/footer1.xml");
            Assert.Equal(W + "hdr", header.Root!.Name);
            Assert.Equal(W + "ftr", footer.Root!.Name);
            Assert.Contains(HangulSamples.HeaderLine, header.Root.Value);
            Assert.Contains(HangulSamples.FooterLine, footer.Root.Value);
            // the header and footer text does not also sit in the body
            Assert.DoesNotContain(HangulSamples.HeaderLine, d.Root!.Value);

            var types = Load(zip, "[Content_Types].xml").ToString();
            Assert.Contains("/word/header1.xml", types);
            Assert.Contains("wordprocessingml.header+xml", types);
            Assert.Contains("/word/footer1.xml", types);
            Assert.Contains("wordprocessingml.footer+xml", types);

            var rels = Load(zip, "word/_rels/document.xml.rels").Root!.Elements().ToList();
            var sect = d.Descendants(W + "sectPr").Last();
            var hRef = sect.Element(W + "headerReference")!;
            var fRef = sect.Element(W + "footerReference")!;
            Assert.Same(hRef, sect.Elements().First());   // references come first
            var hRel = rels.Single(r => (string?)r.Attribute("Id") == (string?)hRef.Attribute(R + "id"));
            var fRel = rels.Single(r => (string?)r.Attribute("Id") == (string?)fRef.Attribute(R + "id"));
            Assert.Equal("header1.xml", (string?)hRel.Attribute("Target"));
            Assert.EndsWith("/header", (string?)hRel.Attribute("Type"));
            Assert.Equal("footer1.xml", (string?)fRel.Attribute("Target"));
            Assert.EndsWith("/footer", (string?)fRel.Attribute("Type"));
        }
    }

    [Theory]
    [InlineData("hwp")]
    [InlineData("hwpx")]
    public void The_reader_fills_the_document_model(string ext)
    {
        var src = Path.Combine(dir, "m." + ext);
        if (ext == "hwp") HangulSamples.MakeBorderedHwp(src); else HangulSamples.MakeBorderedHwpx(src);
        var doc = ext == "hwp" ? HwpReader.Read(src) : HwpxReader.Read(src);
        Assert.Equal(HangulSamples.HeaderLine, doc.HeaderText);
        Assert.Equal(HangulSamples.FooterLine, doc.FooterText);
        var cell = doc.Blocks.OfType<Table>().Single().Cells.OrderBy(c => c.Col).First();
        Assert.NotNull(cell.Borders);
        Assert.Equal(new CellPadding(100, 120, 140, 160), cell.Padding);
    }

    [Fact]
    public void A_document_without_header_or_footer_writes_none()
    {
        var src = Path.Combine(dir, "plain.hwp");
        HangulSamples.MakeStyledHwp(src);
        var doc = HwpReader.Read(src);
        var docx = Path.Combine(dir, "plain.docx");
        doc.SaveDocx(docx);
        using var zip = ZipFile.OpenRead(docx);
        Assert.Null(zip.GetEntry("word/header1.xml"));
        Assert.Null(zip.GetEntry("word/footer1.xml"));
        Assert.DoesNotContain("headerReference", Load(zip, "word/document.xml").ToString());
    }

    [Theory]
    [InlineData("SOLID", "0.5 mm", "single", 11)]
    [InlineData("DOUBLE_SLIM", "0.2 mm", "double", 5)]
    [InlineData("DASH", "0.12 mm", "dashed", 3)]
    [InlineData("DOT", "0.12 mm", "dotted", 3)]
    [InlineData("DASH_DOT", "0.12 mm", "dotDash", 3)]
    [InlineData("LONG_DASH", "0.12 mm", "dashed", 3)]
    public void Hwpx_border_kinds_map_to_docx_lines(string type, string width, string style, int size)
    {
        var b = HangulStyleMapper.HwpxBorder(type, width, "#123456");
        Assert.Equal(style, b.Style);
        Assert.Equal("123456", b.ColorHex);
        Assert.InRange(b.Size, size - 1, size + 1);
    }

    [Fact]
    public void Hwpx_border_without_a_line_is_none_and_odd_values_do_not_throw()
    {
        Assert.Equal("nil", HangulStyleMapper.HwpxBorder("NONE", "0.1 mm", "#000000").Style);
        var odd = HangulStyleMapper.HwpxBorder("SOLID", "wide", "red");
        Assert.Equal("single", odd.Style);
        Assert.Equal("000000", odd.ColorHex);   // an unreadable colour is drawn black
        Assert.True(odd.Size >= 2);
        Assert.Null(HangulStyleMapper.ReadBorders([1, 2, 3]));   // a short record
    }

    [Fact]
    public void Text_inside_a_header_table_becomes_one_line_per_row()
    {
        var table = new Table([new Cell(0, 0, 1, 1, 100, [new Para("왼쪽")]), new Cell(0, 1, 1, 1, 100, [new Para("오른쪽")])]);
        var paras = HangulDoc.FlattenToParas([new Para("첫 줄"), table, new Para("   ")]);
        Assert.Equal(["첫 줄", "왼쪽\t오른쪽"], paras.Select(p => p.Text));
    }

    // ---------- background removal ----------

    /// <summary>Left half of the mask is background (0), right half is kept (255).</summary>
    sealed class HalfMask : IBackgroundMaskProvider
    {
        public int Calls;
        public BackgroundMask CreateMask(IMagickImage<byte> image, CancellationToken ct)
        {
            Calls++;
            var a = new byte[8];
            for (int y = 0; y < 2; y++) for (int x = 2; x < 4; x++) a[y * 4 + x] = 255;
            return new BackgroundMask(4, 2, a);
        }
    }

    static (byte R, byte G, byte B, byte A) Pixel(IMagickImage<byte> img, int x, int y)
    {
        using var px = img.GetPixels();
        var c = px.GetPixel(x, y).ToColor()!;
        return (c.R, c.G, c.B, c.A);
    }

    [Fact]
    public void The_mask_becomes_the_transparency_and_the_colours_stay()
    {
        using var img = new MagickImage(new MagickColor("#FF0000"), 40, 20);
        Assert.False(img.HasAlpha);
        var provider = new HalfMask();
        BackgroundRemover.Apply(img, provider.CreateMask(img, default));
        Assert.True(img.HasAlpha);
        var left = Pixel(img, 3, 10);
        var right = Pixel(img, 36, 10);
        Assert.Equal(0, left.A);
        Assert.Equal(255, right.A);
        Assert.Equal(255, right.R);
        Assert.Equal(0, right.G);
        Assert.Equal(0, right.B);
        Assert.Equal(40u, img.Width);
        Assert.Equal(20u, img.Height);
    }

    [Fact]
    public void A_soft_edge_in_the_mask_gives_partial_transparency()
    {
        using var img = new MagickImage(MagickColors.Blue, 40, 20);
        var mask = new BackgroundMask(2, 1, [0, 255]);
        BackgroundRemover.Apply(img, mask);
        Assert.Equal(0, Pixel(img, 0, 5).A);
        Assert.Equal(255, Pixel(img, 39, 5).A);
        var middle = Pixel(img, 20, 5).A;
        Assert.InRange((int)middle, 40, 215);
    }

    [Fact]
    public void A_picture_that_was_already_see_through_stays_so()
    {
        using var img = new MagickImage(new MagickColor("#0000FF80"), 40, 20);
        Assert.True(img.HasAlpha);
        BackgroundRemover.Apply(img, new BackgroundMask(1, 1, [255]));
        Assert.InRange((int)Pixel(img, 20, 10).A, 120, 136);   // about half, from the picture itself
    }

    [Fact]
    public void A_mask_of_the_wrong_size_is_refused()
    {
        using var img = new MagickImage(MagickColors.Red, 8, 8);
        Assert.Throws<ConversionException>(() => BackgroundRemover.Apply(img, new BackgroundMask(4, 4, new byte[5])));
    }

    [Fact]
    public void Model_output_is_stretched_to_the_whole_grey_range()
    {
        var output = new float[320 * 320];
        for (int i = 0; i < output.Length; i++) output[i] = -2f + 4f * (i % 2);   // -2 and +2
        var mask = OnnxMaskProvider.ToMask(output);
        Assert.Equal(0, mask[0]);
        Assert.Equal(255, mask[1]);
        Assert.All(OnnxMaskProvider.ToMask(new float[320 * 320]), v => Assert.Equal(0, v));   // flat output: nothing kept
        Assert.Throws<ConversionException>(() => OnnxMaskProvider.ToMask(new float[10]));
    }

    [Fact]
    public void Model_input_is_planar_rgb_scaled_and_normalised()
    {
        int n = 320 * 320;
        var rgb = new byte[n * 3];
        for (int i = 0; i < n; i++) { rgb[i * 3] = 255; rgb[i * 3 + 1] = 0; rgb[i * 3 + 2] = 0; }   // pure red
        var data = OnnxMaskProvider.Normalize(rgb);
        Assert.Equal(3 * n, data.Length);
        Assert.Equal((1f - 0.485f) / 0.229f, data[0], 3);          // red plane first
        Assert.Equal((0f - 0.456f) / 0.224f, data[n], 3);          // then green
        Assert.Equal((0f - 0.406f) / 0.225f, data[2 * n], 3);      // then blue
    }

    // Tests that replace the shared mask provider run one after another.
    [Collection("MaskProvider")]
    public class EngineTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "Ddoddo120e-" + Guid.NewGuid().ToString("N"));
        readonly IBackgroundMaskProvider original = BackgroundRemover.Provider;

        public EngineTests() => Directory.CreateDirectory(dir);
        public void Dispose()
        {
            BackgroundRemover.Provider = original;
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        string Source()
        {
            var path = Path.Combine(dir, "photo.png");
            using var img = new MagickImage(new MagickColor("#336699"), 40, 20);
            img.Write(path, MagickFormat.Png);
            return path;
        }

        [Fact]
        public async Task Png_to_png_with_the_background_removed_is_transparent_where_the_mask_says()
        {
            var fake = new HalfMask();
            BackgroundRemover.Provider = fake;
            var png = FormatCatalog.Get("png");
            var engine = new ImageEngine { Options = new ImageOptions(RemoveBackground: true) };
            Assert.True(engine.CanConvert(png, png));   // the same format is worth writing: the background goes
            Assert.False(new ImageEngine().CanConvert(png, png));

            var output = Path.Combine(dir, "cut.png");
            await engine.ConvertAsync(Source(), png, output, png, null, CancellationToken.None);

            Assert.Equal(1, fake.Calls);
            using var result = new MagickImage(output);
            Assert.True(result.HasAlpha);
            Assert.Equal(0, Pixel(result, 3, 10).A);
            var kept = Pixel(result, 36, 10);
            Assert.Equal(255, kept.A);
            Assert.Equal((byte)0x33, kept.R);
            Assert.Equal((byte)0x66, kept.G);
            Assert.Equal((byte)0x99, kept.B);
        }

        [Fact]
        public async Task A_format_that_cannot_hold_transparency_is_refused_before_any_work()
        {
            var fake = new HalfMask();
            BackgroundRemover.Provider = fake;
            var engine = new ImageEngine { Options = new ImageOptions(RemoveBackground: true) };
            var ex = await Assert.ThrowsAsync<ConversionException>(() =>
                engine.ConvertAsync(Source(), FormatCatalog.Get("png"), Path.Combine(dir, "x.jpg"), FormatCatalog.Get("jpg"), null, CancellationToken.None));
            Assert.Contains("투명", ex.Message);
            Assert.Equal(0, fake.Calls);
        }

        [Fact]
        public async Task Webp_keeps_the_transparency_too()
        {
            BackgroundRemover.Provider = new HalfMask();
            var engine = new ImageEngine { Options = new ImageOptions(RemoveBackground: true) };
            var output = Path.Combine(dir, "cut.webp");
            await engine.ConvertAsync(Source(), FormatCatalog.Get("png"), output, FormatCatalog.Get("webp"), null, CancellationToken.None);
            using var result = new MagickImage(output);
            Assert.True(result.HasAlpha);
            Assert.Equal(0, Pixel(result, 3, 10).A);
            Assert.Equal(255, Pixel(result, 36, 10).A);
        }

        [Fact]
        public async Task Cancelling_stops_before_the_model_is_asked()
        {
            var fake = new HalfMask();
            BackgroundRemover.Provider = fake;
            var engine = new ImageEngine { Options = new ImageOptions(RemoveBackground: true) };
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                engine.ConvertAsync(Source(), FormatCatalog.Get("png"), Path.Combine(dir, "c.png"), FormatCatalog.Get("png"), null, cts.Token));
            Assert.Equal(0, fake.Calls);
        }

        /// <summary>Only with DDODDO_ONLINE_TESTS=1: downloads the model into a temporary folder and runs it, like the first use does.</summary>
        [Fact]
        public async Task The_model_is_downloaded_on_first_use_and_cut_works()
        {
            if (Environment.GetEnvironmentVariable("DDODDO_ONLINE_TESTS") != "1") return;
            var oldFolder = OnnxMaskProvider.ModelFolder;
            OnnxMaskProvider.ModelFolder = Path.Combine(dir, "models");
            try
            {
                Assert.False(OnnxMaskProvider.IsModelReady);
                var said = new List<string>();
                BackgroundRemover.Notice += said.Add;
                BackgroundRemover.Provider = new OnnxMaskProvider();
                var src = Path.Combine(dir, "subject.png");
                using (var img = new MagickImage(MagickColors.White, 200, 200))
                {
                    new Drawables().FillColor(MagickColors.Red).Circle(100, 100, 100, 40).Draw(img);
                    img.Write(src, MagickFormat.Png);
                }
                var png = FormatCatalog.Get("png");
                var output = Path.Combine(dir, "subject-cut.png");
                await new ImageEngine { Options = new ImageOptions(RemoveBackground: true) }
                    .ConvertAsync(src, png, output, png, null, CancellationToken.None);
                BackgroundRemover.Notice -= said.Add;
                Assert.True(OnnxMaskProvider.IsModelReady);
                Assert.Contains(said, s => s.Contains("내려받는"));
                using var result = new MagickImage(output);
                Assert.True(result.HasAlpha);
                Assert.True(Pixel(result, 100, 100).A > 200, "the subject is kept");
                Assert.True(Pixel(result, 3, 3).A < 80, "the corner (background) goes");
                result.Write(Path.Combine(Path.GetTempPath(), "ddoddo-bg-check.png"));   // to look at
            }
            finally { OnnxMaskProvider.ModelFolder = oldFolder; }
        }

        /// <summary>With the real model on this PC (it is downloaded the first time the option is used), a picture with a flat background gets one.</summary>
        [Fact]
        public async Task The_real_model_keeps_the_subject_when_it_is_present()
        {
            if (!OnnxMaskProvider.IsModelReady) return;   // not downloaded here: nothing to run
            BackgroundRemover.Provider = new OnnxMaskProvider();
            var src = Path.Combine(dir, "subject.png");
            using (var img = new MagickImage(MagickColors.White, 200, 200))
            {
                new Drawables().FillColor(MagickColors.Red).Circle(100, 100, 100, 40).Draw(img);
                img.Write(src, MagickFormat.Png);
            }
            var png = FormatCatalog.Get("png");
            var output = Path.Combine(dir, "subject-cut.png");
            await new ImageEngine { Options = new ImageOptions(RemoveBackground: true) }
                .ConvertAsync(src, png, output, png, null, CancellationToken.None);
            using var result = new MagickImage(output);
            Assert.True(result.HasAlpha);
            Assert.True(Pixel(result, 100, 100).A > 200, "the subject is kept");
            Assert.True(Pixel(result, 3, 3).A < 80, "the corner (background) goes");
        }
    }
}
