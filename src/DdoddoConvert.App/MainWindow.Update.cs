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
    string? downloadedSetup;
    bool checking;
    AppVersion? updatedFrom;

    static string StateDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DdoddoConvert");
    static string LastRunFile => Path.Combine(StateDir, "last-run-version.txt");

    void InitVersion()
    {
        var v = AppVersion.Current;
        Title = v.IsPrerelease ? "또또파일변환기 (베타)" : "또또파일변환기";
        VersionText.Text = "버전 " + v.Display;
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
            ShowBanner(BannerMode.JustUpdated, $"또또파일변환기 {current.Display}(으)로 업데이트했습니다.", "바뀐 점 보기");
            return;
        }
        if (Environment.GetEnvironmentVariable("DDC_NO_UPDATE") == "1") return;
        await CheckAsync(manual: false);
    }

    /// <summary>Looks for a newer version; returns a line for the About window (automatic checks ignore it).</summary>
    async Task<string> CheckAsync(bool manual)
    {
        if (checking) return "이미 확인하는 중입니다.";
        checking = true;
        try
        {
            var release = await UpdateService.FindNewerAsync();
            if (release is null) return $"최신 버전입니다. ({AppVersion.Current.Display})";
            if (!UpdateService.IsInstalledCopy)
            {
                // A copy unpacked from the zip cannot be updated in place: point to the download page.
                ShowBanner(BannerMode.OpenReleasePage, $"새 버전 {release.Version.Display}이(가) 나왔습니다.", "받으러 가기");
                return $"새 버전 {release.Version.Display}이(가) 있습니다. 창 위쪽 알림을 확인해 주세요.";
            }
            downloadedSetup = await UpdateService.DownloadAsync(release);
            ShowBanner(BannerMode.ReadyToInstall,
                $"새 버전 {release.Version.Display}을(를) 받았습니다. 업데이트하면 프로그램이 잠시 닫혔다가 다시 열립니다.", "지금 업데이트");
            return $"새 버전 {release.Version.Display}을(를) 받았습니다. 창 위쪽 알림에서 업데이트할 수 있습니다.";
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
    void ShowBanner(BannerMode mode, string text, string action)
    {
        banner = mode;
        BannerText.Text = text;
        BannerAction.Content = action;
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
                    StatusText.Text = "바꾸는 중에는 업데이트할 수 없습니다. 끝난 뒤 다시 눌러 주세요.";
                    return;
                }
                try
                {
                    UpdateService.StartInstaller(downloadedSetup);
                    Application.Current.Shutdown();
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    StatusText.Text = "업데이트를 시작하지 못했습니다. 다음에 다시 시도합니다.";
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
            MessageBox.Show(this, "바뀐 점을 불러오지 못했습니다. 인터넷 연결을 확인해 주세요.", "바뀐 점", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Mouse.OverrideCursor = null;
        if (installed.Count > 0) NotesWindow.ShowInstalled(this, installed);
        else OpenReleasePage();
    }

    void OnAbout(object sender, RoutedEventArgs e) => AboutWindow.Show(this, focusSupport: false, () => CheckAsync(manual: true));
    void OnSupport(object sender, RoutedEventArgs e) => AboutWindow.Show(this, focusSupport: true, () => CheckAsync(manual: true));
}
