using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;
using ImageMagick;

namespace DdoddoConvert.Tests;

/// <summary>1.0.0: picture size and quality, remembered settings, folders, PDF join/split, cancelling.</summary>
public class Release1Tests
{
    static string Dir(string name)
    {
        var d = Path.Combine(Samples.Out, "r1-" + name);
        if (Directory.Exists(d)) Directory.Delete(d, true);
        Directory.CreateDirectory(d);
        return d;
    }

    static async Task<string> BigPhoto(string dir)
    {
        var path = Path.Combine(dir, "big.png");
        using var img = new MagickImage("plasma:fractal", 2400, 1600);
        await img.WriteAsync(path, MagickFormat.Png);
        return path;
    }

    [Fact]
    public async Task PicturesCanBeMadeSmaller()
    {
        var dir = Dir("resize");
        var src = await BigPhoto(dir);
        var c = new Converter { ImageOptions = new ImageOptions(MaxSide: 1200) };
        var r = await c.ConvertAsync(src, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), Path.Combine(dir, "out"));
        Assert.True(r.Success, r.Message);
        var info = new MagickImageInfo(r.Output!);
        Assert.Equal(1200u, info.Width);
        Assert.Equal(800u, info.Height);                       // shape kept

        // A small picture is never enlarged.
        var small = await Samples.Get("png");                  // 320 x 200
        var r2 = await c.ConvertAsync(small, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), Path.Combine(dir, "out2"));
        Assert.Equal(320u, new MagickImageInfo(r2.Output!).Width);

        // Same format: with a size set it is written again (smaller), not skipped.
        var r3 = await c.ConvertAsync(src, FormatCatalog.Get("png"), FormatCatalog.Get("png"), Path.Combine(dir, "out3"));
        Assert.True(r3.Success, r3.Message);
        Assert.Equal(1200u, new MagickImageInfo(r3.Output!).Width);
        // Without options the same format is still only skipped.
        var r4 = await new Converter().ConvertAsync(src, FormatCatalog.Get("png"), FormatCatalog.Get("png"), Path.Combine(dir, "out4"));
        Assert.False(r4.Success);
        Assert.StartsWith("이미 ", r4.Message);
    }

    [Fact]
    public async Task LowerQualityMakesSmallerFiles()
    {
        var dir = Dir("quality");
        var src = await BigPhoto(dir);
        long Size(ImageOptions o, string sub)
        {
            var r = new Converter { ImageOptions = o }.ConvertAsync(src, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), Path.Combine(dir, sub)).Result;
            Assert.True(r.Success, r.Message);
            return new FileInfo(r.Output!).Length;
        }
        long high = Size(ImageOptions.Default, "high"), normal = Size(new(null, ImageOptions.Normal), "normal"), small = Size(new(null, ImageOptions.Small), "small");
        Assert.True(high > normal && normal > small, $"{high} {normal} {small}");
    }

    [Fact]
    public void SettingsAreRemembered()
    {
        var dir = Dir("settings");
        var path = Path.Combine(dir, "settings.json");
        Assert.Equal("high", AppSettings.Load(path).ImageQuality);     // no file: defaults
        var s = new AppSettings { OtherFolder = @"D:\결과", UseOtherFolder = true, ImageMaxSide = 1920, ImageQuality = "small", CombinePdf = false };
        s.LastTarget["Image"] = "webp";
        s.Save(path);
        var t = AppSettings.Load(path);
        Assert.Equal(@"D:\결과", t.OtherFolder);
        Assert.True(t.UseOtherFolder);
        Assert.False(t.CombinePdf);
        Assert.Equal("webp", t.LastTarget["Image"]);
        Assert.Equal(new ImageOptions(1920, ImageOptions.Small), t.ToImageOptions());
        File.WriteAllText(path, "{ broken");
        Assert.Equal("high", AppSettings.Load(path).ImageQuality);      // a damaged file gives the defaults
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void FoldersAreSearchedWithSubfolders()
    {
        var dir = Dir("folders");
        var root = Path.Combine(dir, "사진");
        Directory.CreateDirectory(Path.Combine(root, "2024", "여름"));
        File.WriteAllText(Path.Combine(root, "a.png"), "x");
        File.WriteAllText(Path.Combine(root, "2024", "b.png"), "x");
        File.WriteAllText(Path.Combine(root, "2024", "여름", "c.png"), "x");
        var hidden = Path.Combine(root, "hidden.png");
        File.WriteAllText(hidden, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var single = Path.Combine(dir, "single.png");
        File.WriteAllText(single, "x");

        var e = InputFiles.Expand([root, single]);
        Assert.True(e.HadFolder);
        Assert.False(e.Truncated);
        Assert.Equal(4, e.Files.Count);                                  // hidden file left out
        var c = e.Files.Single(f => f.Path.EndsWith("c.png"));
        Assert.Equal(Path.Combine("사진", "2024", "여름"), c.RelativeFolder);
        Assert.Null(e.Files.Single(f => f.Path == single).RelativeFolder);

        Assert.Equal(Path.Combine(@"E:\결과", "사진", "2024", "여름"), InputFiles.OutputFolder(c, @"E:\결과", keepFolders: true));
        Assert.Equal(@"E:\결과", InputFiles.OutputFolder(c, @"E:\결과", keepFolders: false));
        Assert.Null(InputFiles.OutputFolder(c, null, keepFolders: true));   // next to the original

        Assert.True(InputFiles.Expand([root], limit: 2).Truncated);
    }

    [Fact]
    public void BatchCanPreferTheMostCommonKind()
    {
        var b = new FileBatch();
        DetectedFile F(string name, string id) => new(name, FormatCatalog.Get(id), FormatCatalog.Get(id), null);
        var r = b.Add([F("a.mp3", "mp3"), F("b.png", "png"), F("c.png", "png")], prefer: Category.Image);
        Assert.Equal(Category.Image, b.Category);
        Assert.Equal(2, r.Added.Count);
        Assert.Single(r.OtherKind);
    }

    static async Task<string> PdfOfPages(string dir, string name, int pages)
    {
        // Pictures into one PDF: an easy way to get a PDF with a known number of pages.
        var pics = new List<(string, FileFormat)>();
        for (int i = 0; i < pages; i++)
        {
            var p = Path.Combine(dir, $"{name}-src{i}.png");
            using var img = new MagickImage(new MagickColor((byte)(i * 60), 80, 160), 200, 280);
            await img.WriteAsync(p, MagickFormat.Png);
            pics.Add((p, FormatCatalog.Get("png")));
        }
        var r = await new Converter().CombineToPdfAsync(pics, dir);
        Assert.True(r.Success, r.Message);
        var final = Path.Combine(dir, name + ".pdf");
        File.Move(r.Output!, final);
        return final;
    }

    [Fact]
    public async Task PdfsAreJoinedAndTakenApart()
    {
        var dir = Dir("pdf");
        var a = await PdfOfPages(dir, "가", 3);
        var b = await PdfOfPages(dir, "나", 2);
        var docPdf = await Samples.Get("pdf");                           // made by Word
        var c = new Converter();
        var before = Samples.Hash(a);

        var m = await c.MergePdfsAsync([a, b, docPdf], Path.Combine(dir, "merge"));
        Assert.True(m.Success, m.Message);
        Assert.Equal("가 외 2개.pdf", Path.GetFileName(m.Output));
        Assert.Equal(3 + 2 + PdfTools.PageCount(docPdf), PdfTools.PageCount(m.Output!));
        Assert.Equal(before, Samples.Hash(a));

        var s = await c.SplitPdfAsync(a, null, Path.Combine(dir, "split"));
        Assert.True(s.Success, s.Message);
        Assert.Equal(["가-1.pdf", "가-2.pdf", "가-3.pdf"], s.Outputs.Select(Path.GetFileName));
        Assert.All(s.Outputs, o => Assert.Equal(1, PdfTools.PageCount(o)));
        Assert.False(File.Exists(Path.Combine(dir, "split", "가.pdf")));   // only the page files

        var x = await c.SplitPdfAsync(a, "3, 1-2", Path.Combine(dir, "extract"));
        Assert.True(x.Success, x.Message);
        Assert.Equal("가 (3,1-2쪽).pdf", Path.GetFileName(x.Output));
        Assert.Equal(3, PdfTools.PageCount(x.Output!));

        var bad = await c.SplitPdfAsync(a, "2-9", Path.Combine(dir, "bad"));
        Assert.False(bad.Success);
        Assert.Contains("3쪽까지", bad.Message);
        Assert.False(Directory.Exists(Path.Combine(dir, "bad")) && Directory.EnumerateFiles(Path.Combine(dir, "bad")).Any());

        var one = await c.SplitPdfAsync(await PdfOfPages(dir, "한쪽", 1), null, Path.Combine(dir, "one"));
        Assert.False(one.Success);
    }

    /// <summary>Each page's shown size in points (a page turned by /Rotate is reported as shown).</summary>
    static List<(double W, double H)> PageSizes(string pdf)
    {
        using var doc = PdfSharp.Pdf.IO.PdfReader.Open(pdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        return doc.Pages.Cast<PdfSharp.Pdf.PdfPage>().Select(p =>
        {
            double w = p.MediaBox.Width, h = p.MediaBox.Height;
            return p.Rotate % 180 != 0 ? (h, w) : (w, h);
        }).ToList();
    }

    [Fact]
    public async Task ExcelPageSetupIsUsedForPdf()
    {
        if (!OfficeEngine.Has(DocFamily.Excel)) return;
        var dir = Dir("excel-page");
        var src = Path.Combine(dir, "넓은 표.xlsx");
        Office.MakeWideXlsx(src);
        var before = Samples.Hash(src);
        var xlsx = FormatCatalog.Get("xlsx");
        var pdf = FormatCatalog.Get("pdf");

        // As saved: portrait at 100%, so the wide sheet takes many pages.
        var plain = await new Converter().ConvertAsync(src, xlsx, pdf, Path.Combine(dir, "plain"));
        Assert.True(plain.Success, plain.Message);
        var plainPages = PageSizes(plain.Output!);
        Assert.True(plainPages.Count > 4, $"{plainPages.Count} pages");

        // Landscape A3, each sheet on one page: the sheet and the chart sheet are one page each.
        var c = new Converter { PageOptions = new PageOptions(PageOrientationChoice.Landscape, PageFitChoice.Page, PaperChoice.A3) };
        var one = await c.ConvertAsync(src, xlsx, pdf, Path.Combine(dir, "one"));
        Assert.True(one.Success, one.Message);
        var onePages = PageSizes(one.Output!);
        Assert.Equal(2, onePages.Count);
        Assert.All(onePages, s => { Assert.InRange(s.W, 1188, 1193); Assert.InRange(s.H, 840, 844); });   // A3 landscape

        // Portrait A4, all columns on one page wide: fewer pages than as saved, all A4 portrait.
        c.PageOptions = new PageOptions(PageOrientationChoice.Portrait, PageFitChoice.Width, PaperChoice.A4);
        var wide = await c.ConvertAsync(src, xlsx, pdf, Path.Combine(dir, "wide"));
        Assert.True(wide.Success, wide.Message);
        var widePages = PageSizes(wide.Output!);
        Assert.InRange(widePages.Count, 2, plainPages.Count - 1);
        Assert.All(widePages, s => { Assert.InRange(s.W, 593, 597); Assert.InRange(s.H, 840, 844); });   // A4 portrait

        // Excel to picture goes through the same PDF step: one picture per page.
        c.PageOptions = new PageOptions(PageOrientationChoice.Landscape, PageFitChoice.Page, PaperChoice.A4);
        var png = await c.ConvertAsync(src, xlsx, FormatCatalog.Get("png"), Path.Combine(dir, "png"));
        Assert.True(png.Success, png.Message);
        Assert.Equal(2, png.Outputs.Count);
        var info = new MagickImageInfo(png.Outputs[0]);
        Assert.True(info.Width > info.Height, $"{info.Width}x{info.Height}");

        Assert.Equal(before, Samples.Hash(src));   // the workbook itself is never changed
    }

    [Fact]
    public void PageSetupIsRemembered()
    {
        var path = Path.Combine(Dir("page-settings"), "settings.json");
        var s = new AppSettings { PageOrientation = "landscape", PageFit = "width", PaperSize = "a3" };
        s.Save(path);
        var o = AppSettings.Load(path).ToPageOptions();
        Assert.Equal(new PageOptions(PageOrientationChoice.Landscape, PageFitChoice.Width, PaperChoice.A3), o);
        Assert.True(o.Active);
        Assert.False(new AppSettings().ToPageOptions().Active);   // default leaves the workbook's own setup
    }

    [Fact]
    public void PageListsAreRead()
    {
        Assert.Equal([1, 2, 3, 5], PdfTools.ParsePages("1-3, 5", 9, out _)!);
        Assert.Equal([4, 3, 2], PdfTools.ParsePages("4~2", 9, out _)!);
        Assert.Null(PdfTools.ParsePages("", 9, out var e1)); Assert.NotNull(e1);
        Assert.Null(PdfTools.ParsePages("0", 9, out _));
        Assert.Null(PdfTools.ParsePages("a-b", 9, out var e2)); Assert.Contains("a-b", e2);
        Assert.Null(PdfTools.ParsePages("10", 9, out var e3)); Assert.Contains("9쪽", e3);
    }

    [Fact]
    public async Task BrokenPdfIsNotJoined()
    {
        var dir = Dir("pdfbad");
        var bad = Path.Combine(dir, "bad.pdf");
        File.WriteAllText(bad, "%PDF-1.4\nnot really a pdf");
        var good = await PdfOfPages(dir, "좋은", 1);
        var r = await new Converter().MergePdfsAsync([good, bad], Path.Combine(dir, "out"));
        Assert.False(r.Success);
        Assert.Contains("bad.pdf", r.Message);
        Assert.False(Directory.Exists(Path.Combine(dir, "out")) && Directory.EnumerateFiles(Path.Combine(dir, "out")).Any());
    }

    /// <summary>Cancelling in the middle leaves no half-made file, for each kind of engine.</summary>
    [Theory]
    [InlineData("mp4", "wmv")]
    [InlineData("wav", "mp3")]
    [InlineData("docx", "pdf")]
    [InlineData("hwp", "pdf")]
    [InlineData("pdf", "png")]
    public async Task CancellingLeavesNothingBehind(string from, string to)
    {
        var src = await Samples.Get(from);
        var dir = Dir("cancel-" + from + "-" + to);
        foreach (var delay in new[] { 0, 150, 600 })
        {
            using var cts = new CancellationTokenSource();
            var task = new Converter().ConvertAsync(src, FormatCatalog.Get(from), FormatCatalog.Get(to), dir, null, cts.Token);
            if (delay > 0) await Task.Delay(delay);
            cts.Cancel();
            var r = await task;
            if (r.Success) { foreach (var o in r.Outputs) File.Delete(o); continue; }   // finished before the cancel: fine
            Assert.Equal("취소했습니다.", r.Message);
            Assert.Empty(Directory.EnumerateFiles(dir));
        }
    }
}
