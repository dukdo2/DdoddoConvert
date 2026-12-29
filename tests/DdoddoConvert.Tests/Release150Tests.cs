using System.Globalization;
using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;
using ImageMagick;

namespace DdoddoConvert.Tests;

/// <summary>1.5.0: picture resizing by longest side (shape kept, never enlarged) and the size summary after a conversion.</summary>
public class Release150Tests : IDisposable
{
    static readonly CultureInfo En = CultureInfo.GetCultureInfo("en");
    static readonly CultureInfo Ko = CultureInfo.GetCultureInfo("ko");
    const long MB = 1024 * 1024;

    readonly string dir = Path.Combine(Path.GetTempPath(), "Ddoddo150-" + Guid.NewGuid().ToString("N"));

    public Release150Tests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    async Task<string> Photo(int w, int h, string name)
    {
        var path = Path.Combine(dir, name);
        using var img = new MagickImage("plasma:fractal", (uint)w, (uint)h);
        await img.WriteAsync(path, MagickFormat.Png);
        return path;
    }

    // ---------- resize calculation ----------

    [Theory]
    [InlineData(4000, 3000, 1920, 1920, 1440)]
    [InlineData(3000, 4000, 1920, 1440, 1920)]
    [InlineData(2400, 1600, 800, 800, 533)]
    [InlineData(1000, 1000, 800, 800, 800)]
    [InlineData(5000, 100, 1280, 1280, 26)]
    [InlineData(10000, 10, 800, 800, 1)]   // never below one pixel
    public void Fit_keeps_the_ratio_with_the_longest_side_at_the_limit(int w, int h, int max, int expectW, int expectH) =>
        Assert.Equal((expectW, expectH), ImageResizeCalculator.Fit(w, h, max));

    [Theory]
    [InlineData(1920, 1080, 1920)]   // exactly at the limit
    [InlineData(800, 600, 1280)]
    [InlineData(300, 200, 800)]
    [InlineData(1, 1, 800)]
    [InlineData(4000, 3000, 0)]      // 0 = keep the original
    [InlineData(4000, 3000, -5)]
    public void Fit_does_not_enlarge_and_leaves_the_original_alone(int w, int h, int max)
    {
        Assert.Equal((w, h), ImageResizeCalculator.Fit(w, h, max));
        Assert.False(ImageResizeCalculator.NeedsShrink(w, h, max));
    }

    [Fact]
    public void One_pixel_over_the_limit_is_shrunk()
    {
        Assert.True(ImageResizeCalculator.NeedsShrink(1921, 1000, 1920));
        Assert.Equal((1920, 999), ImageResizeCalculator.Fit(1921, 1000, 1920));
    }

    [Fact]
    public void Screen_presets_start_with_the_original_and_include_the_requested_sizes()
    {
        Assert.Equal(0, ImageResizeCalculator.Presets[0]);
        Assert.Contains(1920, ImageResizeCalculator.Presets);
        Assert.Contains(1280, ImageResizeCalculator.Presets);
        Assert.Contains(800, ImageResizeCalculator.Presets);
    }

    // ---------- real conversions ----------

    [Theory]
    [InlineData(1920, 1920u, 1440u)]
    [InlineData(1280, 1280u, 960u)]
    [InlineData(800, 800u, 600u)]
    public async Task Converted_pictures_come_out_at_the_chosen_size(int max, uint expectW, uint expectH)
    {
        var src = await Photo(2560, 1920, $"big{max}.png");
        var r = await new Converter { ImageOptions = new ImageOptions(MaxSide: max) }
            .ConvertAsync(src, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), Path.Combine(dir, $"o{max}"));
        Assert.True(r.Success, r.Message);
        var info = new MagickImageInfo(r.Output!);
        Assert.Equal(expectW, info.Width);
        Assert.Equal(expectH, info.Height);
    }

    [Fact]
    public async Task Converted_pictures_keep_their_size_when_original_is_chosen_or_already_small()
    {
        var src = await Photo(1000, 700, "mid.png");
        var keep = await new Converter { ImageOptions = new ImageOptions() }
            .ConvertAsync(src, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), Path.Combine(dir, "keep"));
        Assert.True(keep.Success, keep.Message);
        Assert.Equal((1000u, 700u), (new MagickImageInfo(keep.Output!).Width, new MagickImageInfo(keep.Output!).Height));

        var small = await new Converter { ImageOptions = new ImageOptions(MaxSide: 1920) }
            .ConvertAsync(src, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), Path.Combine(dir, "small"));
        var i = new MagickImageInfo(small.Output!);
        Assert.Equal((1000u, 700u), (i.Width, i.Height));
    }

    [Fact]
    public async Task Resizing_works_on_every_frame_of_an_animation()
    {
        var gif = Path.Combine(dir, "a.gif");
        using (var frames = new MagickImageCollection())
        {
            foreach (var color in new[] { MagickColors.Red, MagickColors.Blue })
            {
                var f = new MagickImage(color, 1200, 600) { AnimationDelay = 10 };
                frames.Add(f);
            }
            await frames.WriteAsync(gif, MagickFormat.Gif);
        }
        var r = await new Converter { ImageOptions = new ImageOptions(MaxSide: 600) }
            .ConvertAsync(gif, FormatCatalog.Get("gif"), FormatCatalog.Get("webp"), Path.Combine(dir, "anim"));
        Assert.True(r.Success, r.Message);
        using var back = new MagickImageCollection(r.Output!);
        Assert.Equal(2, back.Count);
        Assert.All(back, f => Assert.Equal((600u, 300u), (f.Width, f.Height)));
    }

    // ---------- presets ----------

    [Fact]
    public void Resize_choice_is_saved_in_and_restored_from_a_preset()
    {
        var file = Path.Combine(dir, "s.json");
        var s = new AppSettings { ImageMaxSide = 1280, ImageQuality = "normal" };
        s.SavePreset("블로그용", "jpg");
        s.Save(file);

        var back = AppSettings.Load(file);
        Assert.Equal(1280, back.Presets.Single().ImageMaxSide);
        var fresh = new AppSettings { ImageMaxSide = 800 };
        back.Presets.Single().ApplyTo(fresh);
        Assert.Equal(1280, fresh.ImageMaxSide);
        Assert.Equal(1280, fresh.ToImageOptions().MaxSide);

        Assert.Null(new AppSettings().ToImageOptions().MaxSide);   // default: keep the original
    }

    // ---------- size summary ----------

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(512L, "512 B")]
    [InlineData(1024L, "1.0 KB")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(MB, "1.0 MB")]
    [InlineData(1024L * MB, "1.0 GB")]
    public void Sizes_are_written_with_a_unit(long bytes, string expected) =>
        Assert.Equal(expected, SizeSummaryFormatter.FormatBytes(bytes, En));

    [Fact]
    public void Summary_shows_the_saving_as_a_negative_percent()
    {
        long before = (long)(12.4 * MB), after = (long)(3.1 * MB);
        Assert.Equal("12.4 MB → 3.1 MB (-75%)", SizeSummaryFormatter.Format(before, after, En));
        Assert.Equal("12.4 MB → 3.1 MB (-75%)", SizeSummaryFormatter.Format(before, after, Ko));
    }

    [Fact]
    public void Summary_shows_growth_as_a_positive_percent_and_no_change_as_zero()
    {
        Assert.Equal("1.0 MB → 1.5 MB (+50%)", SizeSummaryFormatter.Format(MB, MB + MB / 2, En));
        Assert.Equal("1.0 MB → 1.0 MB (0%)", SizeSummaryFormatter.Format(MB, MB, En));
        Assert.Equal("10.0 MB → 10.0 MB (0%)", SizeSummaryFormatter.Format(10 * MB, 10 * MB + 10 * 1024, En));   // +0.1% rounds to 0
    }

    [Fact]
    public void Summary_has_no_percent_when_the_original_is_empty_and_never_divides_by_zero()
    {
        Assert.Null(SizeSummaryFormatter.FormatChange(0, 100));
        Assert.Equal("0 B → 100 B", SizeSummaryFormatter.Format(0, 100, En));
        Assert.Equal("-100%", SizeSummaryFormatter.FormatChange(MB, 0));
    }

    [Fact]
    public void Summary_uses_the_decimal_mark_of_the_language()
    {
        var de = CultureInfo.GetCultureInfo("de-DE");
        Assert.Equal("1,5 KB", SizeSummaryFormatter.FormatBytes(1536, de));
        using (Loc.Scope("en")) Assert.Equal("1.5 KB", SizeSummaryFormatter.FormatBytes(1536));
        using (Loc.Scope("ko")) Assert.Equal("1.5 KB", SizeSummaryFormatter.FormatBytes(1536));
    }

    [Fact]
    public async Task Summary_of_a_real_conversion_shows_the_file_got_smaller()
    {
        var src = await Photo(2400, 1600, "real.png");
        var r = await new Converter { ImageOptions = new ImageOptions(MaxSide: 800, Quality: ImageOptions.Small) }
            .ConvertAsync(src, FormatCatalog.Get("png"), FormatCatalog.Get("jpg"), Path.Combine(dir, "sum"));
        Assert.True(r.Success, r.Message);
        long before = new FileInfo(src).Length, after = r.Outputs.Sum(o => new FileInfo(o).Length);
        Assert.True(after < before);
        var text = SizeSummaryFormatter.Format(before, after, En);
        Assert.Contains("→", text);
        Assert.Contains("(-", text);
    }

    // ---------- texts and packaging ----------

    [Fact]
    public void Size_summary_line_exists_in_both_languages()
    {
        var root = ProjectRoot();
        foreach (var file in new[] { "Strings.resx", "Strings.en.resx" })
        {
            var text = File.ReadAllText(Path.Combine(root, "src", "DdoddoConvert.App", "Resources", file));
            Assert.Contains("name=\"st.sizeChange\"", text);
        }
    }

    [Fact]
    public void Version_is_1_5_0_or_later() =>
        Assert.Matches(@"<Version>1\.([5-9]|\d{2,})\.\d+</Version>", File.ReadAllText(Path.Combine(ProjectRoot(), "Directory.Build.props")));

    static string ProjectRoot([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));
}
