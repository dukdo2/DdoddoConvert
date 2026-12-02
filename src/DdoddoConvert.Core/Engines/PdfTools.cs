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
