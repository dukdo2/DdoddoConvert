using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;
using ImageMagick;
using ImageMagick.Formats;
using Microsoft.Win32;
using Xunit;

namespace DdoddoConvert.Tests;

/// <summary>1.1.0: removing hidden picture data, video to GIF and smaller videos, the Explorer menu entry.</summary>
public class Release110Tests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "Ddoddo110-" + Guid.NewGuid().ToString("N"));

    public Release110Tests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    // ---------- pictures: location and camera data ----------

    string MakeJpegWithGps()
    {
        var path = Path.Combine(dir, "photo.jpg");
        using var img = new MagickImage(MagickColors.SteelBlue, 64, 48);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Make, "TestCam");
        exif.SetValue(ExifTag.GPSLatitudeRef, "N");
        exif.SetValue(ExifTag.GPSLatitude, [new Rational(37, 1), new Rational(33, 1), new Rational(0, 1)]);
        img.SetProfile(exif);
        img.Write(path, MagickFormat.Jpeg);
        return path;
    }

    static IExifProfile? Exif(string path)
    {
        using var img = new MagickImage(path);
        return img.GetExifProfile();
    }

    [Fact]
    public async Task Strip_removes_gps_and_camera_data_from_a_jpg()
    {
        var src = MakeJpegWithGps();
        Assert.NotNull(Exif(src)?.GetValue(ExifTag.GPSLatitudeRef));   // the sample really has a location

        var jpg = FormatCatalog.Get("jpg");
        var engine = new ImageEngine { Options = new ImageOptions(StripMetadata: true) };
        Assert.True(engine.CanConvert(jpg, jpg));   // the same format is worth writing: the data goes
        var output = Path.Combine(dir, "clean.jpg");
        await engine.ConvertAsync(src, jpg, output, jpg, null, CancellationToken.None);

        var exif = Exif(output);
        Assert.Null(exif?.GetValue(ExifTag.GPSLatitudeRef));
        Assert.Null(exif?.GetValue(ExifTag.GPSLatitude));
        Assert.Null(exif?.GetValue(ExifTag.Make));
        using var result = new MagickImage(output);
        Assert.Equal(64u, result.Width);
        Assert.Equal(48u, result.Height);
    }

    [Fact]
    public async Task Without_strip_the_data_stays_and_same_format_is_skipped()
    {
        var src = MakeJpegWithGps();
        var jpg = FormatCatalog.Get("jpg");
        var plain = new ImageEngine();
        Assert.False(plain.CanConvert(jpg, jpg));

        var png = FormatCatalog.Get("png");
        var output = Path.Combine(dir, "x.jpg");
        await new ImageEngine { Options = new ImageOptions(MaxSide: 32) }.ConvertAsync(src, jpg, output, jpg, null, CancellationToken.None);
        Assert.NotNull(Exif(output)?.GetValue(ExifTag.GPSLatitudeRef));
        Assert.NotNull(png);
    }

    [Fact]
    public async Task Strip_also_works_when_converting_to_png()
    {
        var src = MakeJpegWithGps();
        var output = Path.Combine(dir, "clean.png");
        await new ImageEngine { Options = new ImageOptions(StripMetadata: true) }
            .ConvertAsync(src, FormatCatalog.Get("jpg"), output, FormatCatalog.Get("png"), null, CancellationToken.None);
        using var img = new MagickImage(output);
        Assert.Null(img.GetExifProfile()?.GetValue(ExifTag.GPSLatitudeRef));
    }

    // ---------- videos ----------

    static FfmpegEngine FakeFfmpeg() => new(Environment.ProcessPath);   // only "is there an ffmpeg" matters for these checks

    [Fact]
    public void Video_to_gif_is_offered_only_with_ffmpeg()
    {
        var mp4 = FormatCatalog.Get("mp4");
        var gif = FormatCatalog.Get("gif");
        Assert.Contains("gif", new Converter(FakeFfmpeg()).TargetsFor(mp4).Select(t => t.Id));
        Assert.True(FakeFfmpeg().CanConvert(mp4, gif));
        var none = new FfmpegEngine(Path.Combine(dir, "missing.exe"));
        Assert.False(none.CanConvert(mp4, gif));
        Assert.DoesNotContain("gif", new Converter(none).TargetsFor(mp4).Select(t => t.Id));
    }

    [Fact]
    public void Gif_arguments_use_a_palette_and_the_chosen_size()
    {
        var gif = FormatCatalog.Get("gif");
        var args = FfmpegEngine.BuildArgs("in.mp4", gif, "out.gif", VideoOptions.Default);
        var filter = args[args.IndexOf("-vf") + 1];
        Assert.Contains("palettegen", filter);
        Assert.Contains("paletteuse", filter);
        Assert.Contains("min(480,ih)", filter);
        Assert.Contains("-an", args);
        Assert.Equal("30", args[args.IndexOf("-t") + 1]);
        Assert.Equal("out.gif", args[^1]);

        var big = FfmpegEngine.BuildArgs("in.mp4", gif, "out.gif", new VideoOptions(VideoSizeChoice.Small720));
        Assert.Contains("min(720,ih)", big[big.IndexOf("-vf") + 1]);
    }

    [Fact]
    public void Smaller_video_arguments_scale_and_compress_more()
    {
        var mp4 = FormatCatalog.Get("mp4");
        var keep = FfmpegEngine.BuildArgs("in.mov", mp4, "out.mp4", VideoOptions.Default);
        Assert.DoesNotContain("-vf", keep);
        Assert.Equal("20", keep[keep.IndexOf("-crf") + 1]);

        var small = FfmpegEngine.BuildArgs("in.mov", mp4, "out.mp4", new VideoOptions(VideoSizeChoice.Small720));
        Assert.Equal("scale=-2:'min(720,ih)'", small[small.IndexOf("-vf") + 1]);
        Assert.Equal("25", small[small.IndexOf("-crf") + 1]);

        var tiny = FfmpegEngine.BuildArgs("in.mov", mp4, "out.mp4", new VideoOptions(VideoSizeChoice.Small480));
        Assert.Equal("scale=-2:'min(480,ih)'", tiny[tiny.IndexOf("-vf") + 1]);
        Assert.Equal("28", tiny[tiny.IndexOf("-crf") + 1]);

        var webm = FfmpegEngine.BuildArgs("in.mp4", FormatCatalog.Get("webm"), "out.webm", new VideoOptions(VideoSizeChoice.Small480));
        Assert.Equal("40", webm[webm.IndexOf("-crf") + 1]);
    }

    [Fact]
    public void Same_video_format_is_allowed_only_with_a_smaller_size()
    {
        var mp4 = FormatCatalog.Get("mp4");
        var engine = FakeFfmpeg();
        Assert.False(engine.CanConvert(mp4, mp4));
        engine.Options = new VideoOptions(VideoSizeChoice.Small480);
        Assert.True(engine.CanConvert(mp4, mp4));
        Assert.False(engine.CanConvert(FormatCatalog.Get("mp3"), FormatCatalog.Get("mp3")));   // sound has no size
    }

    [Fact]
    public async Task Video_to_gif_without_ffmpeg_says_what_is_missing()
    {
        var none = new FfmpegEngine(Path.Combine(dir, "missing.exe"));
        var input = Path.Combine(dir, "clip.mp4");
        await File.WriteAllBytesAsync(input, [0, 0, 0, 0x18, 0x66, 0x74, 0x79, 0x70, 0x6D, 0x70, 0x34, 0x32]);
        var r = await new Converter(none).ConvertAsync(input, FormatCatalog.Get("mp4"), FormatCatalog.Get("gif"), dir);
        Assert.False(r.Success);
        Assert.Contains("ffmpeg", r.Message);
    }

    // ---------- settings ----------

    [Fact]
    public void New_choices_are_remembered_and_turned_into_options()
    {
        var path = Path.Combine(dir, "settings.json");
        new AppSettings { StripMetadata = true, VideoSize = "480" }.Save(path);
        var loaded = AppSettings.Load(path);
        Assert.True(loaded.ToImageOptions().StripMetadata);
        Assert.True(loaded.ToImageOptions().Active);
        Assert.Equal(VideoSizeChoice.Small480, loaded.ToVideoOptions().Size);
        Assert.Equal(480, loaded.ToVideoOptions().MaxHeight);
        Assert.False(new AppSettings().ToImageOptions().Active);
        Assert.False(new AppSettings().ToVideoOptions().Active);
    }

    // ---------- Explorer menu ----------

    [Fact]
    public void Shell_menu_is_written_under_the_current_user_and_removed_again()
    {
        var root = @"Software\DdoddoConvertTest-" + Guid.NewGuid().ToString("N") + @"\shell\DdoddoConvert";
        var top = string.Join('\\', root.Split('\\').Take(2));   // the test's own parent key, removed at the end
        try
        {
            Assert.False(ShellMenu.IsRegistered(root));
            var exe = @"C:\Test Folder\DdoddoConvert.exe";
            ShellMenu.Register(exe, root);
            Assert.True(ShellMenu.IsRegistered(root));
            Assert.Equal(exe, ShellMenu.RegisteredExe(root));

            using var key = Registry.CurrentUser.OpenSubKey(root)!;
            Assert.Equal("또또변환기로 변환", key.GetValue("") as string);
            var appliesTo = (string)key.GetValue("AppliesTo")!;
            Assert.Contains("System.FileExtension:=.png", appliesTo);
            Assert.Contains("System.FileExtension:=.hwpx", appliesTo);
            Assert.DoesNotContain("System.FileExtension:=.xps", appliesTo);   // output only
            using var cmd = key.OpenSubKey("command")!;
            Assert.Equal($"\"{exe}\" \"%1\"", cmd.GetValue("") as string);

            ShellMenu.Register(exe, root);   // twice is fine
            ShellMenu.Unregister(root);
            Assert.False(ShellMenu.IsRegistered(root));
            ShellMenu.Unregister(root);      // already gone is fine
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(top, false);
        }
    }

    [Fact]
    public void Shell_menu_uses_the_classes_key_of_the_current_user()
    {
        // The real key is under HKCU\Software\Classes\*\shell (no administrator rights needed).
        Assert.Equal("DdoddoConvert", ShellMenu.KeyName);
        Assert.StartsWith("System.FileExtension:=.", ShellMenu.AppliesTo());
    }
}
