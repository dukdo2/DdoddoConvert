using ImageMagick;

namespace DdoddoConvert.Core.Engines;

/// <summary>All image conversions, through Magick.NET (bundled, works on every PC).</summary>
public sealed class ImageEngine : IEngine
{
    public bool IsAvailable => true;

    /// <summary>Size and quality for the next conversions (set by the window before a batch).</summary>
    public ImageOptions Options { get; set; } = ImageOptions.Default;

    public bool CanConvert(FileFormat from, FileFormat to) =>
        from.Category == Category.Image && FormatCatalog.ImageOut.Contains(to.Id) && (from != to || Options.Active);

    internal static MagickFormat ToMagick(FileFormat f) => f.Id switch
    {
        "png" => MagickFormat.Png,
        "jpg" => MagickFormat.Jpeg,
        "webp" => MagickFormat.WebP,
        "bmp" => MagickFormat.Bmp,
        "gif" => MagickFormat.Gif,
        "tiff" => MagickFormat.Tiff,
        "ico" => MagickFormat.Ico,
        "avif" => MagickFormat.Avif,
        "heic" => MagickFormat.Heic,
        _ => throw new ArgumentException(f.Id),
    };

    static bool KeepsAnimation(FileFormat to) => to.Id is "gif" or "webp";
    static bool KeepsAlpha(FileFormat to) => to.Id is not ("jpg" or "bmp");

    public Task<IReadOnlyList<string>?> ConvertAsync(string input, FileFormat from, string output, FileFormat to, IProgress<double>? progress, CancellationToken ct) =>
        Task.Run(() =>
        {
            var options = Options;   // the same for the whole file even if changed meanwhile
            ct.ThrowIfCancellationRequested();
            if (options.RemoveBackground && !KeepsAlpha(to))
                throw new ConversionException($"배경을 지우려면 투명을 지원하는 형식(PNG, WEBP, GIF, TIFF 등)으로 바꿔야 합니다. {to.Name}은(는) 투명을 담지 못합니다.");
            var read = new MagickReadSettings { Format = ToMagick(from) };
            using var frames = new MagickImageCollection();
            try { frames.Read(input, read); }
            catch (MagickException ex) { throw new ConversionException("이미지를 읽지 못했습니다. 파일이 손상되었을 수 있습니다.", ex); }
            if (frames.Count == 0) throw new ConversionException("이미지에 그림이 없습니다.");
            progress?.Report(0.3);
            ct.ThrowIfCancellationRequested();

            // With the background removed only the first frame is kept: the mask is made for one picture at a time.
            if (frames.Count > 1 && KeepsAnimation(to) && from.Id is "gif" or "webp" && !options.RemoveBackground)
            {
                frames.Coalesce();
                if (options.MaxSide is int max)
                    foreach (var f in frames) Shrink(f, max);
                foreach (var f in frames) { Prepare(f, to, options); if (options.StripMetadata) StripInfo(f); }
                if (to.Id == "gif") frames.Optimize();
                frames.Write(output, ToMagick(to));
            }
            else
            {
                // Icons hold several sizes: use the largest. Other multi-frame files: the first frame.
                var src = from.Id == "ico" ? frames.MaxBy(f => f.Width * f.Height)! : frames[0];
                using var img = src.Clone();
                img.AutoOrient();   // the rotation is applied to the pixels first, so removing the Exif orientation changes nothing
                if (options.StripMetadata) StripInfo(img);
                if (options.MaxSide is int max) Shrink(img, max);
                if (options.RemoveBackground)
                {
                    if (img.ColorSpace == ColorSpace.CMYK) img.TransformColorSpace(ColorProfiles.SRGB);
                    progress?.Report(0.4);
                    BackgroundRemover.Remove(img, ct);
                    ct.ThrowIfCancellationRequested();
                }
                Prepare(img, to, options);
                if (to.Id == "ico") WriteIcon(img, output);
                else img.Write(output, ToMagick(to));
            }
            progress?.Report(1);
            return (IReadOnlyList<string>?)null;
        }, ct);

    /// <summary>Removes Exif (camera, date, GPS location), XMP and other hidden data; the colours are kept by converting to sRGB first.</summary>
    internal static void StripInfo(IMagickImage<byte> img)
    {
        var profile = img.GetColorProfile();
        bool isSrgb = profile?.Description?.StartsWith("sRGB", StringComparison.OrdinalIgnoreCase) == true;
        if (profile is not null && !isSrgb && img.ColorSpace != ColorSpace.CMYK)
            img.TransformColorSpace(profile, ColorProfiles.SRGB);
        img.Strip();
    }

    /// <summary>Makes the longest side at most <paramref name="max"/> pixels; smaller pictures stay as they are.</summary>
    static void Shrink(IMagickImage<byte> img, int max)
    {
        if (max <= 0 || Math.Max(img.Width, img.Height) <= max) return;
        img.Resize(new MagickGeometry((uint)max, (uint)max) { IgnoreAspectRatio = false });
    }

    static void Prepare(IMagickImage<byte> img, FileFormat to, ImageOptions options)
    {
        if (img.ColorSpace == ColorSpace.CMYK && to.Id != "tiff" && to.Id != "jpg")
            img.TransformColorSpace(ColorProfiles.SRGB);
        if (!KeepsAlpha(to) && img.HasAlpha)
        {
            img.BackgroundColor = MagickColors.White;
            img.Alpha(AlphaAction.Remove);
            img.HasAlpha = false;
        }
        switch (to.Id)
        {
            case "jpg": img.Quality = (uint)(options.Quality ?? 92); break;
            case "webp": img.Quality = (uint)(options.Quality ?? 90); break;
            case "avif": img.Quality = (uint)(options.Quality is int q ? Math.Max(30, q - 10) : 80); break;   // AVIF looks the same at a lower number
            case "tiff": img.Settings.Compression = CompressionMethod.LZW; break;
        }
    }

    static void WriteIcon(IMagickImage<byte> img, string output)
    {
        // Square transparent canvas first, so the small sizes are not squashed.
        uint side = Math.Max(img.Width, img.Height);
        if (side > 256)
        {
            img.Resize(new MagickGeometry(256, 256) { IgnoreAspectRatio = false });
            side = Math.Max(img.Width, img.Height);
        }
        img.BackgroundColor = MagickColors.Transparent;
        img.Extent(side, side, Gravity.Center);
        var sizes = new uint[] { 256, 128, 64, 48, 32, 16 }.Where(s => s <= side).Select(s => s.ToString());
        var list = string.Join(",", sizes);
        if (list.Length == 0) list = side.ToString();
        img.Settings.SetDefine(MagickFormat.Icon, "auto-resize", list);
        img.Write(output, MagickFormat.Ico);
    }

    public Task VerifyAsync(string output, FileFormat to, CancellationToken ct) => Task.Run(() =>
    {
        try
        {
            using var img = new MagickImage();
            img.Ping(output, new MagickReadSettings { Format = ToMagick(to) });
            if (img.Width == 0 || img.Height == 0) throw new ConversionException("만든 이미지가 비어 있습니다.");
        }
        catch (MagickException ex) { throw new ConversionException("만든 이미지를 다시 열지 못했습니다.", ex); }
    }, ct);
}
