using ImageMagick;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace DdoddoConvert.Core.Engines;

/// <summary>
/// Between images and documents.
/// Document to image: each page becomes one picture. PDF pages are drawn by the PDF renderer built
/// into Windows; Word/Excel/PowerPoint files are first saved as a temporary PDF through Office.
/// Image to document: PDF through Magick.NET (one page, fitted to A4 width), DOCX through Word.
/// </summary>
public sealed class DocImageEngine(OfficeEngine office, ImageEngine image, HwpEngine? hwp = null) : IEngine
{
    internal static readonly string[] DocToImage = ["jpg", "png"];
    internal static readonly string[] ImageToDoc = ["pdf", "docx"];

    public bool IsAvailable => true;

    public bool CanConvert(FileFormat from, FileFormat to)
    {
        if (from.Category == Category.Document && to.Category == Category.Image)
            return DocToImage.Contains(to.Id) && (from.Id == "pdf" || OfficeEngine.Has(from.Family) ||
                (from.Family == DocFamily.Hangul && hwp is not null && OfficeEngine.Has(DocFamily.Word)));
        if (from.Category == Category.Image && to.Category == Category.Document)
            return to.Id == "pdf" || (to.Id == "docx" && OfficeEngine.Has(DocFamily.Word));
        return false;
    }

    public Task<IReadOnlyList<string>?> ConvertAsync(string input, FileFormat from, string output, FileFormat to, IProgress<double>? progress, CancellationToken ct) =>
        from.Category == Category.Document ? DocumentToImages(input, from, output, to, progress, ct) : ImageToDocument(input, from, output, to, progress, ct);

    // ---------- document -> images ----------

    async Task<IReadOnlyList<string>?> DocumentToImages(string input, FileFormat from, string output, FileFormat to, IProgress<double>? progress, CancellationToken ct)
    {
        string? tempDir = null;
        try
        {
            string pdfPath = Path.GetFullPath(input);
            if (from.Id != "pdf")
            {
                tempDir = Path.Combine(Path.GetTempPath(), "DdoddoConvert-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                pdfPath = Path.Combine(tempDir, "doc.pdf");
                if (from.Family == DocFamily.Hangul && hwp is not null)
                    await hwp.ConvertAsync(input, from, pdfPath, FormatCatalog.Get("pdf"), new Progress<double>(p => progress?.Report(p * 0.4)), ct);
                else
                    await office.ConvertDocAsync(input, from, pdfPath, FormatCatalog.Get("pdf"),
                        new Progress<double>(p => progress?.Report(p * 0.4)), ct);
            }

            PdfDocument pdf;
            try { pdf = await PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(pdfPath)); }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x8007052B))   // wrong password
            { throw new ConversionException(Loc.Get("pdf.password"), ex); }
            catch (Exception ex) { throw new ConversionException(Loc.Get("pdf.openFail"), ex); }
            if (pdf.IsPasswordProtected) throw new ConversionException(Loc.Get("pdf.password"));
            uint count = pdf.PageCount;
            if (count == 0) throw new ConversionException(Loc.Get("doc.noPages"));

            var outputs = PagePaths(output, (int)count);
            var written = new List<string>();
            try
            {
                for (uint i = 0; i < count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    using var page = pdf.GetPage(i);
                    using var stream = new InMemoryRandomAccessStream();
                    written.Add(outputs[(int)i]);   // listed first so that a half-written file is removed on failure too
                    // 2x the page size in DIPs (96 dpi) = about 192 dpi: sharp text, sensible size.
                    var opts = new PdfPageRenderOptions
                    {
                        DestinationWidth = (uint)Math.Max(1, Math.Round(page.Size.Width * 2)),
                        BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255),
                    };
                    await page.RenderToStreamAsync(stream, opts);
                    stream.Seek(0);
                    using var rendered = stream.AsStreamForRead();
                    if (to.Id == "png")
                    {
                        // The renderer already produced a PNG: store it as it is (no decode and encode again).
                        using var file = new FileStream(outputs[(int)i], FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                        await rendered.CopyToAsync(file, ct);
                    }
                    else
                    {
                        using var img = new MagickImage(rendered, MagickFormat.Png);
                        img.BackgroundColor = MagickColors.White;
                        img.Alpha(AlphaAction.Remove);
                        img.Quality = 92;
                        img.Write(outputs[(int)i], MagickFormat.Jpeg);
                    }
                    progress?.Report(0.4 + 0.6 * (i + 1) / count);
                }
            }
            catch
            {
                foreach (var w in written) try { File.Delete(w); } catch (IOException) { }
                throw;
            }
            return written;
        }
        finally
        {
            if (tempDir is not null) try { Directory.Delete(tempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>One page: the planned name. Several: "name-1.jpg", "name-2.jpg"... each free of clashes.</summary>
    internal static List<string> PagePaths(string output, int pages)
    {
        if (pages == 1) return [output];
        var dir = Path.GetDirectoryName(output)!;
        var name = Path.GetFileNameWithoutExtension(output);
        var ext = Path.GetExtension(output);
        var list = new List<string>();
        for (int i = 1; i <= pages; i++)
        {
            var p = Converter.UniquePath(dir, $"{name}-{i}", ext);
            list.Add(p);
        }
        return list;
    }

    // ---------- image -> document ----------

    async Task<IReadOnlyList<string>?> ImageToDocument(string input, FileFormat from, string output, FileFormat to, IProgress<double>? progress, CancellationToken ct)
    {
        // To PDF the picture goes straight into the PDF writer (same page size, photo rotation and transparency
        // handling as several pictures in one PDF), with no temporary PNG. Word needs a file, so it keeps one.
        if (to.Id == "pdf")
        {
            try { await ImagePdf.CombineAsync([(input, from)], output, null, ct); }
            catch { try { File.Delete(output); } catch (IOException) { } catch (UnauthorizedAccessException) { } throw; }
            progress?.Report(1);
            return null;
        }

        // A clean PNG first: handles HEIC/AVIF/WEBP/ICO and photo rotation the same way as image conversions.
        var tempDir = Path.Combine(Path.GetTempPath(), "DdoddoConvert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var png = Path.Combine(tempDir, "page.png");
            if (from.Id == "png") File.Copy(input, png);
            else await image.ConvertAsync(input, from, png, FormatCatalog.Get("png"), null, ct);
            progress?.Report(0.4);

            if (to.Id == "pdf")
            {
                await Task.Run(() =>
                {
                    using var img = new MagickImage(png);
                    // Fit the picture to the width of an A4 page (8.27 in) without scaling pixels.
                    double dpi = Math.Max(72, img.Width / 8.27);
                    img.Density = new Density(dpi, dpi, DensityUnit.PixelsPerInch);
                    if (img.HasAlpha)
                    {
                        img.BackgroundColor = MagickColors.White;
                        img.Alpha(AlphaAction.Remove);
                    }
                    img.Settings.Compression = CompressionMethod.Zip;
                    img.Write(output, MagickFormat.Pdf);
                }, ct);
            }
            else
            {
                await office.ImageToDocxAsync(png, output, ct);
            }
            progress?.Report(1);
            return null;
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public Task VerifyAsync(string output, FileFormat to, CancellationToken ct) =>
        to.Category == Category.Image ? image.VerifyAsync(output, to, ct) : office.VerifyAsync(output, to, ct);
}
