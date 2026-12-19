using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace DdoddoConvert.Core.Update;

/// <summary>A published release on GitHub that carries a setup file.</summary>
public sealed record ReleaseInfo(AppVersion Version, string Tag, string Notes, string AssetName, string AssetUrl, long AssetSize, string? Sha256)
{
    public DateTime? Published { get; init; }
}

public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Auto update. Reads the public release list of the official repository, downloads the newer
/// setup file, checks its SHA-256 against the value GitHub publishes, and starts it.
/// Nothing about the person or the PC is sent.
/// A beta program also takes beta releases; a stable program takes stable releases only.
/// </summary>
public static class UpdateService
{
    // Fixed on purpose: updates come from this repository only.
    const string ReleasesApi = "https://api.github.com/repos/dukdo2/DdoddoConvert/releases?per_page=30";
    const string DownloadPrefix = "https://github.com/dukdo2/DdoddoConvert/releases/download/";
    public const string RepositoryUrl = "https://github.com/dukdo2/DdoddoConvert";
    public const string ReleasesUrl = RepositoryUrl + "/releases";
    /// <summary>Shared by [공유하기]: always the newest regular release's download page.</summary>
    public const string ShareUrl = RepositoryUrl + "/releases/latest";

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        // GitHub's API rejects requests without a User-Agent. Only the program name and version.
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"DdoddoConvert/{AppVersion.Current.Number.ToString(3)}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>The newest release this program should move to, or null when up to date.</summary>
    public static async Task<ReleaseInfo?> FindNewerAsync(CancellationToken ct = default) =>
        PickNewer(await GetReleasesAsync(ct), AppVersion.Current);

    /// <summary>The releases installed by the last update (newer than <paramref name="from"/>, up to this version), newest first.</summary>
    public static async Task<List<ReleaseInfo>> GetInstalledSinceAsync(AppVersion from, CancellationToken ct = default)
    {
        // Screen tests only: release notes from a local file instead of GitHub (nothing is downloaded from it).
        if (Environment.GetEnvironmentVariable("DDC_TEST_RELEASES") is { Length: > 0 } local && File.Exists(local))
            return InstalledSince(ParseReleases(await File.ReadAllTextAsync(local, ct)), from, AppVersion.Current);
        return InstalledSince(await GetReleasesAsync(ct), from, AppVersion.Current);
    }

    public static List<ReleaseInfo> InstalledSince(IEnumerable<ReleaseInfo> releases, AppVersion from, AppVersion current) =>
        releases.Where(r => r.Version > from && r.Version <= current).OrderByDescending(r => r.Version).ToList();

    static async Task<List<ReleaseInfo>> GetReleasesAsync(CancellationToken ct)
    {
        string json;
        try { json = await Http.GetStringAsync(ReleasesApi, ct); }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new UpdateException(Loc.Get("update.checkFail"), e);
        }
        return ParseReleases(json);
    }

    static readonly string[] ChangesHeadings = ["바뀐 점", "What's changed", "What's new", "Changes"];

    /// <summary>The "## 바뀐 점" (or "## What's changed") section of release notes, or all of them when there is none.</summary>
    public static string ChangesSection(string notes)
    {
        var lines = notes.Replace("\r\n", "\n").Split('\n');
        int start = Array.FindIndex(lines, l => l.TrimStart().StartsWith("## ") && ChangesHeadings.Any(h => l.Contains(h, StringComparison.OrdinalIgnoreCase)));
        if (start < 0) return notes.Trim();
        var sb = new System.Text.StringBuilder();
        for (int i = start + 1; i < lines.Length && !lines[i].TrimStart().StartsWith("## "); i++)
            sb.AppendLine(lines[i]);
        var section = sb.ToString().Trim();
        return section.Length > 0 ? section : notes.Trim();
    }

    public static ReleaseInfo? PickNewer(IEnumerable<ReleaseInfo> releases, AppVersion current) =>
        releases.Where(r => r.Version > current && (current.IsPrerelease || !r.Version.IsPrerelease))
                .OrderByDescending(r => r.Version).FirstOrDefault();

    /// <summary>Reads GitHub's release list. Drafts and releases without an official setup file are left out.</summary>
    public static List<ReleaseInfo> ParseReleases(string json)
    {
        var list = new List<ReleaseInfo>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (Bool(r, "draft")) continue;
            var tag = Str(r, "tag_name") ?? "";
            if (!AppVersion.TryParse(tag, out var version)) continue;
            // GitHub's own pre-release flag must agree with the tag, so a mislabelled release is not taken.
            if (Bool(r, "prerelease") != version.IsPrerelease) continue;
            if (!r.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
            foreach (var a in assets.EnumerateArray())
            {
                var name = Str(a, "name") ?? "";
                var url = Str(a, "browser_download_url") ?? "";
                if (!name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (!url.StartsWith(DownloadPrefix, StringComparison.Ordinal)) continue;
                var digest = Str(a, "digest");
                var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                    ? digest["sha256:".Length..].ToLowerInvariant() : null;
                DateTime? published = DateTime.TryParse(Str(r, "published_at"), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var p) ? p : null;
                list.Add(new ReleaseInfo(version, tag, Str(r, "body") ?? "", name, url,
                    a.TryGetProperty("size", out var size) && size.TryGetInt64(out var n) ? n : 0, sha) { Published = published });
                break;
            }
        }
        return list;
    }

    static string UpdateDir => Path.Combine(Path.GetTempPath(), "DdoddoConvert", "update");

    /// <summary>Downloads the setup file (or reuses a verified earlier download) and checks its SHA-256.</summary>
    public static async Task<string> DownloadAsync(ReleaseInfo release, CancellationToken ct = default)
    {
        if (!release.AssetUrl.StartsWith(DownloadPrefix, StringComparison.Ordinal))
            throw new UpdateException(Loc.Get("update.notOfficial"));
        if (release.Sha256 is not { Length: 64 })
            throw new UpdateException(Loc.Get("update.noHash"));

        Directory.CreateDirectory(UpdateDir);
        var path = Path.Combine(UpdateDir, Path.GetFileName(release.AssetName));
        if (File.Exists(path) && await HashAsync(path) == release.Sha256) return path;

        try
        {
            using var response = await Http.GetAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                await input.CopyToAsync(output, ct);
            if (await HashAsync(path) != release.Sha256)
                throw new UpdateException(Loc.Get("update.hashMismatch"));
            return path;
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            TryDelete(path);
            throw new UpdateException(Loc.Get("update.downloadFail"), e);
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    static Task<string> HashAsync(string path) => Task.Run(() =>
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    });

    /// <summary>True when this copy was put in place by the setup file (so the setup file can update it).</summary>
    public static bool IsInstalledCopy => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    /// <summary>Starts the verified setup file; it closes this program, installs, and opens it again.</summary>
    public static void StartInstaller(string setupPath) =>
        Process.Start(new ProcessStartInfo(setupPath, "/SILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE") { UseShellExecute = true });

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
