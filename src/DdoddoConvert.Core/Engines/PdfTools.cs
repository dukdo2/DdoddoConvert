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
            throw new ConversionException($"암호가 걸린 PDF는 합치거나 나눌 수 없습니다. ({Path.GetFileName(path)})", ex);
        }
        catch (Exception ex) when (ex is PdfReaderException or InvalidOperationException or NotImplementedException or NotSupportedException or FormatException or ArgumentException)
        {
            throw new ConversionException($"PDF를 읽지 못했습니다. 파일이 손상되었거나 지원하지 않는 방식입니다. ({Path.GetFileName(path)})", ex);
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
        if (parts.Length == 0) { error = "뽑을 쪽 번호를 적어 주세요. 예: 1-3, 5"; return null; }
        foreach (var part in parts)
        {
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2 || ends.Any(e => !int.TryParse(e, out _)))
            {
                error = $"'{part}'을(를) 쪽 번호로 읽지 못했습니다. 예: 1-3, 5";
                return null;
            }
            int a = int.Parse(ends[0]), b = ends.Length == 2 ? int.Parse(ends[1]) : a;
            if (a < 1 || b < 1 || a > count || b > count)
            {
                error = $"이 PDF는 {count}쪽까지 있습니다. ('{part}')";
                return null;
            }
            int step = a <= b ? 1 : -1;
            for (int n = a; n != b + step; n += step) pages.Add(n);
        }
        if (pages.Count > 10000) { error = "쪽이 너무 많습니다."; return null; }
        return pages;
    }
}
