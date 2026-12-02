using System.Diagnostics;
using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;
using DdoddoConvert.Core.Update;
using ImageMagick;
using Windows.Data.Pdf;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Storage;
using Xunit.Abstractions;

namespace DdoddoConvert.Tests;

/// <summary>1.0.0 beta 2: sound from video, pictures into one PDF, parallel work, Office kept open, error log, checks.</summary>
public class NextVersionTests(ITestOutputHelper log)
{
    static Converter NewConverter() => new(new FfmpegEngine(@"C:\nonexistent\ffmpeg.exe"));
    static FileFormat F(string id) => FormatCatalog.Get(id);

    static string Dir(string name)
    {
        var d = Path.Combine(Samples.Out, name);
        if (Directory.Exists(d)) Directory.Delete(d, true);
        Directory.CreateDirectory(d);
        return d;
    }

    // ---------- sound from video ----------

    [Fact]
    public void VideosOfferTheirSound()
    {
        var targets = NewConverter().TargetsFor(F("mp4")).Select(t => t.Id).ToList();
        Assert.Contains("mp3", targets);
        Assert.Contains("m4a", targets);
        Assert.Contains("wav", targets);
        Assert.NotNull(Converter.NoteFor(F("mp4"), F("mp3")));
    }

    [Fact]
    public async Task SilentVideoSaysItHasNoSound()
    {
        var dir = Dir("silent");
        var path = Path.Combine(dir, "silent.mp4");
        var comp = new MediaComposition();
        comp.Clips.Add(MediaClip.CreateFromColor(Windows.UI.Color.FromArgb(255, 200, 50, 50), TimeSpan.FromSeconds(1)));
        var folder = await StorageFolder.GetFolderFromPathAsync(dir);
        var file = await folder.CreateFileAsync("silent.mp4", CreationCollisionOption.ReplaceExisting);
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Vga);
        profile.Audio = null;
        Assert.Equal(Windows.Media.Transcoding.TranscodeFailureReason.None, await comp.RenderToFileAsync(file, MediaTrimmingPreference.Fast, profile));

        var r = await NewConverter().ConvertAsync(path, F("mp4"), F("mp3"), dir);
        Assert.False(r.Success);
        Assert.Contains("소리가 없어", r.Message);
        Assert.Empty(Directory.GetFiles(dir, "*.mp3"));
    }

    // ---------- pictures into one PDF ----------

    [Fact]
    public async Task PicturesGoIntoOnePdf()
    {
        var dir = Dir("combine");
        var gray = Path.Combine(dir, "gray.jpg");
        using (var g = new MagickImage("gradient:black-white", 120, 300)) { g.ColorType = ColorType.Grayscale; g.Write(gray, MagickFormat.Jpeg); }
        var inputs = new List<(string, FileFormat)>
        {
            (await Samples.Get("png"), F("png")),       // transparent corner
            (await Samples.Get("jpg"), F("jpg")),
            (await Samples.Get("gif"), F("gif")),       // animated: first frame
            (await Samples.Get("heic"), F("heic")),
            (gray, F("jpg")),                           // one colour channel
        };
        var hashes = inputs.Select(i => Samples.Hash(i.Item1)).ToList();
        var r = await NewConverter().CombineToPdfAsync(inputs, dir);
        Assert.True(r.Success, r.Message);
        Assert.Equal("sample 샘플 외 4장.pdf", Path.GetFileName(r.Output));
        Assert.Equal("pdf", FormatDetector.Detect(r.Output!).Format!.Id);
        Assert.Equal(hashes, inputs.Select(i => Samples.Hash(i.Item1)));

        var pdf = await PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(r.Output!));
        Assert.Equal(5u, pdf.PageCount);
        // Page shapes follow the pictures: the 320x200 sample is wide, the 120x300 gray one is tall.
        using (var p0 = pdf.GetPage(0)) Assert.True(p0.Size.Width > p0.Size.Height);
        using (var p4 = pdf.GetPage(4)) Assert.True(p4.Size.Height > p4.Size.Width);

        // Each page really shows its picture: render the last page and check it goes from dark to light.
        var pages = await NewConverter().ConvertAsync(r.Output!, F("pdf"), F("png"), dir);
        Assert.True(pages.Success, pages.Message);
        Assert.Equal(5, pages.Outputs.Count);
        using var last = new MagickImage(pages.Outputs[4]);
        using var px = last.GetPixels();
        var top = px.GetPixel((int)last.Width / 2, 2)!.ToColor()!;
        var bottom = px.GetPixel((int)last.Width / 2, (int)last.Height - 3)!.ToColor()!;
        Assert.True(top.R < 60 && bottom.R > 190, $"top {top.R}, bottom {bottom.R}");

        // Again: a new name, nothing overwritten.
        var again = await NewConverter().CombineToPdfAsync(inputs, dir);
        Assert.Equal("sample 샘플 외 4장 (2).pdf", Path.GetFileName(again.Output));
    }

    [Fact]
    public async Task BrokenPictureStopsTheCombinedPdfCleanly()
    {
        var dir = Dir("combine-bad");
        var bad = Path.Combine(dir, "bad.png");
        File.WriteAllBytes(bad, File.ReadAllBytes(await Samples.Get("png")).AsSpan(0, 40).ToArray());
        var r = await NewConverter().CombineToPdfAsync([(await Samples.Get("png"), F("png")), (bad, F("png"))], dir);
        Assert.False(r.Success);
        Assert.Contains("bad.png", r.Message);
        Assert.Empty(Directory.GetFiles(dir, "*.pdf"));
    }

    // ---------- several at once ----------

    [Fact]
    public async Task FilesConvertedAtTheSameTimeGetTheirOwnNames()
    {
        var dir = Dir("parallel-names");
        var png = await Samples.Get("png");
        var c = NewConverter();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => c.ConvertAsync(png, F("png"), F("webp"), dir)));
        Assert.All(results, r => Assert.True(r.Success, r.Message));
        Assert.Equal(8, results.Select(r => r.Output).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(8, Directory.GetFiles(dir, "*.webp").Length);
    }

    [Fact]
    public async Task ParallelPicturesAreFaster()
    {
        var src = Dir("parallel-src");
        var files = new List<string>();
        for (int i = 0; i < 12; i++)
        {
            var p = Path.Combine(src, $"photo{i}.png");
            using var img = new MagickImage("plasma:", 1600, 1200);
            img.Write(p, MagickFormat.Png);
            files.Add(p);
        }
        var c = NewConverter();
        int width = Converter.Parallelism(F("png"), F("jpg"));

        var sw = Stopwatch.StartNew();
        foreach (var f in files) Assert.True((await c.ConvertAsync(f, F("png"), F("jpg"), Dir("parallel-a"))).Success);
        var one = sw.Elapsed;

        sw.Restart();
        var outB = Dir("parallel-b");
        var running = new List<Task<ConversionResult>>();
        var done = new List<ConversionResult>();
        foreach (var f in files)
        {
            running.Add(c.ConvertAsync(f, F("png"), F("jpg"), outB));
            if (running.Count >= width) { var t = await Task.WhenAny(running); running.Remove(t); done.Add(t.Result); }
        }
        done.AddRange(await Task.WhenAll(running));
        var many = sw.Elapsed;
        Assert.All(done, r => Assert.True(r.Success, r.Message));
        log.WriteLine($"12 pictures PNG->JPG: one at a time {one.TotalMilliseconds:0} ms, {width} at a time {many.TotalMilliseconds:0} ms ({Environment.ProcessorCount} cores)");
        if (width > 1) Assert.True(many < one, $"{many} vs {one}");
    }

    [Fact]
    public void OfficeAndVideoRunOneAtATime()
    {
        Assert.Equal(1, Converter.Parallelism(F("docx"), F("pdf")));
        Assert.Equal(1, Converter.Parallelism(F("png"), F("docx")));
        Assert.Equal(1, Converter.Parallelism(F("pdf"), F("docx")));
        Assert.Equal(1, Converter.Parallelism(F("mp4"), F("mp3")));
        Assert.True(Converter.Parallelism(F("png"), F("jpg")) >= 1);
    }

    // ---------- Office kept open during a batch ----------

    static HashSet<int> WordPids() => Process.GetProcessesByName("WINWORD").Select(p => p.Id).ToHashSet();

    [Fact]
    public async Task WordStartsOncePerBatchAndClosesAfter()
    {
        var docx = await Samples.Get("docx");
        var rtf = await Samples.Get("rtf");
        var odt = await Samples.Get("odt");
        var dir = Dir("office-batch");
        var before = WordPids();
        var seen = new HashSet<int>();
        var c = NewConverter();
        var sw = Stopwatch.StartNew();
        using (c.KeepOfficeOpen())
        {
            foreach (var (path, id) in new[] { (docx, "docx"), (rtf, "rtf"), (odt, "odt"), (docx, "docx") })
            {
                var r = await c.ConvertAsync(path, F(id), F("pdf"), dir);
                Assert.True(r.Success, r.Message);
                seen.UnionWith(WordPids().Except(before));
            }
        }
        var batch = sw.Elapsed;
        Assert.Single(seen);                        // one Word for all four documents

        // Closed after the batch (Word may take a moment to exit).
        var deadline = DateTime.Now.AddSeconds(20);
        while (WordPids().Intersect(seen).Any() && DateTime.Now < deadline) Thread.Sleep(300);
        Assert.Empty(WordPids().Intersect(seen));

        // The same four documents without keeping Word open, for comparison.
        sw.Restart();
        foreach (var (path, id) in new[] { (docx, "docx"), (rtf, "rtf"), (odt, "odt"), (docx, "docx") })
            Assert.True((await c.ConvertAsync(path, F(id), F("pdf"), dir)).Success);
        log.WriteLine($"4 documents to PDF: Word kept open {batch.TotalMilliseconds:0} ms, Word started each time {sw.Elapsed.TotalMilliseconds:0} ms");
        deadline = DateTime.Now.AddSeconds(20);
        while (WordPids().Except(before).Any() && DateTime.Now < deadline) Thread.Sleep(300);
        Assert.Empty(WordPids().Except(before));    // nothing left behind
    }

    // ---------- error log ----------

    [Fact]
    public async Task FailuresAreWrittenToTheErrorLog()
    {
        var dir = Dir("errorlog");
        ErrorLog.Folder = Path.Combine(dir, "logs");
        try
        {
            var bad = Path.Combine(dir, "broken picture.png");
            File.WriteAllBytes(bad, File.ReadAllBytes(await Samples.Get("png")).AsSpan(0, 40).ToArray());
            var r = await NewConverter().ConvertAsync(bad, F("png"), F("jpg"), dir);
            Assert.False(r.Success);
            var text = File.ReadAllText(ErrorLog.FilePath!);
            Assert.Contains("broken picture.png (png, 40 B) -> jpg", text);
            Assert.Contains("· Windows ", text);
            Assert.Contains("ImageMagick.", text);              // the inner detail is kept for diagnosis

            // A skip is not an error.
            var png = await Samples.Get("png");
            await NewConverter().ConvertAsync(png, F("png"), F("png"), dir);
            Assert.DoesNotContain("sample", File.ReadAllText(ErrorLog.FilePath!));
        }
        finally { ErrorLog.Folder = null; }
    }

    // ---------- checks before converting ----------

    [Fact]
    public void FolderChecks()
    {
        var dir = Dir("preflight");
        Assert.Null(Preflight.CannotWrite(dir));
        Assert.Empty(Directory.GetFiles(dir));                        // the probe file is gone
        var file = Path.Combine(dir, "a file");
        File.WriteAllText(file, "x");
        Assert.NotNull(Preflight.CannotWrite(Path.Combine(file, "sub")));   // a "folder" inside a file
        Assert.NotNull(Preflight.FreeBytes(dir));
        Assert.True(Preflight.EstimateOutputBytes(1_000_000, F("mp3"), F("wav")) > Preflight.EstimateOutputBytes(1_000_000, F("wav"), F("mp3")));
        Assert.True(Preflight.EstimateOutputBytes(1_000_000, F("pdf"), F("png")) >= 20_000_000);
    }

    [Fact]
    public void NoShortfallWithPlentyOfSpace()
    {
        var png = Samples.Get("png").GetAwaiter().GetResult();
        Assert.Empty(Preflight.SpaceShortfalls([(png, F("png"))], F("jpg"), null));
    }

    [Fact]
    public async Task VeryLongPathsAreReportedForOffice()
    {
        var dir = Dir("long");
        var deep = Path.Combine(dir, new string('가', 90), new string('나', 90), new string('다', 60));
        Directory.CreateDirectory(deep);
        var doc = Path.Combine(deep, "문서.docx");
        File.Copy(await Samples.Get("docx"), doc);
        Assert.True(doc.Length > 259);
        var r = await NewConverter().ConvertAsync(doc, F("docx"), F("pdf"), null);
        Assert.False(r.Success);
        Assert.Contains("경로가 너무 깁니다", r.Message);
        // The picture engine cannot either: a clear message instead of "could not read".
        var png = Path.Combine(deep, "그림.png");
        File.Copy(await Samples.Get("png"), png);
        var p = await NewConverter().ConvertAsync(png, F("png"), F("jpg"), null);
        Assert.Contains("경로가 너무 깁니다", p.Message);
        var c = await NewConverter().CombineToPdfAsync([(png, F("png"))], dir);
        Assert.Contains("경로가 너무 깁니다", c.Message);
    }

    static AppVersion Beta0() { Assert.True(AppVersion.TryParse("1.0.0-beta.0", out var v)); return v; }

    // ---------- update download against the real release (only when asked: DDC_LIVE=1) ----------

    [Fact]
    public async Task LiveReleaseDownloadsAndMatchesItsChecksum()
    {
        if (Environment.GetEnvironmentVariable("DDC_LIVE") != "1") return;
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DdoddoConvert-test");
        var json = await http.GetStringAsync("https://api.github.com/repos/dukdo2/DdoddoConvert/releases");
        var releases = UpdateService.ParseReleases(json);
        var beta1 = Assert.Single(releases, r => r.Tag == "v1.0.0-beta.1");
        Assert.Equal(64, beta1.Sha256!.Length);
        // A program pretending to be beta 0 would move to it.
        Assert.Equal(beta1, UpdateService.PickNewer(releases.Where(r => r.Tag == "v1.0.0-beta.1"), Beta0()));
        var path = await UpdateService.DownloadAsync(beta1);
        Assert.Equal(beta1.AssetSize, new FileInfo(path).Length);
        log.WriteLine(path);
    }
}
