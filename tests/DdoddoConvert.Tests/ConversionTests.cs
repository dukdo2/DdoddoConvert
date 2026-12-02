using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;
using Xunit.Abstractions;

namespace DdoddoConvert.Tests;

public class ConversionTests(ITestOutputHelper log)
{
    // Inputs the tests can make on this PC (without ffmpeg).
    static readonly string[] Inputs =
    [
        "png", "jpg", "webp", "bmp", "gif", "tiff", "ico", "heic", "avif",
        "wav", "mp3", "m4a", "flac", "wma",
        "mp4", "wmv",
        "docx", "doc", "rtf", "odt", "txt", "pdf",
        "xlsx", "xls", "csv", "ods",
        "pptx", "ppt", "odp",
        "hwp", "hwpx",
    ];

    // No ffmpeg: the matrix covers what every PC gets out of the box.
    static Converter NewConverter() => new(new FfmpegEngine(@"C:\nonexistent\ffmpeg.exe"));

    public static IEnumerable<object[]> Pairs()
    {
        var c = NewConverter();
        foreach (var from in Inputs)
            foreach (var to in c.TargetsFor(FormatCatalog.Get(from)))
                yield return [from, to.Id];
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public async Task Converts(string fromId, string toId)
    {
        var src = await Samples.Get(fromId);
        var before = Samples.Hash(src);
        var outDir = Path.Combine(Samples.Out, fromId);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await NewConverter().ConvertAsync(src, FormatCatalog.Get(fromId), FormatCatalog.Get(toId), outDir);
        log.WriteLine($"{fromId} -> {toId}: {r.Message} {sw.ElapsedMilliseconds} ms");
        Assert.True(r.Success, r.Message);
        Assert.True(File.Exists(r.Output));
        Assert.Equal(toId == "jpg" ? ".jpg" : "." + toId, Path.GetExtension(r.Output));
        Assert.Equal(before, Samples.Hash(src));                      // original untouched
        if (toId is not ("html" or "xps"))
        {
            var d = FormatDetector.Detect(r.Output!);
            Assert.Equal(toId, d.Format?.Id);                          // the new file really is that format
        }
    }

    [Fact]
    public async Task NeverOverwrites()
    {
        var src = await Samples.Get("png");
        var dir = Path.Combine(Samples.Out, "overwrite");
        var c = NewConverter();
        var a = await c.ConvertAsync(src, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), dir);
        var b = await c.ConvertAsync(src, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), dir);
        Assert.True(a.Success && b.Success);
        Assert.NotEqual(a.Output, b.Output);
        Assert.EndsWith(" (2).jpg", b.Output);
    }

    [Fact]
    public async Task WrongExtensionIsDetectedAndFixed()
    {
        var png = await Samples.Get("png");
        var dir = Path.Combine(Samples.Out, "mismatch");
        Directory.CreateDirectory(dir);
        var fake = Path.Combine(dir, "photo.jpg");
        File.Copy(png, fake, true);
        var d = FormatDetector.Detect(fake);
        Assert.Equal("png", d.Format!.Id);
        Assert.True(d.ExtensionMismatch);
        var c = NewConverter();
        Assert.Equal("png", c.CommonTargets([d])[0].Id);              // first offer: fix the name
        var r = await c.ConvertAsync(fake, d.Format, FormatCatalog.Get("png"), null);
        Assert.True(r.Success, r.Message);
        Assert.Equal(Samples.Hash(png), Samples.Hash(r.Output!));
        // And a real conversion to jpg reads it as PNG and writes a JPEG next to it.
        var j = await c.ConvertAsync(fake, d.Format, FormatCatalog.Get("jpg"), null);
        Assert.True(j.Success, j.Message);
        Assert.Equal("jpg", FormatDetector.Detect(j.Output!).Format!.Id);
    }

    [Fact]
    public async Task AnimatedGifStaysAnimatedInWebp()
    {
        var gif = await Samples.Get("gif");
        var r = await NewConverter().ConvertAsync(gif, FormatCatalog.Get("gif"), FormatCatalog.Get("webp"), Path.Combine(Samples.Out, "anim"));
        Assert.True(r.Success, r.Message);
        using var frames = new ImageMagick.MagickImageCollection(r.Output!);
        Assert.Equal(3, frames.Count);
    }

    [Fact]
    public async Task BrokenFileFailsCleanly()
    {
        var dir = Path.Combine(Samples.Out, "broken");
        Directory.CreateDirectory(dir);
        var png = await Samples.Get("png");
        var bytes = File.ReadAllBytes(png);
        var bad = Path.Combine(dir, "bad.png");
        File.WriteAllBytes(bad, bytes.AsSpan(0, 40).ToArray());      // header only
        var r = await NewConverter().ConvertAsync(bad, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), dir);
        Assert.False(r.Success);
        Assert.False(File.Exists(Path.Combine(dir, "bad.jpg")));      // no half-written file left
    }

    [Fact]
    public void DocumentTargetsDependOnProgram()
    {
        var c = NewConverter();
        Assert.Contains(c.TargetsFor(FormatCatalog.Get("docx")), t => t.Id == "pdf");
        Assert.DoesNotContain(c.TargetsFor(FormatCatalog.Get("docx")), t => t.Id == "xlsx");
        Assert.Contains(c.TargetsFor(FormatCatalog.Get("xlsx")), t => t.Id == "csv");
        Assert.DoesNotContain(c.TargetsFor(FormatCatalog.Get("pptx")), t => t.Id == "docx");
    }
}
