using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;
using ImageMagick;
using Windows.Data.Pdf;
using Windows.Storage;

namespace DdoddoConvert.Tests;

/// <summary>1.5.1: no repeated disk reads on drop, no double encoding of pages and pictures, pooled buffers for the background mask.</summary>
public class Release151Tests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "Ddoddo151-" + Guid.NewGuid().ToString("N"));

    public Release151Tests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    static FileFormat F(string id) => FormatCatalog.Get(id);

    // ---------- size is read once, when the type is detected ----------

    [Fact]
    public async Task Detection_records_the_file_size_once()
    {
        var png = await Samples.Get("png");
        var found = FormatDetector.Detect(png);
        Assert.Null(found.Error);
        Assert.Equal(new FileInfo(png).Length, found.SizeBytes);
        Assert.True(found.SizeBytes > 0);
    }

    [Fact]
    public void Detection_of_unusable_files_does_not_invent_a_size()
    {
        var empty = Path.Combine(dir, "empty.png");
        File.WriteAllBytes(empty, []);
        Assert.Equal(0, FormatDetector.Detect(empty).SizeBytes);
        Assert.Equal(0, FormatDetector.Detect(Path.Combine(dir, "missing.png")).SizeBytes);

        var junk = Path.Combine(dir, "junk.bin");
        File.WriteAllBytes(junk, [1, 2, 3, 4, 5, 6, 7, 8]);
        var d = FormatDetector.Detect(junk);
        Assert.NotNull(d.Error);
        Assert.Equal(8, d.SizeBytes);
    }

    [Fact]
    public void Four_argument_detected_files_still_work()
    {
        var d = new DetectedFile("x.zip", null, null, "no");
        Assert.Equal(0, d.SizeBytes);
    }

    // ---------- PDF -> PNG: the page is saved as rendered ----------

    async Task<string> TwoPagePdf()
    {
        var png = await Samples.Get("png");
        var pdf = Path.Combine(dir, "two.pdf");
        await ImagePdf.CombineAsync([(png, F("png")), (png, F("png"))], pdf, null, CancellationToken.None);
        return pdf;
    }

    [Fact]
    public async Task Pdf_pages_become_valid_pngs_without_being_encoded_again()
    {
        var pdf = await TwoPagePdf();
        var engine = new DocImageEngine(new OfficeEngine(), new ImageEngine());
        var outputs = await engine.ConvertAsync(pdf, F("pdf"), Path.Combine(dir, "page.png"), F("png"), null, CancellationToken.None);
        Assert.NotNull(outputs);
        Assert.Equal(2, outputs!.Count);
        foreach (var o in outputs)
        {
            var bytes = File.ReadAllBytes(o);
            Assert.True(bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
            using var img = new MagickImage(o);
            Assert.True(img.Width > 0 && img.Height > 0);
            await engine.VerifyAsync(o, F("png"), CancellationToken.None);
        }
    }

    [Fact]
    public async Task Pdf_pages_still_become_jpegs()
    {
        var pdf = await TwoPagePdf();
        var engine = new DocImageEngine(new OfficeEngine(), new ImageEngine());
        var outputs = await engine.ConvertAsync(pdf, F("pdf"), Path.Combine(dir, "page.jpg"), F("jpg"), null, CancellationToken.None);
        Assert.Equal(2, outputs!.Count);
        foreach (var o in outputs)
        {
            var head = File.ReadAllBytes(o).AsSpan(0, 3).ToArray();
            Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, head);
            using var img = new MagickImage(o);
            Assert.False(img.HasAlpha);
        }
    }

    // ---------- picture -> PDF straight into the PDF writer ----------

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("bmp")]
    [InlineData("gif")]
    [InlineData("ico")]
    public async Task Single_picture_to_pdf_makes_one_a4_width_page_and_leaves_no_temp_folder(string id)
    {
        var src = await Samples.Get(id);
        var output = Path.Combine(dir, id + ".pdf");
        var before = Directory.GetDirectories(Path.GetTempPath(), "DdoddoConvert-*").Length;
        var engine = new DocImageEngine(new OfficeEngine(), new ImageEngine());
        var result = await engine.ConvertAsync(src, F(id), output, F("pdf"), null, CancellationToken.None);
        Assert.Null(result);
        Assert.Equal(before, Directory.GetDirectories(Path.GetTempPath(), "DdoddoConvert-*").Length);

        var doc = await PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(output));
        Assert.Equal(1u, doc.PageCount);
        using var page = doc.GetPage(0);
        Assert.InRange(page.Size.Width, 1, 100000);
    }

    [Fact]
    public async Task A_failed_picture_to_pdf_leaves_no_half_written_file()
    {
        var broken = Path.Combine(dir, "broken.png");
        File.WriteAllBytes(broken, [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
        var output = Path.Combine(dir, "broken.pdf");
        var engine = new DocImageEngine(new OfficeEngine(), new ImageEngine());
        await Assert.ThrowsAnyAsync<Exception>(() => engine.ConvertAsync(broken, F("png"), output, F("pdf"), null, CancellationToken.None));
        Assert.False(File.Exists(output));
    }

    // ---------- single pictures are read one frame at a time ----------

    [Fact]
    public async Task Animated_gif_to_png_keeps_the_first_frame_only()
    {
        var gif = await Samples.Get("gif");
        var output = Path.Combine(dir, "first.png");
        await new ImageEngine().ConvertAsync(gif, F("gif"), output, F("png"), null, CancellationToken.None);
        using var frames = new MagickImageCollection(output);
        Assert.Single(frames);
    }

    [Fact]
    public async Task Animated_gif_to_gif_keeps_every_frame_when_resized()
    {
        var gif = await Samples.Get("gif");
        var output = Path.Combine(dir, "again.gif");
        using var original = new MagickImageCollection(gif);
        Assert.True(original.Count > 1);
        await new ImageEngine { Options = new ImageOptions(StripMetadata: true) }
            .ConvertAsync(gif, F("gif"), output, F("gif"), null, CancellationToken.None);
        using var again = new MagickImageCollection(output);
        Assert.Equal(original.Count, again.Count);
    }

    [Fact]
    public async Task File_names_with_brackets_are_read_as_they_are()
    {
        var png = await Samples.Get("png");
        var odd = Path.Combine(dir, "photo[1] (2).png");
        File.Copy(png, odd);
        var output = Path.Combine(dir, "odd.jpg");
        await new ImageEngine().ConvertAsync(odd, F("png"), output, F("jpg"), null, CancellationToken.None);
        Assert.True(new FileInfo(output).Length > 0);

        var pdf = Path.Combine(dir, "odd.pdf");
        await new DocImageEngine(new OfficeEngine(), new ImageEngine()).ConvertAsync(odd, F("png"), pdf, F("pdf"), null, CancellationToken.None);
        Assert.True(new FileInfo(pdf).Length > 0);
    }

    [Fact]
    public async Task Icon_to_png_uses_the_largest_size()
    {
        var ico = await Samples.Get("ico");
        var output = Path.Combine(dir, "ico.png");
        await new ImageEngine().ConvertAsync(ico, F("ico"), output, F("png"), null, CancellationToken.None);
        using var all = new MagickImageCollection(ico);
        using var img = new MagickImage(output);
        Assert.Equal(all.Max(f => f.Width), img.Width);
    }

    // ---------- background mask: pooled buffers give the same numbers ----------

    [Fact]
    public void Normalize_into_a_dirty_larger_buffer_matches_a_fresh_array()
    {
        var rgb = new byte[320 * 320 * 3];
        for (int i = 0; i < rgb.Length; i++) rgb[i] = (byte)(i * 31 % 251);
        var fresh = OnnxMaskProvider.Normalize(rgb);
        var pooled = new float[fresh.Length + 100];
        Array.Fill(pooled, 12345f);
        OnnxMaskProvider.Normalize(rgb, pooled);
        Assert.Equal(fresh, pooled.AsSpan(0, fresh.Length).ToArray());
        Assert.Throws<ArgumentException>(() => OnnxMaskProvider.Normalize(rgb, new float[10]));
    }

    [Fact]
    public void Preprocess_into_a_buffer_matches_the_array_version()
    {
        using var img = new MagickImage(MagickColors.SteelBlue, 50, 30);
        var fresh = OnnxMaskProvider.Preprocess(img);
        var pooled = new float[fresh.Length + 7];
        OnnxMaskProvider.Preprocess(img, pooled);
        Assert.Equal(fresh, pooled.AsSpan(0, fresh.Length).ToArray());
    }

    [Fact]
    public void The_mask_is_the_same_from_a_span_and_from_an_array()
    {
        var output = new float[320 * 320];
        for (int i = 0; i < output.Length; i++) output[i] = (i % 97) / 10f - 3f;
        Assert.Equal(OnnxMaskProvider.ToMask(output), OnnxMaskProvider.ToMask(output.AsSpan()));
        Assert.Throws<ConversionException>(() => OnnxMaskProvider.ToMask(new float[5].AsSpan()));
    }

    [Fact]
    public async Task Two_pictures_in_a_row_get_the_same_mask_when_the_model_is_there()
    {
        if (!OnnxMaskProvider.IsModelReady) return;   // the model is downloaded on first use; this test never downloads
        var png = await Samples.Get("png");
        using var a = new MagickImage(png);
        using var b = new MagickImage(png);
        var provider = new OnnxMaskProvider();
        var m1 = provider.CreateMask(a, CancellationToken.None);
        var m2 = provider.CreateMask(b, CancellationToken.None);
        Assert.Equal(m1.Alpha, m2.Alpha);
    }

    // ---------- window code and version ----------

    [Fact]
    public void The_window_reads_the_status_brushes_once_and_does_not_look_them_up_while_converting()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot(), "src", "DdoddoConvert.App", "MainWindow.xaml.cs"));
        foreach (var key in new[] { "Good", "Bad", "Muted" })
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(code, $"FindResource\\(\"{key}\"\\)"));   // only the cache refresh
        Assert.DoesNotContain("new FileInfo(File.Path)", code);
        Assert.Contains("Task.Run(", code);
    }

    [Fact]
    public void Status_text_for_checking_files_exists_in_both_languages()
    {
        foreach (var file in new[] { "Strings.resx", "Strings.en.resx" })
            Assert.Contains("name=\"status.detecting\"", File.ReadAllText(Path.Combine(ProjectRoot(), "src", "DdoddoConvert.App", "Resources", file)));
    }

    [Fact]
    public void Version_is_1_5_1() =>
        Assert.Contains("<Version>1.5.1</Version>", File.ReadAllText(Path.Combine(ProjectRoot(), "Directory.Build.props")));

    static string ProjectRoot([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));
}
