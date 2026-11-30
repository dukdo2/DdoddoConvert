using DdoddoConvert.Core.Update;

namespace DdoddoConvert.Tests;

public class UpdateTests
{
    static AppVersion V(string s) => AppVersion.TryParse(s, out var v) ? v : throw new ArgumentException(s);

    [Fact]
    public void VersionOrder()
    {
        Assert.True(V("1.0.0") > V("1.0.0-beta.9"));
        Assert.True(V("1.0.0-beta.10") > V("1.0.0-beta.9"));
        Assert.True(V("v1.0.1-beta.1") > V("1.0.0"));
        Assert.True(V("1.0.0-beta.2+abc") > V("1.0.0-beta.1"));
        Assert.Equal(0, V("v1.0.0").CompareTo(V("1.0.0")));
        Assert.False(AppVersion.TryParse("latest", out _));
        Assert.Equal("1.0.0 베타 1", V("1.0.0-beta.1").Display);
    }

    const string Json = """
    [
      { "tag_name": "v1.1.0-beta.1", "draft": false, "prerelease": true, "body": "",
        "assets": [ { "name": "DdoddoConvert-1.1.0-beta.1-setup.exe", "size": 10,
          "browser_download_url": "https://github.com/dukdo2/DdoddoConvert/releases/download/v1.1.0-beta.1/DdoddoConvert-1.1.0-beta.1-setup.exe",
          "digest": "sha256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" } ] },
      { "tag_name": "v1.0.0", "draft": false, "prerelease": false, "body": "",
        "assets": [ { "name": "DdoddoConvert-1.0.0-setup.exe", "size": 10,
          "browser_download_url": "https://github.com/dukdo2/DdoddoConvert/releases/download/v1.0.0/DdoddoConvert-1.0.0-setup.exe",
          "digest": "sha256:bbbb" } ] },
      { "tag_name": "v9.0.0", "draft": false, "prerelease": false, "body": "",
        "assets": [ { "name": "DdoddoConvert-9.0.0-setup.exe", "size": 10,
          "browser_download_url": "https://example.com/evil-setup.exe" } ] },
      { "tag_name": "v8.0.0", "draft": true, "prerelease": false, "body": "",
        "assets": [ { "name": "DdoddoConvert-8.0.0-setup.exe", "size": 10,
          "browser_download_url": "https://github.com/dukdo2/DdoddoConvert/releases/download/v8.0.0/DdoddoConvert-8.0.0-setup.exe" } ] },
      { "tag_name": "v7.0.0-beta.1", "draft": false, "prerelease": false, "body": "",
        "assets": [ { "name": "DdoddoConvert-7.0.0-beta.1-setup.exe", "size": 10,
          "browser_download_url": "https://github.com/dukdo2/DdoddoConvert/releases/download/v7.0.0-beta.1/x-setup.exe" } ] }
    ]
    """;

    [Fact]
    public void ReleaseListIsFiltered()
    {
        var list = UpdateService.ParseReleases(Json);
        // Only the official, published, correctly labelled releases.
        Assert.Equal(["v1.1.0-beta.1", "v1.0.0"], list.Select(r => r.Tag).OrderByDescending(t => t));
        Assert.Equal(new string('a', 64), list.First(r => r.Tag == "v1.1.0-beta.1").Sha256);
    }

    [Fact]
    public void BetaTakesBetasStableTakesStable()
    {
        var list = UpdateService.ParseReleases(Json);
        Assert.Equal("v1.1.0-beta.1", UpdateService.PickNewer(list, V("1.0.0-beta.1"))!.Tag);
        Assert.Null(UpdateService.PickNewer(list, V("1.0.0")));               // stable ignores betas
        Assert.Equal("v1.0.0", UpdateService.PickNewer(list, V("0.9.0"))!.Tag);
        Assert.Null(UpdateService.PickNewer(list, V("1.1.0-beta.1")));        // up to date
    }

    [Fact]
    public async Task RefusesFilesWithoutHashOrFromElsewhere()
    {
        var noHash = new ReleaseInfo(V("2.0.0"), "v2.0.0", "", "a-setup.exe",
            "https://github.com/dukdo2/DdoddoConvert/releases/download/v2.0.0/a-setup.exe", 1, null);
        await Assert.ThrowsAsync<UpdateException>(() => UpdateService.DownloadAsync(noHash));
        var elsewhere = noHash with { AssetUrl = "https://example.com/a-setup.exe", Sha256 = new string('a', 64) };
        await Assert.ThrowsAsync<UpdateException>(() => UpdateService.DownloadAsync(elsewhere));
    }
}
