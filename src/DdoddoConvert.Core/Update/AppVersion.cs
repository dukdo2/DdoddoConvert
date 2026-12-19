using System.Reflection;

namespace DdoddoConvert.Core.Update;

/// <summary>"1.0.0" or "1.0.0-beta.2". A stable version is newer than any beta of the same number.</summary>
public sealed record AppVersion(Version Number, string? Pre) : IComparable<AppVersion>
{
    public bool IsPrerelease => Pre is not null;

    /// <summary>"v1.0.0-beta.1", "1.0.0", "1.0.0-beta.1+abc" → version. Anything else → false.</summary>
    public static bool TryParse(string? text, out AppVersion version)
    {
        version = new(new Version(0, 0, 0), null);
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim().TrimStart('v', 'V');
        int plus = t.IndexOf('+');
        if (plus >= 0) t = t[..plus];
        string? pre = null;
        int dash = t.IndexOf('-');
        if (dash >= 0) { pre = t[(dash + 1)..]; t = t[..dash]; if (pre.Length == 0) return false; }
        if (!Version.TryParse(t, out var v)) return false;
        version = new(new Version(v.Major, v.Minor, Math.Max(0, v.Build)), pre?.ToLowerInvariant());
        return true;
    }

    public int CompareTo(AppVersion? other)
    {
        if (other is null) return 1;
        int c = Number.CompareTo(other.Number);
        if (c != 0) return c;
        if (Pre is null) return other.Pre is null ? 0 : 1;
        if (other.Pre is null) return -1;
        // beta.2 > beta.1, beta.10 > beta.9; parts compared one by one, numbers as numbers.
        var a = Pre.Split('.');
        var b = other.Pre.Split('.');
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            bool an = int.TryParse(a[i], out var ai), bn = int.TryParse(b[i], out var bi);
            int d = an && bn ? ai.CompareTo(bi) : an ? -1 : bn ? 1 : string.CompareOrdinal(a[i], b[i]);
            if (d != 0) return d;
        }
        return a.Length.CompareTo(b.Length);
    }

    public static bool operator >(AppVersion a, AppVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(AppVersion a, AppVersion b) => a.CompareTo(b) < 0;
    public static bool operator >=(AppVersion a, AppVersion b) => a.CompareTo(b) >= 0;
    public static bool operator <=(AppVersion a, AppVersion b) => a.CompareTo(b) <= 0;

    public override string ToString() => Number.ToString(3) + (Pre is null ? "" : "-" + Pre);

    /// <summary>For the screen: "1.0.0 베타 1".</summary>
    public string Display => Number.ToString(3) + (Pre is null ? "" : " " + Pre.Replace("beta", Loc.Get("version.beta")).Replace('.', ' '));

    /// <summary>The running program's version (InformationalVersion, e.g. 1.0.0-beta.1).</summary>
    public static AppVersion Current { get; } = ReadCurrent();

    static AppVersion ReadCurrent()
    {
#if DEBUG
        // Development builds only: pretend to be older so real releases show up as updates.
        if (TryParse(Environment.GetEnvironmentVariable("DDC_PRETEND_VERSION"), out var pretend)) return pretend;
#endif
        var asm = Assembly.GetEntryAssembly() ?? typeof(AppVersion).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParse(info, out var v)) return v;
        var n = asm.GetName().Version ?? new Version(0, 0, 0);
        return new(new Version(n.Major, n.Minor, Math.Max(0, n.Build)), null);
    }
}
