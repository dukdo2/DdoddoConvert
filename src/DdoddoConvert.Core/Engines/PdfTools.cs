using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace DdoddoConvert.Core.Engines;

/// <summary>Joining PDFs into one, and taking pages out of a PDF (PDFsharp, MIT license). Pages are copied, not redrawn.</summary>
internal static class PdfTools
{
    public static Task MergeAsync(IReadOnlyList<string> inputs, string output, IProgress<double>? progress, CancellationToken ct) => Task.Run(() =>
    {
        using var result = new PdfDocument();
        for (int i = 0; i < inputs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var src = Open(inputs[i]);
            foreach (var page in src.Pages) result.AddPage(page);
            progress?.Report((i + 1.0) / inputs.Count * 0.9);
        }
        Save(result, output);
    }, ct);

    // Paper sizes in points (portrait), keyed by Excel's XlPaperSize number.
    static readonly Dictionary<int, (double W, double H)> Papers = new()
    {
        [9] = (595.28, 841.89),    // A4
        [8] = (841.89, 1190.55),   // A3
        [11] = (419.53, 595.28),   // A5
        [1] = (612, 792),          // Letter
        [5] = (612, 1008),         // Legal
        [3] = (792, 1224),         // Tabloid
        [12] = (728.5, 1031.81),   // B4 (JIS)
        [13] = (515.91, 728.5),    // B5 (JIS)
    };

    /// <summary>
    /// With some printers set as the default, Excel saves a scaled-down sheet (fit to page, or a zoom below 100%)
    /// on a page made bigger by the same amount instead of drawing smaller on the chosen paper.
    /// Such a page has the paper's shape but is larger; it is drawn again on the paper itself,
    /// shrunk evenly (still text and lines, not a picture). Returns true when the file was rewritten.
    /// </summary>
    public static bool ShrinkEnlargedPages(string path, int? excelPaper)
    {
        (double W, double H)? Target(double w, double h)
        {
            // A page that already has a paper's size is left alone.
            foreach (var (pw, ph) in Papers.Values)
                if ((Math.Abs(w - pw) < 4 && Math.Abs(h - ph) < 4) || (Math.Abs(w - ph) < 4 && Math.Abs(h - pw) < 4)) return null;
            // A-series and JIS B-series share a shape: with the sheet's paper known, only that paper is used.
            IEnumerable<(double W, double H)> order = excelPaper is { } p && Papers.TryGetValue(p, out var known)
                ? [known] : Papers.Values;
            foreach (var (pw, ph) in order)
                foreach (var (a, b) in new[] { (pw, ph), (ph, pw) })
                    if (Math.Abs(w / h - a / b) < 0.01 * (a / b) && w > a * 1.03) return (a, b);
            return null;
        }

        List<(double W, double H)?> targets;
        using (var check = PdfReader.Open(path, PdfDocumentOpenMode.Import))
            targets = check.Pages.Cast<PdfPage>().Select(pg =>
                pg.Rotate % 180 == 0 ? Target(pg.MediaBox.Width, pg.MediaBox.Height) : null).ToList();
        if (targets.All(t => t is null)) return false;

        var temp = path + ".tmp.pdf";
        try
        {
            using (var form = PdfSharp.Drawing.XPdfForm.FromFile(path))
            using (var result = new PdfDocument())
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    form.PageNumber = i + 1;
                    var page = result.AddPage();
                    var (w, h) = targets[i] ?? (form.PointWidth, form.PointHeight);
                    page.Width = PdfSharp.Drawing.XUnit.FromPoint(w);
                    page.Height = PdfSharp.Drawing.XUnit.FromPoint(h);
                    using var gfx = PdfSharp.Drawing.XGraphics.FromPdfPage(page);
                    gfx.DrawImage(form, 0, 0, w, h);
                }
                result.Save(temp);
            }
            File.Move(temp, path, overwrite: true);
            return true;
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
    }

    /// <summary>Writes the given pages (1-based, in that order) to one new PDF.</summary>
    public static Task ExtractAsync(string input, IReadOnlyList<int> pages, string output, CancellationToken ct) => Task.Run(() =>
    {
        using var src = Open(input);
        using var result = new PdfDocument();
        foreach (var n in pages)
        {
            ct.ThrowIfCancellationRequested();
            result.AddPage(src.Pages[n - 1]);
        }
        Save(result, output);
    }, ct);

    /// <summary>Writes each page to its own PDF; returns the files written.</summary>
    public static Task<List<string>> SplitAsync(string input, Func<int, int, string> pathFor, IProgress<double>? progress, CancellationToken ct) => Task.Run(() =>
    {
        using var src = Open(input);
        int count = src.PageCount;
        var written = new List<string>();
        try
        {
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                using var one = new PdfDocument();
                one.AddPage(src.Pages[i]);
                var path = pathFor(i + 1, count);
                Save(one, path);
                written.Add(path);
                progress?.Report((i + 1.0) / count);
            }
        }
        catch
        {
            foreach (var w in written) { try { File.Delete(w); } catch (IOException) { } }
            throw;
        }
        return written;
    }, ct);

    /// <summary>90, 180 or 270 degrees clockwise; -90 (a quarter turn the other way) is 270. Null for any other angle.</summary>
    public static int? NormalizeRotation(int degrees) => degrees switch { 90 or 180 or 270 => degrees, -90 => 270, _ => null };

    /// <summary>
    /// Turns pages clockwise and writes a new PDF. <paramref name="pagesSpec"/> like "1-3, 5" turns only those
    /// pages (each once, however often it is named); null or blank turns every page.
    /// </summary>
    public static Task RotateAsync(string inputPath, string outputPath, int degrees, string? pagesSpec, CancellationToken ct) => Task.Run(() =>
    {
        int turn = NormalizeRotation(degrees) ?? throw new ConversionException(Loc.Get("pdf.badAngle", degrees));
        using var doc = OpenToChange(inputPath);
        IEnumerable<int> pages = Enumerable.Range(1, doc.PageCount);
        if (!string.IsNullOrWhiteSpace(pagesSpec))
            pages = ParsePages(pagesSpec, doc.PageCount, out var error)?.Distinct() ?? throw new ConversionException(error!);
        foreach (var n in pages)
        {
            ct.ThrowIfCancellationRequested();
            var page = doc.Pages[n - 1];
            page.Rotate = ((page.Rotate + turn) % 360 + 360) % 360;
        }
        Save(doc, outputPath);
    }, ct);

    /// <summary>
    /// The whole document, so bookmarks, links and form fields stay. A file that only allows reading
    /// (owner password) is copied page by page instead, the way joining and splitting read it.
    /// </summary>
    static PdfDocument OpenToChange(string path)
    {
        try
        {
            return PdfReader.Open(path, PdfDocumentOpenMode.Modify);
        }
        catch (Exception ex) when (ex is PdfReaderException or InvalidOperationException or NotImplementedException or NotSupportedException or FormatException or ArgumentException)
        {
            using var src = Open(path);
            var copy = new PdfDocument();
            foreach (var page in src.Pages) copy.AddPage(page);
            return copy;
        }
    }

    /// <summary>
    /// Writes one PDF for each comma-separated part of <paramref name="rangesSpec"/> ("1-3, 4-6, 7" makes
    /// "name_p1-3.pdf", "name_p4-6.pdf", "name_p7.pdf"); returns the files written. Every part is checked first.
    /// </summary>
    public static Task<List<string>> SplitRangesAsync(string inputPath, string outputDir, string rangesSpec, CancellationToken ct,
        IProgress<double>? progress = null) => Task.Run(() =>
    {
        using var src = Open(inputPath);
        var ranges = ParseRanges(rangesSpec, src.PageCount, out var error) ?? throw new ConversionException(error!);
        Directory.CreateDirectory(outputDir);
        var name = Path.GetFileNameWithoutExtension(inputPath);
        var written = new List<string>();
        try
        {
            foreach (var (from, to) in ranges)
            {
                ct.ThrowIfCancellationRequested();
                using var part = new PdfDocument();
                int step = from <= to ? 1 : -1;
                for (int n = from; n != to + step; n += step) part.AddPage(src.Pages[n - 1]);
                var path = Converter.UniquePath(outputDir, $"{name}_p{RangeLabel(from, to)}", ".pdf");
                if (path.Length > Converter.MaxShortPath) throw new ConversionException(Converter.LongPathMessage);
                Save(part, path);
                written.Add(path);
                progress?.Report((double)written.Count / ranges.Count);
            }
        }
        catch
        {
            foreach (var w in written) { try { File.Delete(w); } catch (IOException) { } }
            throw;
        }
        return written;
    }, ct);

    static string RangeLabel(int from, int to) => from == to ? $"{from}" : $"{from}-{to}";

    public static int PageCount(string input)
    {
        using var doc = Open(input);
        return doc.PageCount;
    }

    static PdfDocument Open(string path)
    {
        try
        {
            return PdfReader.Open(path, PdfDocumentOpenMode.Import);
        }
        catch (PdfReaderException ex) when (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            throw new ConversionException(Loc.Get("pdf.passwordMerge", Path.GetFileName(path)), ex);
        }
        catch (Exception ex) when (ex is PdfReaderException or InvalidOperationException or NotImplementedException or NotSupportedException or FormatException or ArgumentException)
        {
            throw new ConversionException(Loc.Get("pdf.readFail", Path.GetFileName(path)), ex);
        }
    }

    static void Save(PdfDocument doc, string path)
    {
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        doc.Save(fs, false);
    }

    /// <summary>
    /// Reads a page list such as "1-3, 5, 8-6" (pages 1 to <paramref name="count"/>).
    /// Returns null and a message for the person when it cannot be used.
    /// </summary>
    public static List<int>? ParsePages(string text, int count, out string? error)
    {
        error = null;
        var pages = new List<int>();
        var parts = text.Replace('~', '-').Replace('–', '-').Split([',', ' ', '，'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) { error = Loc.Get("pdf.pagesRequired"); return null; }
        foreach (var part in parts)
        {
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2 || ends.Any(e => !int.TryParse(e, out _)))
            {
                error = Loc.Get("pdf.badPage", part);
                return null;
            }
            int a = int.Parse(ends[0]), b = ends.Length == 2 ? int.Parse(ends[1]) : a;
            if (a < 1 || b < 1 || a > count || b > count)
            {
                error = Loc.Get("pdf.pageRange", count, part);
                return null;
            }
            int step = a <= b ? 1 : -1;
            for (int n = a; n != b + step; n += step) pages.Add(n);
        }
        if (pages.Count > 10000) { error = Loc.Get("pdf.tooManyPages"); return null; }
        return pages;
    }

    /// <summary>
    /// Reads "1-3, 4-6, 7" as separate parts (only commas separate parts). Returns null and a message
    /// for the person when a part is empty, unreadable or outside 1 to <paramref name="count"/>.
    /// </summary>
    public static List<(int From, int To)>? ParseRanges(string text, int count, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(text)) { error = Loc.Get("pdf.rangesRequired"); return null; }
        var ranges = new List<(int From, int To)>();
        long total = 0;
        foreach (var part in text.Replace('~', '-').Replace('–', '-').Replace('，', ',').Split(',', StringSplitOptions.TrimEntries))
        {
            if (part.Length == 0) { error = Loc.Get("pdf.emptyRange"); return null; }
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2 || ends.Any(e => !int.TryParse(e, out _)))
            {
                error = Loc.Get("pdf.badRange", part);
                return null;
            }
            int a = int.Parse(ends[0]), b = ends.Length == 2 ? int.Parse(ends[1]) : a;
            if (a < 1 || b < 1 || a > count || b > count)
            {
                error = Loc.Get("pdf.pageRange", count, part);
                return null;
            }
            ranges.Add((a, b));
            total += Math.Abs(a - b) + 1;
            if (total > 10000) { error = Loc.Get("pdf.tooManyPages"); return null; }
        }
        return ranges;
    }
}
