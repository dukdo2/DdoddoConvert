using System.Globalization;
using System.Resources;

[assembly: NeutralResourcesLanguage("ko")]

namespace DdoddoConvert.Core;

/// <summary>
/// The language of the program's texts: Korean or English. The setting is "system" (follow Windows: Korean
/// when the Windows display language is Korean, English for every other language), "ko" or "en".
/// Messages made in this library (results, errors, notes) come from <c>CoreStrings</c>; the windows use
/// their own <c>Strings</c> file in the program. Korean is the default until the program sets another language.
/// </summary>
public static class Loc
{
    public const string System = "system", Korean = "ko", English = "en";

    static readonly ResourceManager Manager = new("DdoddoConvert.Core.Resources.CoreStrings", typeof(Loc).Assembly);
    static readonly CultureInfo KoCulture = CultureInfo.GetCultureInfo("ko");
    static readonly CultureInfo EnCulture = CultureInfo.GetCultureInfo("en");
    // The Windows display language, read once before anything changes the thread's culture.
    static readonly CultureInfo OsUi = CultureInfo.CurrentUICulture;
    static CultureInfo current = KoCulture;
    static readonly AsyncLocal<CultureInfo?> scoped = new();

    /// <summary>The language in use: "ko" or "en".</summary>
    public static string Language => Culture.TwoLetterISOLanguageName == "ko" ? Korean : English;

    public static CultureInfo Culture => scoped.Value ?? current;

    /// <summary>Raised after <see cref="Set"/> changed the language, so windows can redraw their texts.</summary>
    public static event Action? Changed;

    /// <summary>Anything unknown (an old or edited settings file) means following Windows.</summary>
    public static string Normalize(string? setting) => setting?.Trim().ToLowerInvariant() switch
    {
        Korean => Korean,
        English => English,
        _ => System,
    };

    /// <summary>The language a setting stands for: "ko" or "en". "system" is Korean only on a Korean Windows.</summary>
    public static string Resolve(string? setting, CultureInfo? windowsLanguage = null) => Normalize(setting) switch
    {
        Korean => Korean,
        English => English,
        _ => (windowsLanguage ?? OsUi).TwoLetterISOLanguageName.Equals("ko", StringComparison.OrdinalIgnoreCase) ? Korean : English,
    };

    /// <summary>Uses the language of <paramref name="setting"/> from now on.</summary>
    public static void Set(string? setting, CultureInfo? windowsLanguage = null)
    {
        var next = Resolve(setting, windowsLanguage) == Korean ? KoCulture : EnCulture;
        if (ReferenceEquals(next, current)) return;
        current = next;
        Changed?.Invoke();
    }

    /// <summary>Uses a language only for the code that runs from here (and tasks it starts): for tests.</summary>
    public static IDisposable Scope(string language)
    {
        var before = scoped.Value;
        scoped.Value = Resolve(language) == Korean ? KoCulture : EnCulture;
        return new Restore(() => scoped.Value = before);
    }

    sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>The text for <paramref name="key"/> in the current language (the key itself when it is missing).</summary>
    public static string Get(string key) => Manager.GetString(key, Culture) ?? key;

    public static string Get(string key, params object?[] args) => string.Format(Culture, Get(key), args);

    /// <summary>The Korean text, whatever the language in use is.</summary>
    internal static string GetKorean(string key) => Manager.GetString(key, KoCulture) ?? key;

    /// <summary>True when <paramref name="text"/> is the text of <paramref name="key"/> in some language.</summary>
    internal static bool IsText(string key, string text) =>
        text == Manager.GetString(key, KoCulture) || text == Manager.GetString(key, EnCulture);
}
