using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;

namespace DdoddoConvert.Tests;

public class BatchAndPagesTests
{
    static DetectedFile Fake(string name, string id) => new(name, FormatCatalog.Get(id), FormatCatalog.Get(id), null);

    [Fact]
    public void CategoryFollowsTheFilesJustAdded()
    {
        var b = new FileBatch();
        var r1 = b.Add([Fake("a.docx", "docx"), Fake("b.xlsx", "xlsx")]);
        Assert.Equal(Category.Document, b.Category);
        Assert.Equal(2, r1.Added.Count);

        // Bringing in a picture switches to images and drops the documents.
        var r2 = b.Add([Fake("c.png", "png")]);
        Assert.Equal(Category.Image, b.Category);
        Assert.Equal(Category.Document, r2.SwitchedFrom);
        Assert.Equal(2, r2.Removed);
        Assert.Single(b.Files);

        // Mixed drop: the first file decides, the others are reported.
        var r3 = b.Add([Fake("d.mp3", "mp3"), Fake("e.jpg", "jpg")]);
        Assert.Equal(Category.Audio, b.Category);
        Assert.Single(r3.OtherKind);
        Assert.Equal("d.mp3", Assert.Single(b.Files).Path);

        // Same file twice is not listed twice; unsupported files are reported.
        var r4 = b.Add([Fake("d.mp3", "mp3"), new DetectedFile("x.zip", null, null, "지원하지 않는 형식입니다.")]);
        Assert.Empty(r4.Added);
        Assert.Single(r4.Unsupported);
        Assert.Null(r4.SwitchedFrom);

        b.Remove("d.mp3");
        Assert.Null(b.Category);
    }

    [Fact]
    public void DocumentsOfferPicturesAndPicturesOfferDocuments()
    {
        var c = new Converter(new FfmpegEngine(@"C:\nonexistent\ffmpeg.exe"));
        var pdf = c.TargetsFor(FormatCatalog.Get("pdf")).Select(t => t.Id).ToList();
        Assert.Contains("jpg", pdf);
        Assert.Contains("png", pdf);
        var png = c.TargetsFor(FormatCatalog.Get("png")).Select(t => t.Id).ToList();
        Assert.Contains("pdf", png);
        Assert.Contains("docx", png);
        Assert.DoesNotContain(c.TargetsFor(FormatCatalog.Get("mp3")), t => t.Category != Category.Audio);
    }

    [Fact]
    public async Task EveryPageBecomesOnePicture()
    {
        var dir = Path.Combine(Samples.Out, "pages");
        Directory.CreateDirectory(dir);
        var docx = Path.Combine(dir, "three.docx");
        Office.MakeThreePageDocx(docx);
        var c = new Converter();

        // Straight from Word (temporary PDF inside) and from a PDF.
        var fromWord = await c.ConvertAsync(docx, FormatCatalog.Get("docx"), FormatCatalog.Get("png"), dir);
        Assert.True(fromWord.Success, fromWord.Message);
        Assert.Equal(3, fromWord.Outputs.Count);
        Assert.Equal(["three-1.png", "three-2.png", "three-3.png"], fromWord.Outputs.Select(Path.GetFileName));

        var pdf = await c.ConvertAsync(docx, FormatCatalog.Get("docx"), FormatCatalog.Get("pdf"), dir);
        Assert.True(pdf.Success, pdf.Message);
        var fromPdf = await c.ConvertAsync(pdf.Output!, FormatCatalog.Get("pdf"), FormatCatalog.Get("jpg"), dir);
        Assert.True(fromPdf.Success, fromPdf.Message);
        Assert.Equal(3, fromPdf.Outputs.Count);
        foreach (var o in fromPdf.Outputs) Assert.Equal("jpg", FormatDetector.Detect(o).Format!.Id);

        // Converting again never overwrites the pages already there.
        var again = await c.ConvertAsync(pdf.Output!, FormatCatalog.Get("pdf"), FormatCatalog.Get("jpg"), dir);
        Assert.Empty(again.Outputs.Intersect(fromPdf.Outputs));
        Assert.Equal(6, Directory.GetFiles(dir, "three-*.jpg").Length);
    }
}
