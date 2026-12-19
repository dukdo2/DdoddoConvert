using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using DdoddoConvert.Core.Update;

namespace DdoddoConvert.App;

/// <summary>
/// Auto update: on start, look for a newer release on GitHub; when there is one, download and check it
/// in the background, then offer "지금 업데이트" (the program closes, installs, and opens again).
/// Nothing is installed without that click, and no failure interrupts the person.
/// </summary>
public partial class MainWindow
{
    enum BannerMode { None, ReadyToInstall, OpenReleasePage, JustUpdated }

    BannerMode banner;
    // The banner's texts are kept as functions, so they can be made again in another language.
    Func<string>? bannerText, bannerAction;
    string? downloadedSetup;
    bool checking;
    AppVersion? updatedFrom;

    static string StateDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DdoddoConvert");
    static string LastRunFile => Path.Combine(StateDir, "last-run-version.txt");

    void InitVersion()
    {
        var v = AppVersion.Current;
        Title = SR.Get(v.IsPrerelease ? "app.nameBeta" : "app.name");
        VersionText.Text = SR.Get("main.version", v.Display);
    }

    async Task StartupUpdateAsync()
    {
        // First start after an update: say so once.
        var current = AppVersion.Current;
        AppVersion? lastRun = null;
        try
        {
            if (File.Exists(LastRunFile) && AppVersion.TryParse(File.ReadAllText(LastRunFile), out var lr)) lastRun = lr;
            Directory.CreateDirectory(StateDir);
            File.WriteAllText(LastRunFile, current.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (lastRun is not null && lastRun < current)
        {
            updatedFrom = lastRun;
            ShowBanner(BannerMode.JustUpdated, () => SR.Get("upd.updated", current.Display), () => SR.Get("upd.seeChanges"));
            return;
        }
        if (Environment.GetEnvironmentVariable("DDC_NO_UPDATE") == "1") return;
        await CheckAsync(manual: false);
    }

    /// <summary>Looks for a newer version; returns a line for the About window (automatic checks ignore it).</summary>
    async Task<string> CheckAsync(bool manual)
    {
        if (checking) return SR.Get("upd.checking");
        checking = true;
        try
        {
            var release = await UpdateService.FindNewerAsync();
            if (release is null) return SR.Get("upd.latest", AppVersion.Current.Display);
            if (!UpdateService.IsInstalledCopy)
            {
                // A copy unpacked from the zip cannot be updated in place: point to the download page.
                ShowBanner(BannerMode.OpenReleasePage, () => SR.Get("upd.newBanner", release.Version.Display), () => SR.Get("upd.download"));
                return SR.Get("upd.newInfo", release.Version.Display);
            }
            downloadedSetup = await UpdateService.DownloadAsync(release);
            ShowBanner(BannerMode.ReadyToInstall,
                () => SR.Get("upd.readyBanner", release.Version.Display), () => SR.Get("upd.installNow"));
            return SR.Get("upd.readyInfo", release.Version.Display);
        }
        catch (Exception e) when (e is UpdateException or System.Text.Json.JsonException)
        {
            return manual ? e.Message : "";   // automatic checks stay silent and retry next start
        }
        finally
        {
            checking = false;
        }
    }
    void ShowBanner(BannerMode mode, Func<string> text, Func<string> action)
    {
        banner = mode;
        bannerText = text;
        bannerAction = action;
        BannerText.Text = text();
        BannerAction.Content = action();
        UpdateBanner.Visibility = Visibility.Visible;
    }

    void OnBannerLater(object sender, RoutedEventArgs e)
    {
        banner = BannerMode.None;
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    void OnBannerAction(object sender, RoutedEventArgs e)
    {
        switch (banner)
        {
            case BannerMode.ReadyToInstall when downloadedSetup is not null:
                if (cts is not null)
                {
                    StatusText.Text = SR.Get("upd.busy");
                    return;
                }
                try
                {
                    UpdateService.StartInstaller(downloadedSetup);
                    Application.Current.Shutdown();
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    StatusText.Text = SR.Get("upd.startFail");
                }
                break;
            case BannerMode.JustUpdated when updatedFrom is { } from:
                OnBannerLater(sender, e);
                _ = ShowWhatsNewAsync(from);
                break;
            case BannerMode.OpenReleasePage:
            case BannerMode.JustUpdated:
                OpenReleasePage();
                OnBannerLater(sender, e);
                break;
        }
    }

    static void OpenReleasePage() =>
        Process.Start(new ProcessStartInfo(UpdateService.ReleasesUrl) { UseShellExecute = true });

    /// <summary>"바뀐 점 보기" after an update: the notes of the versions just installed, in a window.</summary>
    async Task ShowWhatsNewAsync(AppVersion from)
    {
        List<ReleaseInfo> installed;
        try
        {
            Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
            installed = await UpdateService.GetInstalledSinceAsync(from);
        }
        catch (Exception ex) when (ex is UpdateException or System.Text.Json.JsonException)
        {
            Mouse.OverrideCursor = null;
            MessageBox.Show(this, SR.Get("upd.notesFail"), SR.Get("notes.caption"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Mouse.OverrideCursor = null;
        if (installed.Count > 0) NotesWindow.ShowInstalled(this, installed);
        else OpenReleasePage();
    }

    /// <summary>The banner is still showing in the old language: say it again.</summary>
    void RefreshBanner()
    {
        if (bannerText is null || bannerAction is null || UpdateBanner.Visibility != Visibility.Visible) return;
        BannerText.Text = bannerText();
        BannerAction.Content = bannerAction();
    }

    void OnAbout(object sender, RoutedEventArgs e) => AboutWindow.Show(this, focusSupport: false, () => CheckAsync(manual: true));
    void OnSupport(object sender, RoutedEventArgs e) => AboutWindow.Show(this, focusSupport: true, () => CheckAsync(manual: true));
}
