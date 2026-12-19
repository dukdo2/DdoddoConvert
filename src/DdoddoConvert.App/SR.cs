using System.Resources;
using DdoddoConvert.Core;

[assembly: NeutralResourcesLanguage("ko")]

namespace DdoddoConvert.App;

/// <summary>The texts of the windows (Resources\Strings.resx is Korean, Strings.en.resx English).</summary>
public static class SR
{
    static readonly ResourceManager Manager = new("DdoddoConvert.App.Resources.Strings", typeof(SR).Assembly);

    /// <summary>The text for <paramref name="key"/> in the language in use (the key itself when it is missing).</summary>
    public static string Get(string key) => Manager.GetString(key, Loc.Culture) ?? key;

    public static string Get(string key, params object?[] args) => string.Format(Loc.Culture, Get(key), args);

    /// <summary>"image", "audio", "video" or "document" for use inside a sentence (Korean has no capitals).</summary>
    public static string Kind(Category c) => FormatCatalog.CategoryName(c).ToLower(Loc.Culture);
}
