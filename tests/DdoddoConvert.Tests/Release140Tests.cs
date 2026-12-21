using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DdoddoConvert.Core;
using DdoddoConvert.Core.Update;
using DdoddoConvert.App;
using ImageMagick;

namespace DdoddoConvert.Tests;

/// <summary>Tests that change the program-wide language run alone, after the others (which read Korean).</summary>
[CollectionDefinition("Language", DisableParallelization = true)]
public class LanguageCollection;

/// <summary>1.4.0: Korean and English texts, the language setting and its system-language fallback.</summary>
[Collection("Language")]
public class Release140Tests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "Ddoddo140-" + Guid.NewGuid().ToString("N"));

    public Release140Tests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    [Fact]
    public void Capture_screenshot_option_accepts_one_output_path()
    {
        Assert.True(CaptureScreenshotArguments.TryParse(["--capture-screenshot", "docs/screenshot.png"], out var path, out var error));
        Assert.Equal("docs/screenshot.png", path);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("--capture-screenshot")]
    [InlineData("--capture-screenshot", "")]
    [InlineData("--capture-screenshot", "out.png", "extra")]
    [InlineData("file.png", "--capture-screenshot", "out.png")]
    [InlineData("--capture-screenshot", "out.png", "--capture-screenshot", "again.png")]
    public void Capture_screenshot_option_rejects_missing_or_ambiguous_paths(params string[] args)
    {
        Assert.False(CaptureScreenshotArguments.TryParse(args, out var path, out var error));
        Assert.Null(path);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Normal_file_arguments_do_not_enable_screenshot_mode()
    {
        Assert.True(CaptureScreenshotArguments.TryParse(["file.png"], out var path, out var error));
        Assert.Null(path);
        Assert.Null(error);
    }

    // The build output is outside the source folder, so the source is found from this file's own path.
    static string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));
    static string CoreResources => Path.Combine(Root(), "src", "DdoddoConvert.Core", "Resources");
    static string AppResources => Path.Combine(Root(), "src", "DdoddoConvert.App", "Resources");

    static Dictionary<string, string> Read(string path) =>
        XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? "");

    public static IEnumerable<object[]> Tables() =>
    [
        ["Core", "CoreStrings"],
        ["App", "Strings"],
    ];

    static (Dictionary<string, string> Ko, Dictionary<string, string> En) Load(string which, string file)
    {
        var folder = which == "Core" ? CoreResources : AppResources;
        return (Read(Path.Combine(folder, file + ".resx")), Read(Path.Combine(folder, file + ".en.resx")));
    }

    // ---------- the two resource files match ----------

    [Theory, MemberData(nameof(Tables))]
    public void Korean_and_English_have_exactly_the_same_keys_and_no_empty_text(string which, string file)
    {
        var (ko, en) = Load(which, file);
        Assert.NotEmpty(ko);
        Assert.Empty(ko.Keys.Except(en.Keys));   // missing in English
        Assert.Empty(en.Keys.Except(ko.Keys));   // missing in Korean
        Assert.Empty(ko.Where(p => string.IsNullOrWhiteSpace(p.Value)).Select(p => p.Key));
        Assert.Empty(en.Where(p => string.IsNullOrWhiteSpace(p.Value)).Select(p => p.Key));
    }

    [Theory, MemberData(nameof(Tables))]
    public void Both_languages_use_the_same_placeholders(string which, string file)
    {
        var (ko, en) = Load(which, file);
        static string Slots(string text) => string.Join(",",
            Regex.Matches(text, @"\{(\d+)(?::[^}]*)?\}").Select(m => m.Groups[1].Value).Distinct().OrderBy(s => s));
        var different = ko.Keys.Where(k => en.ContainsKey(k) && Slots(ko[k]) != Slots(en[k])).ToList();
        Assert.Empty(different);
    }

    [Theory, MemberData(nameof(Tables))]
    public void English_texts_contain_no_Korean_except_the_language_names(string which, string file)
    {
        var (_, en) = Load(which, file);
        var allowed = new HashSet<string> { "main.langKorean" };   // "Language · 한국어": the language is named in itself
        var hangul = en.Where(p => !allowed.Contains(p.Key) && Regex.IsMatch(p.Value, "[가-힣]")).Select(p => p.Key).ToList();
        Assert.Empty(hangul);
    }

    [Theory, MemberData(nameof(Tables))]
    public void Korean_texts_are_real_Korean_text_not_leftover_English(string which, string file)
    {
        var (ko, _) = Load(which, file);
        // Almost every Korean text has Hangul; the few that are only symbols or unit formats are listed.
        var exempt = new HashSet<string> { "notes.dateFormat", "hwp.equation" };
        var plain = ko.Where(p => !exempt.Contains(p.Key) && !Regex.IsMatch(p.Value, "[가-힣]")).Select(p => p.Key).ToList();
        Assert.Empty(plain);
    }

    // ---------- the code only uses keys that exist, and every key is used ----------

    static IEnumerable<string> Files(string folder, string pattern) =>
        Directory.EnumerateFiles(Path.Combine(Root(), "src", folder), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                     && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar));

    static readonly Regex KeyLiteral = new("\"([a-z][A-Za-z]*\\.[A-Za-z0-9]+)\"", RegexOptions.Compiled);

    static HashSet<string> KeysUsedIn(string folder, params string[] markers)
    {
        var keys = new HashSet<string>();
        foreach (var file in Files(folder, "*.cs"))
            foreach (var line in File.ReadLines(file).Where(l => markers.Any(l.Contains)))
                foreach (Match m in KeyLiteral.Matches(line)) keys.Add(m.Groups[1].Value);
        return keys;
    }

    static HashSet<string> XamlKeys() =>
        Files("DdoddoConvert.App", "*.xaml")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "loc:L\\.(?:Text|Tip)=\"([^\"]+)\"").Select(m => m.Groups[1].Value))
            .ToHashSet();

    [Fact]
    public void Every_text_key_in_the_code_exists_in_its_resource_file()
    {
        var core = Read(Path.Combine(CoreResources, "CoreStrings.resx")).Keys.ToHashSet();
        var app = Read(Path.Combine(AppResources, "Strings.resx")).Keys.ToHashSet();

        // Core: Loc.Get("key") and the built-in presets (Key = "key"). App: SR.Get("key"), Loc.Get("key") of Core, XAML.
        var coreUsed = KeysUsedIn("DdoddoConvert.Core", "Loc.Get(", "Key = \"");
        var appCodeUsed = KeysUsedIn("DdoddoConvert.App", "SR.Get(");
        var appUsesCore = KeysUsedIn("DdoddoConvert.App", "Loc.Get(");

        // The scan must really find the keys, or an empty result would pass for the wrong reason.
        Assert.True(coreUsed.Count > 60, $"found only {coreUsed.Count} Core keys");
        Assert.True(appCodeUsed.Count > 60 && XamlKeys().Count > 60, $"found {appCodeUsed.Count} code keys, {XamlKeys().Count} XAML keys");
        Assert.Empty(coreUsed.Except(core));
        Assert.Empty(appUsesCore.Except(core));
        Assert.Empty(appCodeUsed.Union(XamlKeys()).Except(app));
    }

    [Fact]
    public void Every_text_key_is_used_somewhere()
    {
        var core = Read(Path.Combine(CoreResources, "CoreStrings.resx")).Keys.ToHashSet();
        var app = Read(Path.Combine(AppResources, "Strings.resx")).Keys.ToHashSet();
        var coreUsed = KeysUsedIn("DdoddoConvert.Core", "Loc.Get(", "Key = \"").Union(KeysUsedIn("DdoddoConvert.App", "Loc.Get("));
        var appUsed = KeysUsedIn("DdoddoConvert.App", "SR.Get(").Union(XamlKeys());
        Assert.Empty(core.Except(coreUsed));
        Assert.Empty(app.Except(appUsed));
    }

    [Fact]
    public void Windows_have_no_Korean_text_left_in_the_XAML()
    {
        foreach (var file in Files("DdoddoConvert.App", "*.xaml"))
        {
            var text = Regex.Replace(File.ReadAllText(file), "<!--.*?-->", "", RegexOptions.Singleline);
            Assert.False(Regex.IsMatch(text, "[가-힣]"), Path.GetFileName(file) + " still has Korean text");
        }
    }

    // ---------- the setting ----------

    [Fact]
    public void Language_defaults_to_system_and_survives_save_and_load()
    {
        Assert.Equal("system", new AppSettings().Language);
        var file = Path.Combine(dir, "s.json");
        new AppSettings { Language = "en" }.Save(file);
        Assert.Equal("en", AppSettings.Load(file).Language);
        new AppSettings { Language = "ko" }.Save(file);
        Assert.Equal("ko", AppSettings.Load(file).Language);
    }

    [Fact]
    public void An_old_settings_file_without_Language_reads_as_system()
    {
        var file = Path.Combine(dir, "old.json");
        File.WriteAllText(file, """{ "ImageQuality": "normal", "ThemeMode": "dark", "OpenOutputFolder": true }""");
        var s = AppSettings.Load(file);
        Assert.Equal("system", s.Language);
        Assert.Equal("normal", s.ImageQuality);
        Assert.Equal("system", Loc.Normalize(s.Language));
    }

    [Theory]
    [InlineData(null, "system")]
    [InlineData("", "system")]
    [InlineData("system", "system")]
    [InlineData("ko", "ko")]
    [InlineData("KO", "ko")]
    [InlineData(" en ", "en")]
    [InlineData("fr", "system")]
    [InlineData("English", "system")]
    public void Unknown_language_values_mean_follow_windows(string? stored, string expected) =>
        Assert.Equal(expected, Loc.Normalize(stored));

    [Theory]
    [InlineData("system", "ko-KR", "ko")]
    [InlineData("system", "ko", "ko")]
    [InlineData("system", "en-US", "en")]
    [InlineData("system", "en-GB", "en")]
    [InlineData("system", "ja-JP", "en")]
    [InlineData("system", "de-DE", "en")]
    [InlineData("ko", "en-US", "ko")]
    [InlineData("en", "ko-KR", "en")]
    [InlineData("broken", "ko-KR", "ko")]
    [InlineData("broken", "fr-FR", "en")]
    [InlineData(null, "ko-KR", "ko")]
    public void System_language_falls_back_to_English_unless_Windows_is_Korean(string? setting, string windows, string expected) =>
        Assert.Equal(expected, Loc.Resolve(setting, CultureInfo.GetCultureInfo(windows)));

    [Fact]
    public void Setting_the_language_tells_the_windows_once_and_only_when_it_changes()
    {
        // Loc.Set changes the whole program's language: put it back at the end (other tests read Korean by default).
        int raised = 0;
        void Count() => raised++;
        var windowsKorean = CultureInfo.GetCultureInfo("ko-KR");
        Loc.Changed += Count;
        try
        {
            Loc.Set("ko", windowsKorean);
            Assert.Equal(0, raised);                      // already Korean
            Loc.Set("en", windowsKorean);
            Assert.Equal(1, raised);
            Assert.Equal("en", Loc.Language);
            Loc.Set("en", windowsKorean);
            Assert.Equal(1, raised);                      // same language again
            Loc.Set("system", windowsKorean);
            Assert.Equal(2, raised);
            Assert.Equal("ko", Loc.Language);
        }
        finally
        {
            Loc.Changed -= Count;
            Loc.Set("ko", windowsKorean);
        }
    }

    // ---------- English really shows ----------

    [Fact]
    public void Korean_is_the_default_and_English_is_chosen_by_scope()
    {
        Assert.Equal("이미지", FormatCatalog.CategoryName(Category.Image));
        using (Loc.Scope("en"))
        {
            Assert.Equal("Image", FormatCatalog.CategoryName(Category.Image));
            Assert.Equal("Hangul", FormatCatalog.FamilyName(DocFamily.Hangul));
            Assert.Equal("Convert with DdoddoConvert", ShellMenu.Label);
        }
        Assert.Equal("이미지", FormatCatalog.CategoryName(Category.Image));
    }

    [Fact]
    public void Notes_and_presets_come_in_both_languages()
    {
        var hangul = FormatCatalog.Get("hwp");
        var pdf = FormatCatalog.Get("pdf");
        var ko = Converter.NoteFor(hangul, pdf);
        string? en;
        using (Loc.Scope("en")) en = Converter.NoteFor(hangul, pdf);
        Assert.NotNull(ko);
        Assert.NotNull(en);
        Assert.Matches("[가-힣]", ko!);
        Assert.DoesNotMatch("[가-힣]", en!);

        var photo = ConvertPreset.BuiltIn.Single(p => p.Key == "preset.photoSmall");
        Assert.Equal("사진 용량 줄이기", photo.DisplayName);
        Assert.Equal("사진 용량 줄이기", photo.Name);        // the stored name stays Korean
        using (Loc.Scope("en"))
        {
            Assert.Equal("Shrink photos", photo.DisplayName);
            Assert.True(photo.HasName("Shrink photos"));
            Assert.True(photo.HasName("사진 용량 줄이기"));  // either language counts as the same name
            Assert.False(photo.HasName("Something else"));
        }
        Assert.All(ConvertPreset.BuiltIn, p => Assert.NotNull(p.Key));
    }

    [Fact]
    public async Task A_skipped_file_is_marked_and_its_message_follows_the_language()
    {
        var src = Path.Combine(dir, "p.png");
        using (var img = new MagickImage("plasma:fractal", 64, 48)) await img.WriteAsync(src, MagickFormat.Png);
        var png = FormatCatalog.Get("png");

        var ko = await new Converter().ConvertAsync(src, png, png, Path.Combine(dir, "ko"));
        Assert.False(ko.Success);
        Assert.True(ko.Skipped);
        Assert.False(ko.Cancelled);
        Assert.StartsWith("이미 ", ko.Message);

        using var scope = Loc.Scope("en");
        var en = await new Converter().ConvertAsync(src, png, png, Path.Combine(dir, "en"));
        Assert.True(en.Skipped);
        Assert.StartsWith("Skipped", en.Message);
        Assert.DoesNotMatch("[가-힣]", en.Message);

        var ok = await new Converter().ConvertAsync(src, png, FormatCatalog.Get("jpg"), Path.Combine(dir, "out"));
        Assert.True(ok.Success, ok.Message);
        Assert.False(ok.Skipped);
        Assert.Equal("Done", ok.Message);
    }

    [Fact]
    public async Task Errors_are_in_English_too()
    {
        var bad = Path.Combine(dir, "bad.png");
        await File.WriteAllTextAsync(bad, "this is not a picture");
        using var scope = Loc.Scope("en");
        var found = FormatDetector.Detect(Path.Combine(dir, "missing.png"));
        Assert.Equal("The file was not found.", found.Error);
        var empty = Path.Combine(dir, "empty.png");
        await File.WriteAllBytesAsync(empty, []);
        Assert.Equal("The file is empty.", FormatDetector.Detect(empty).Error);
        Assert.DoesNotMatch("[가-힣]", Converter.LongPathMessage);
    }

    [Fact]
    public void Versions_and_release_notes_follow_the_language()
    {
        Assert.True(AppVersion.TryParse("1.4.0-beta.2", out var v));
        Assert.Equal("1.4.0 베타 2", v.Display);
        using (Loc.Scope("en")) Assert.Equal("1.4.0 beta 2", v.Display);

        var notes = "## 바뀐 점\n- 영어 화면\n\n## 설치\n- 받기";
        Assert.Equal("- 영어 화면", UpdateService.ChangesSection(notes));
        var english = "## What's changed\n- English interface\n\n## Install\n- Download";
        Assert.Equal("- English interface", UpdateService.ChangesSection(english));
    }

    // ---------- packaging ----------

    [Fact]
    public void Version_and_satellite_languages_are_set_for_this_release()
    {
        var props = File.ReadAllText(Path.Combine(Root(), "Directory.Build.props"));
        Assert.Matches(@"<Version>1\.([4-9]|\d{2,})\.\d+</Version>", props);   // 1.4.0 or later: the languages stay in later releases
        Assert.Contains("<SatelliteResourceLanguages>ko;en</SatelliteResourceLanguages>", props);
    }

    [Fact]
    public void English_resources_are_built_next_to_the_program()
    {
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "en", "DdoddoConvert.Core.resources.dll")),
            "the English satellite assembly of the core library is missing from the build output");
    }
}
