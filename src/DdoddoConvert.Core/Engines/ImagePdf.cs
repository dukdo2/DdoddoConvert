using System.Globalization;
using System.IO.Compression;
using System.Text;
using ImageMagick;
using Windows.Data.Pdf;
using Windows.Storage;

namespace DdoddoConvert.Core.Engines;

/// <summary>
/// Several pictures in one PDF, one picture per page. Pictures are read one at a time and written
/// straight into the file, so a hundred photos do not need a hundred photos' worth of memory.
/// Photos go in as JPEG; drawings and screenshots go in without loss (Flate).
/// </summary>
internal static class ImagePdf
{
    public static Task CombineAsync(IReadOnlyList<(string Path, FileFormat Format)> pictures, string output, IProgress<double>? progress, CancellationToken ct) =>
        Task.Run(() =>
        {
            using var pdf = new Writer(output);
            for (int i = 0; i < pictures.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (path, format) = pictures[i];
                try { AddPage(pdf, path, format); }
                catch (MagickException ex)
                {
                    throw new ConversionException(Loc.Get("pdfimg.readFail", System.IO.Path.GetFileName(path)), ex);
                }
                progress?.Report((i + 1.0) / pictures.Count);
            }
            pdf.Finish();
        }, ct);

    static bool IsPhoto(FileFormat f) => f.Id is "jpg" or "heic" or "avif" or "webp";

    static void AddPage(Writer pdf, string path, FileFormat format)
    {
        // Only the first frame is needed (icons: the largest size), so the others are never read into memory.
        using var frames = new MagickImageCollection();
        using var single = new MagickImage();
        IMagickImage<byte> img;
        if (format.Id == "ico")
        {
            frames.Read(path, new MagickReadSettings { Format = ImageEngine.ToMagick(format) });
            if (frames.Count == 0) throw new ConversionException(Loc.Get("pdfimg.noFrames", System.IO.Path.GetFileName(path)));
            img = frames.MaxBy(f => f.Width * f.Height)!;
        }
        else
        {
            single.Read(path, new MagickReadSettings { Format = ImageEngine.ToMagick(format), FrameIndex = 0, FrameCount = 1 });
            if (single.Width == 0 || single.Height == 0) throw new ConversionException(Loc.Get("pdfimg.noFrames", System.IO.Path.GetFileName(path)));
            img = single;
        }
        img.AutoOrient();
        if (img.ColorSpace == ColorSpace.CMYK) img.TransformColorSpace(ColorProfiles.SRGB);
        if (img.HasAlpha)
        {
            img.BackgroundColor = MagickColors.White;
            img.Alpha(AlphaAction.Remove);
            img.HasAlpha = false;
        }
        img.ColorType = ColorType.TrueColor;
        int w = (int)img.Width, h = (int)img.Height;

        if (IsPhoto(format))
        {
            img.Quality = 92;
            var jpeg = img.ToByteArray(MagickFormat.Jpeg);
            pdf.AddImagePage(w, h, jpeg, "/DCTDecode", JpegComponents(jpeg) == 1 ? "/DeviceGray" : "/DeviceRGB");
        }
        else
        {
            using var pixels = img.GetPixels();
            var rgb = pixels.ToByteArray(PixelMapping.RGB) ?? throw new ConversionException(Loc.Get("img.readFail2"));
            using var packed = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(rgb);
            // Written from the stream's own buffer: no second copy of the compressed picture.
            var data = packed.TryGetBuffer(out var seg) ? seg.AsSpan() : packed.ToArray();
            pdf.AddImagePage(w, h, data, "/FlateDecode", "/DeviceRGB");
        }
    }

    /// <summary>Number of colour channels in a JPEG (from its frame header).</summary>
    static int JpegComponents(byte[] j)
    {
        for (int i = 2; i + 9 < j.Length;)
        {
            if (j[i] != 0xFF) { i++; continue; }
            byte m = j[i + 1];
            if (m is >= 0xC0 and <= 0xCF && m is not (0xC4 or 0xC8 or 0xCC)) return j[i + 9];
            int len = (j[i + 2] << 8) | j[i + 3];
            i += 2 + len;
        }
        return 3;
    }

    /// <summary>The PDF opens and has one page per picture (read with the PDF reader built into Windows).</summary>
    public static async Task VerifyAsync(string output, int pages)
    {
        uint count;
        try
        {
            var doc = await PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(Path.GetFullPath(output)));
            count = doc.PageCount;
        }
        catch (Exception ex) { throw new ConversionException(Loc.Get("pdf.reopenFail"), ex); }
        if (count != pages) throw new ConversionException(Loc.Get("pdfimg.pageMismatch", count, pages));
    }

    /// <summary>A minimal PDF 1.4 writer: catalog, page tree, and per page a picture drawn over the whole page.</summary>
    sealed class Writer : IDisposable
    {
        readonly FileStream fs;
        readonly List<long> offsets = [0, 0, 0];       // object numbers start at 1; 1 = catalog, 2 = pages
        readonly List<int> pageObjects = [];

        public Writer(string path)
        {
            fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
            Raw("%PDF-1.4\n%âãÏÓ\n");
        }

        void Raw(string s) => fs.Write(Encoding.Latin1.GetBytes(s));

        int Begin()
        {
            offsets.Add(fs.Position);
            int n = offsets.Count - 1;
            Raw($"{n} 0 obj\n");
            return n;
        }

        void Begin(int n)
        {
            offsets[n] = fs.Position;
            Raw($"{n} 0 obj\n");
        }

        void Stream(string dict, ReadOnlySpan<byte> data)
        {
            Raw($"<< {dict} /Length {data.Length} >>\nstream\n");
            fs.Write(data);
            Raw("\nendstream\nendobj\n");
        }

        public void AddImagePage(int w, int h, ReadOnlySpan<byte> data, string filter, string colorSpace)
        {
            // Same page size as a single picture saved as PDF: the picture fits an A4 width (8.27 in).
            double dpi = Math.Max(72, w / 8.27);
            string pw = Num(w * 72 / dpi), ph = Num(h * 72 / dpi);

            int image = Begin();
            Stream($"/Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace {colorSpace} /BitsPerComponent 8 /Filter {filter}", data);
            int content = Begin();
            Stream("", Encoding.ASCII.GetBytes($"q {pw} 0 0 {ph} 0 0 cm /Im0 Do Q"));
            int page = Begin();
            Raw($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pw} {ph}] /Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>\nendobj\n");
            pageObjects.Add(page);
        }

        public void Finish()
        {
            Begin(2);
            Raw($"<< /Type /Pages /Count {pageObjects.Count} /Kids [{string.Join(" ", pageObjects.Select(p => $"{p} 0 R"))}] >>\nendobj\n");
            Begin(1);
            Raw("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            long xref = fs.Position;
            var sb = new StringBuilder();
            sb.Append($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
            for (int i = 1; i < offsets.Count; i++) sb.Append($"{offsets[i]:D10} 00000 n \n");
            sb.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            Raw(sb.ToString());
            fs.Flush(true);
        }

        static string Num(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        public void Dispose() => fs.Dispose();
    }
}
