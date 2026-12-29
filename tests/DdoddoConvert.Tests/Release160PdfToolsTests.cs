using System.Diagnostics;
using DdoddoConvert.Cli;
using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Windows.Storage;
using WinPdf = Windows.Data.Pdf.PdfDocument;

namespace DdoddoConvert.Tests;

/// <summary>1.6.0: list order, rotating pages, splitting by ranges, and the PDF commands of the command line.</summary>
public class Release160PdfToolsTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "Ddoddo160-" + Guid.NewGuid().ToString("N"));

    public Release160PdfToolsTests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    /// <summary>A PDF whose page n (1-based) is <c>first + n</c> points wide, so a page can be told apart after moving.</summary>
    string Pdf(string name, int pages, int first = 200, Action<PdfDocument>? change = null)
    {
        var path = Path.Combine(dir, name);
        using var doc = new PdfDocument();
        for (int i = 1; i <= pages; i++)
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(first + i);
            page.Height = XUnit.FromPoint(400);
        }
        change?.Invoke(doc);
        doc.Save(path);
        return path;
    }

    static int[] Widths(string path)
    {
        using var doc = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        return doc.Pages.Cast<PdfPage>().Select(p => (int)Math.Round(p.MediaBox.Width)).ToArray();
    }

    static int[] Turns(string path)
    {
        using var doc = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        return doc.Pages.Cast<PdfPage>().Select(p => p.Rotate).ToArray();
    }

    // ---------- join ----------

    [Fact]
    public async Task Merge_keeps_the_order_given_not_the_name_order()
    {
        var a = Pdf("a.pdf", 2, 200);
        var b = Pdf("b.pdf", 1, 300);
        var c = Pdf("c.pdf", 2, 400);
        var output = Path.Combine(dir, "joined.pdf");
        await PdfTools.MergeAsync([c, a, b], output, null, CancellationToken.None);
        Assert.Equal([401, 402, 201, 202, 301], Widths(output));
    }

    // ---------- turn ----------

    [Theory]
    [InlineData(90, 90)]
    [InlineData(180, 180)]
    [InlineData(270, 270)]
    [InlineData(-90, 270)]
    public async Task Rotate_turns_every_page_when_no_pages_are_named(int degrees, int expected)
    {
        var src = Pdf("s.pdf", 3);
        var output = Path.Combine(dir, "r.pdf");
        await PdfTools.RotateAsync(src, output, degrees, "  ", CancellationToken.None);
        Assert.Equal([expected, expected, expected], Turns(output));
        Assert.Equal([201, 202, 203], Widths(output));
        Assert.Equal([0, 0, 0], Turns(src));   // the original is not touched
    }

    [Fact]
    public async Task Rotate_turns_only_the_named_pages_and_each_once()
    {
        var src = Pdf("s.pdf", 4);
        var output = Path.Combine(dir, "r.pdf");
        await PdfTools.RotateAsync(src, output, 90, "2, 4, 2, 2-2", CancellationToken.None);
        Assert.Equal([0, 90, 0, 90], Turns(output));
    }

    [Fact]
    public async Task Rotate_adds_to_the_turn_a_page_already_has()
    {
        var src = Pdf("s.pdf", 2, change: d => d.Pages[0].Rotate = 270);
        var output = Path.Combine(dir, "r.pdf");
        await PdfTools.RotateAsync(src, output, 180, null, CancellationToken.None);
        Assert.Equal([90, 180], Turns(output));
    }

    /// <summary>Some scanners put the turn and the page size on the page tree, not on the page itself.</summary>
    [Fact]
    public async Task Rotate_adds_to_a_turn_the_page_inherits()
    {
        var src = Path.Combine(dir, "inherited.pdf");
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /Rotate 90 /MediaBox [0 0 200 400] >>",
            "<< /Type /Page /Parent 2 0 R >>",
            "<< /Type /Page /Parent 2 0 R >>",
        ];
        var text = new System.Text.StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(text.Length);
            text.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = text.Length;
        text.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) text.Append($"{o:D10} 00000 n \n");
        text.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(src, text.ToString(), System.Text.Encoding.ASCII);

        var output = Path.Combine(dir, "r.pdf");
        await PdfTools.RotateAsync(src, output, 90, "1", CancellationToken.None);
        var pdf = await WinPdf.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(output));
        using var first = pdf.GetPage(0);
        using var second = pdf.GetPage(1);
        Assert.True(first.Size.Height > first.Size.Width, "90 inherited + 90 = upside down, upright shape");
        Assert.True(second.Size.Width > second.Size.Height, "the other page stays as it was");
        Assert.Equal([180, 90], Turns(output));
    }

    [Fact]
    public async Task Rotate_keeps_bookmarks()
    {
        var src = Pdf("s.pdf", 2, change: d => d.Outlines.Add("second page", d.Pages[1]));
        var output = Path.Combine(dir, "r.pdf");
        await PdfTools.RotateAsync(src, output, 90, null, CancellationToken.None);
        using var doc = PdfReader.Open(output, PdfDocumentOpenMode.Modify);
        Assert.Equal("second page", Assert.Single(doc.Outlines).Title);
    }

    [Fact]
    public async Task Rotate_reads_a_file_that_only_has_an_owner_password()
    {
        var src = Pdf("locked.pdf", 2, change: d => d.SecuritySettings.OwnerPassword = "owner-only");
        var output = Path.Combine(dir, "r.pdf");
        await PdfTools.RotateAsync(src, output, 90, "1", CancellationToken.None);
        Assert.Equal([90, 0], Turns(output));
    }

    /// <summary>The black square in the top left corner has to be at the top right after a clockwise turn, as Windows draws it.</summary>
    [Fact]
    public async Task A_90_degree_turn_is_clockwise_when_the_page_is_drawn()
    {
        var src = Path.Combine(dir, "mark.pdf");
        using (var doc = new PdfDocument())
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(200);
            page.Height = XUnit.FromPoint(400);
            using (var gfx = XGraphics.FromPdfPage(page)) gfx.DrawRectangle(XBrushes.Black, 0, 0, 60, 60);
            doc.Save(src);
        }
        var output = Path.Combine(dir, "r.pdf");
        await PdfTools.RotateAsync(src, output, 90, null, CancellationToken.None);

        var pdf = await WinPdf.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(output));
        using var drawn = pdf.GetPage(0);
        Assert.True(drawn.Size.Width > drawn.Size.Height);   // now lying on its side
        var png = Path.Combine(dir, "drawn.png");
        using (var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream())
        {
            await drawn.RenderToStreamAsync(stream);
            using var file = File.Create(png);
            await stream.AsStreamForRead().CopyToAsync(file);
        }
        using var image = new ImageMagick.MagickImage(png);
        using var pixels = image.GetPixels();
        int w = (int)image.Width, h = (int)image.Height;
        byte Red(int x, int y) => pixels.GetPixel(x, y).ToColor()!.R;
        Assert.True(Red(w - w / 20, h / 20) < 60, "top right should be black");
        Assert.True(Red(w / 20, h / 20) > 200, "top left should be white");
        Assert.True(Red(w - w / 20, h - h / 20) > 200, "bottom right should be white");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(360)]
    [InlineData(-180)]
    public async Task Rotate_refuses_other_angles(int degrees)
    {
        var src = Pdf("s.pdf", 1);
        var output = Path.Combine(dir, "r.pdf");
        await Assert.ThrowsAsync<ConversionException>(() => PdfTools.RotateAsync(src, output, degrees, null, CancellationToken.None));
        Assert.False(File.Exists(output));
        var result = await new Converter().RotatePdfAsync(src, degrees, null, dir);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task Converter_rotate_writes_a_new_file_next_to_the_original()
    {
        var src = Pdf("report.pdf", 3);
        var reported = new List<double>();
        var result = await new Converter().RotatePdfAsync(src, 90, "1,3", null, new Now(reported.Add));
        Assert.True(result.Success, result.Message);
        Assert.NotEqual(src, result.Output);
        Assert.Equal(dir, Path.GetDirectoryName(result.Output));
        Assert.StartsWith("report (", Path.GetFileName(result.Output));
        Assert.Equal([90, 0, 90], Turns(result.Output!));
        Assert.Equal(1, reported[^1]);
    }

    [Theory]
    [InlineData("4")]
    [InlineData("0")]
    [InlineData("a")]
    public async Task Converter_rotate_refuses_wrong_pages_without_writing(string pages)
    {
        var src = Pdf("s.pdf", 3);
        var result = await new Converter().RotatePdfAsync(src, 90, pages, dir);
        Assert.False(result.Success);
        Assert.NotEmpty(result.Message);
        Assert.Single(Directory.GetFiles(dir));
    }

    // ---------- split by ranges ----------

    [Fact]
    public async Task Ranges_make_one_file_each_named_after_the_pages()
    {
        var src = Pdf("doc.pdf", 8);
        var written = await PdfTools.SplitRangesAsync(src, dir, "1-3, 4-6, 7", CancellationToken.None);
        Assert.Equal(["doc_p1-3.pdf", "doc_p4-6.pdf", "doc_p7.pdf"], written.Select(f => Path.GetFileName(f)));
        Assert.Equal([201, 202, 203], Widths(written[0]));
        Assert.Equal([204, 205, 206], Widths(written[1]));
        Assert.Equal([207], Widths(written[2]));
    }

    [Fact]
    public async Task Ranges_never_overwrite_and_keep_a_backwards_order()
    {
        var src = Pdf("doc.pdf", 3);
        var taken = Path.Combine(dir, "doc_p3-1.pdf");
        File.WriteAllText(taken, "already here");
        var written = await PdfTools.SplitRangesAsync(src, dir, "3-1,3-1", CancellationToken.None);
        Assert.Equal("already here", File.ReadAllText(taken));
        Assert.Equal(["doc_p3-1 (2).pdf", "doc_p3-1 (3).pdf"], written.Select(f => Path.GetFileName(f)));
        Assert.Equal([203, 202, 201], Widths(written[0]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1-2,,3")]
    [InlineData("1-2,")]
    [InlineData(",1")]
    [InlineData("1-2-3")]
    [InlineData("3-")]
    [InlineData("a-b")]
    [InlineData("1 3")]
    [InlineData("0-2")]
    [InlineData("1-2, 4-9")]
    public async Task Bad_ranges_give_a_message_and_write_nothing(string ranges)
    {
        var src = Pdf("doc.pdf", 5);
        var ex = await Assert.ThrowsAsync<ConversionException>(() => PdfTools.SplitRangesAsync(src, dir, ranges, CancellationToken.None));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        var result = await new Converter().SplitPdfRangesAsync(src, ranges, dir);
        Assert.False(result.Success);
        Assert.Equal(ex.Message, result.Message);
        Assert.Single(Directory.GetFiles(dir));
    }

    [Fact]
    public void Ranges_allow_spaces_and_the_usual_dashes()
    {
        var list = PdfTools.ParseRanges(" 1 - 3 ，4~5, 6–6 ", 6, out var error);
        Assert.Null(error);
        Assert.Equal([(1, 3), (4, 5), (6, 6)], list!);
    }

    [Fact]
    public async Task Converter_ranges_report_every_file_and_progress()
    {
        var src = Pdf("doc.pdf", 4);
        var reported = new List<double>();
        var result = await new Converter().SplitPdfRangesAsync(src, "1-2,3-4", null, new Now(reported.Add));
        Assert.True(result.Success, result.Message);
        Assert.Equal(["doc_p1-2.pdf", "doc_p3-4.pdf"], result.Outputs.Select(f => Path.GetFileName(f)));
        Assert.Equal(result.Outputs[0], result.Output);
        Assert.Equal([0.5, 1.0], reported);
    }

    [Fact]
    public async Task A_cancelled_range_split_leaves_nothing()
    {
        var src = Pdf("doc.pdf", 4);
        using var cts = new CancellationTokenSource();
        var result = await new Converter().SplitPdfRangesAsync(src, "1,2,3,4", null, new Now(_ => cts.Cancel()), cts.Token);
        Assert.True(result.Cancelled);
        Assert.Single(Directory.GetFiles(dir));
    }

    [Fact]
    public async Task Page_per_file_split_next_to_the_original_is_named_after_it()
    {
        var src = Pdf("report.pdf", 2);
        var result = await new Converter().SplitPdfAsync(src, null, null);
        Assert.True(result.Success, result.Message);
        Assert.Equal(["report-1.pdf", "report-2.pdf"], result.Outputs.Select(f => Path.GetFileName(f)));
    }

    // ---------- list order ----------

    [Theory]
    [InlineData(0, 3, false, true)]
    [InlineData(1, 3, true, true)]
    [InlineData(2, 3, true, false)]
    [InlineData(-1, 3, false, false)]
    [InlineData(0, 1, false, false)]
    public void Up_and_down_are_only_offered_where_they_do_something(int index, int count, bool up, bool down)
    {
        Assert.Equal(up, ListOrder.CanMoveUp(index, count));
        Assert.Equal(down, ListOrder.CanMoveDown(index, count));
    }

    [Theory]
    [InlineData(0, 0, "abcd")]   // dropped where it was
    [InlineData(0, 1, "abcd")]
    [InlineData(0, 3, "bcad")]
    [InlineData(0, 4, "bcda")]
    [InlineData(3, 0, "dabc")]
    [InlineData(2, 1, "acbd")]
    [InlineData(1, 99, "acdb")]
    public void Dropping_between_rows_puts_the_file_there(int from, int gap, string expected)
    {
        var list = new List<char>("abcd");
        int to = ListOrder.DropIndex(from, gap, list.Count);
        var moved = list[from];
        list.RemoveAt(from);
        list.Insert(to, moved);
        Assert.Equal(expected, new string([.. list]));
    }

    [Fact]
    public void New_files_find_their_place_in_name_order()
    {
        var list = new List<int>();
        foreach (var n in new[] { 10, 2, 7, 2, 1 })
            list.Insert(ListOrder.SortedIndex(list, n, (a, b) => a.CompareTo(b)), n);
        Assert.Equal([1, 2, 2, 7, 10], list);
    }

    // ---------- command line ----------

    static async Task<(int Code, string Text)> Run(params string[] args)
    {
        var text = new StringWriter();
        int code = await PdfCommand.RunAsync(args, text);
        return (code, text.ToString());
    }

    [Fact]
    public void Arguments_are_read_in_any_order()
    {
        var o = PdfCommand.Parse(["rotate", "--rotate", "-90", "in.pdf", "--pages", "1-3,5", "--out", "there"], out var error);
        Assert.Null(error);
        Assert.Equal("rotate", o!.Action);
        Assert.Equal(["in.pdf"], o.Inputs);
        Assert.Equal(-90, o.Rotate);
        Assert.Equal("1-3,5", o.Pages);
        Assert.Equal("there", o.Out);
    }

    [Theory]
    [InlineData]
    [InlineData("turn", "a.pdf")]
    [InlineData("merge", "a.pdf")]
    [InlineData("split")]
    [InlineData("split", "a.pdf", "b.pdf")]
    [InlineData("split", "a.pdf", "--pages")]
    [InlineData("split", "a.pdf", "--pages", "")]
    [InlineData("extract", "a.pdf")]
    [InlineData("rotate", "a.pdf")]
    [InlineData("rotate", "a.pdf", "--rotate", "45")]
    [InlineData("split", "a.pdf", "--rotate", "90")]
    [InlineData("merge", "a.pdf", "b.pdf", "--pages", "1")]
    [InlineData("split", "a.pdf", "--out", "file.pdf")]
    [InlineData("split", "a.pdf", "--out", "--pages", "1")]
    [InlineData("split", "a.pdf", "--force")]
    public async Task Wrong_arguments_end_with_2_and_say_why(params string[] args)
    {
        var (code, text) = await Run(args);
        Assert.Equal(2, code);
        Assert.StartsWith("error: ", text);
        Assert.Contains("usage:", text);
    }

    [Fact]
    public async Task Each_pdf_command_writes_the_files_it_names()
    {
        var a = Pdf("a.pdf", 3, 200);
        var b = Pdf("b.pdf", 2, 300);
        var outDir = Path.Combine(dir, "out");

        var (code, text) = await Run("merge", b, a, "--out", outDir);
        Assert.True(code == 0, text);
        Assert.Equal([301, 302, 201, 202, 203], Widths(Assert.Single(Directory.GetFiles(outDir))));

        (code, text) = await Run("extract", a, "--pages", "3,1", "--out", Path.Combine(dir, "x"));
        Assert.True(code == 0, text);
        Assert.Equal([203, 201], Widths(Assert.Single(Directory.GetFiles(Path.Combine(dir, "x")))));

        (code, text) = await Run("split", a, "--out", Path.Combine(dir, "each"));
        Assert.True(code == 0, text);
        Assert.Equal(3, Directory.GetFiles(Path.Combine(dir, "each")).Length);

        (code, text) = await Run("split", a, "--pages", "1-2,3", "--out", Path.Combine(dir, "parts"));
        Assert.True(code == 0, text);
        Assert.Contains("a_p1-2.pdf", text);
        Assert.Contains("a_p3.pdf", text);

        (code, text) = await Run("rotate", a, "--rotate", "-90", "--pages", "2", "--out", Path.Combine(dir, "turned"));
        Assert.True(code == 0, text);
        Assert.Equal([0, 270, 0], Turns(Assert.Single(Directory.GetFiles(Path.Combine(dir, "turned")))));
    }

    [Fact]
    public async Task A_missing_file_or_a_non_pdf_ends_with_1()
    {
        var (code, text) = await Run("split", Path.Combine(dir, "missing.pdf"));
        Assert.Equal(1, code);
        Assert.StartsWith("error: ", text);

        var png = await Samples.Get("png");
        (code, text) = await Run("split", png);
        Assert.Equal(1, code);
        Assert.Contains("not a PDF", text);

        (code, text) = await Run("extract", Pdf("a.pdf", 1), "--pages", "5");
        Assert.Equal(1, code);
        Assert.StartsWith("fail: ", text);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("pdf", "--help")]
    [InlineData("pdf", "rotate", "-h")]
    public void The_program_itself_shows_the_pdf_commands_in_its_help(params string[] args)
    {
        var (code, text) = Ddcv(args);
        Assert.Equal(0, code);
        foreach (var word in new[] { "pdf merge", "pdf split", "pdf extract", "pdf rotate", "--pages", "--rotate", "--out" })
            Assert.Contains(word, text);
    }

    [Fact]
    public void The_program_still_converts_files_and_runs_pdf_commands()
    {
        var src = Pdf("a.pdf", 2);
        var (code, text) = Ddcv(src);
        Assert.Equal(0, code);
        Assert.Contains("format: pdf", text);

        (code, text) = Ddcv("pdf", "rotate", src, "--rotate", "180");
        Assert.True(code == 0, text);
        Assert.Equal(2, Directory.GetFiles(dir, "*.pdf").Length);

        (code, _) = Ddcv();
        Assert.Equal(2, code);
    }

    /// <summary>Runs the built ddcv.exe as a person would.</summary>
    static (int Code, string Text) Ddcv(params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ddcv.exe"))
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        var text = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, text);
    }

    // ---------- texts, pinned library, version ----------

    [Fact]
    public void Every_text_exists_in_both_languages()
    {
        foreach (var resources in new[] { ("DdoddoConvert.App", "Strings"), ("DdoddoConvert.Core", "CoreStrings") })
        {
            string[] Names(string file) => System.Text.RegularExpressions.Regex
                .Matches(File.ReadAllText(Path.Combine(ProjectRoot(), "src", resources.Item1, "Resources", file)), "<data name=\"([^\"]+)\"")
                .Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();
            var korean = Names(resources.Item2 + ".resx");
            Assert.Equal(korean, Names(resources.Item2 + ".en.resx"));
            Assert.Equal(korean.Distinct(), korean);
        }
    }

    [Fact]
    public void PdfSharp_stays_on_the_last_MIT_version() =>
        Assert.Contains("<PackageReference Include=\"PDFsharp\" Version=\"[6.2.4]\" />",
            File.ReadAllText(Path.Combine(ProjectRoot(), "src", "DdoddoConvert.Core", "DdoddoConvert.Core.csproj")));

    [Fact]
    public void Version_is_1_6_1() =>
        Assert.Contains("<Version>1.6.1</Version>", File.ReadAllText(Path.Combine(ProjectRoot(), "Directory.Build.props")));

    static string ProjectRoot([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));

    /// <summary>Progress that is told at once, on the reporting thread.</summary>
    sealed class Now(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
