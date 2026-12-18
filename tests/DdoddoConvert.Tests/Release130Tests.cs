using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;
using ImageMagick;

namespace DdoddoConvert.Tests;

/// <summary>1.3.0: open the output folder, presets, picture size and quality presets.</summary>
public class Release130Tests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "Ddoddo130-" + Guid.NewGuid().ToString("N"));

    public Release130Tests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    async Task<string> Photo(int w, int h, string name = "p.png")
    {
        var path = Path.Combine(dir, name);
        using var img = new MagickImage("plasma:fractal", (uint)w, (uint)h);
        await img.WriteAsync(path, MagickFormat.Png);
        return path;
    }

    [Fact]
    public void OpenOutputFolder_defaults_off_and_survives_save_and_load()
    {
        Assert.False(new AppSettings().OpenOutputFolder);
        var file = Path.Combine(dir, "s.json");
        new AppSettings { OpenOutputFolder = true }.Save(file);
        Assert.True(AppSettings.Load(file).OpenOutputFolder);
        File.WriteAllText(file, """{ "ImageQuality": "normal" }""");
        Assert.False(AppSettings.Load(file).OpenOutputFolder);
    }

    [Fact]
    public void Presets_can_be_saved_replaced_loaded_and_deleted()
    {
        var file = Path.Combine(dir, "s.json");
        var s = new AppSettings { ImageMaxSide = 1280, ImageQuality = "normal", StripMetadata = true, VideoSize = "720" };
        s.SavePreset("내 사진", "jpg");
        s.ImageMaxSide = 800;
        s.SavePreset("  내 사진 ", "webp");          // same name: replaced
        s.SavePreset("다른", null);
        Assert.Equal(2, s.Presets.Count);
        s.Save(file);

        var back = AppSettings.Load(file);
        Assert.Equal(2, back.Presets.Count);
        var p = back.Presets.Single(x => x.Name == "내 사진");
        Assert.Equal("webp", p.Target);
        Assert.Equal(800, p.ImageMaxSide);

        var fresh = new AppSettings();
        p.ApplyTo(fresh);
        Assert.Equal(800, fresh.ImageMaxSide);
        Assert.Equal("normal", fresh.ImageQuality);
        Assert.True(fresh.StripMetadata);
        Assert.Equal("720", fresh.VideoSize);

        Assert.True(back.DeletePreset("내 사진"));
        Assert.False(back.DeletePreset("내 사진"));
        Assert.Single(back.Presets);
        Assert.Throws<ArgumentException>(() => back.SavePreset("  ", null));
    }

    [Fact]
    public void Built_in_presets_are_ready_to_apply()
    {
        Assert.True(ConvertPreset.BuiltIn.Count >= 3);
        var s = new AppSettings();
        var photo = ConvertPreset.BuiltIn.Single(p => p.Name == "사진 용량 줄이기");
        photo.ApplyTo(s);
        Assert.Equal(new ImageOptions(1920, ImageOptions.Small, true), s.ToImageOptions());
        Assert.Equal("jpg", photo.Target);
        Assert.Equal(VideoSizeChoice.Small720, ApplyTo("작은 영상 720p").ToVideoOptions().Size);
        Assert.True(ApplyTo("투명 배경 PNG").ToImageOptions().RemoveBackground);
    }

    static AppSettings ApplyTo(string name)
    {
        var s = new AppSettings();
        ConvertPreset.BuiltIn.Single(p => p.Name == name).ApplyTo(s);
        return s;
    }

    [Fact]
    public void Quality_presets_are_92_82_68()
    {
        Assert.Equal(92, ImageOptions.High);
        Assert.Equal(82, ImageOptions.Normal);
        Assert.Equal(68, ImageOptions.Small);
    }

    [Fact]
    public async Task Resize_keeps_the_shape_and_never_enlarges()
    {
        var big = await Photo(2400, 1600);
        var c = new Converter { ImageOptions = new ImageOptions(MaxSide: 800) };
        var r = await c.ConvertAsync(big, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), Path.Combine(dir, "o1"));
        Assert.True(r.Success, r.Message);
        var info = new MagickImageInfo(r.Output!);
        Assert.Equal(800u, info.Width);
        Assert.InRange(info.Height, 532u, 534u);

        var tall = await Photo(900, 1800, "tall.png");
        var r2 = await c.ConvertAsync(tall, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), Path.Combine(dir, "o2"));
        var i2 = new MagickImageInfo(r2.Output!);
        Assert.Equal(800u, i2.Height);
        Assert.Equal(400u, i2.Width);

        var small = await Photo(300, 200, "small.png");
        var r3 = await c.ConvertAsync(small, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), Path.Combine(dir, "o3"));
        Assert.Equal(300u, new MagickImageInfo(r3.Output!).Width);
    }

    [Fact]
    public async Task Quality_presets_shrink_lossy_files_and_pass_png_through()
    {
        var src = await Photo(1600, 1000);
        long Size(int? q, string target)
        {
            var r = new Converter { ImageOptions = new ImageOptions(null, q) }
                .ConvertAsync(src, FormatCatalog.Get("png"), FormatCatalog.Get(target), Path.Combine(dir, $"q{q}{target}")).Result;
            Assert.True(r.Success, r.Message);
            return new FileInfo(r.Output!).Length;
        }
        long high = Size(ImageOptions.High, "jpg"), mid = Size(ImageOptions.Normal, "jpg"), low = Size(ImageOptions.Small, "jpg");
        Assert.True(high > mid && mid > low, $"{high} {mid} {low}");
        Assert.True(Size(ImageOptions.High, "webp") > Size(ImageOptions.Small, "webp"));
        Assert.True(Size(ImageOptions.Small, "png") > 0);   // lossless target: accepted, no error
    }

    [Fact]
    public async Task Same_format_is_allowed_when_size_or_quality_is_set()
    {
        var jpgSrc = Path.Combine(dir, "a.jpg");
        using (var img = new MagickImage("plasma:fractal", 1600, 1000)) await img.WriteAsync(jpgSrc, MagickFormat.Jpeg);
        var jpg = FormatCatalog.Get("jpg");
        Assert.False(new ImageEngine().CanConvert(jpg, jpg));
        Assert.True(new ImageEngine { Options = new ImageOptions(1280) }.CanConvert(jpg, jpg));
        Assert.True(new ImageEngine { Options = new ImageOptions(null, ImageOptions.Small) }.CanConvert(jpg, jpg));

        var r = await new Converter { ImageOptions = new ImageOptions(800, ImageOptions.Small) }
            .ConvertAsync(jpgSrc, jpg, jpg, Path.Combine(dir, "same"));
        Assert.True(r.Success, r.Message);
        Assert.Equal(800u, new MagickImageInfo(r.Output!).Width);
        Assert.True(new FileInfo(r.Output!).Length < new FileInfo(jpgSrc).Length);
    }
}
