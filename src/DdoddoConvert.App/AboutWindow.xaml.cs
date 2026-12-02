using System.Diagnostics;
using System.IO;
using System.Windows;
using DdoddoConvert.Core;
using DdoddoConvert.Core.Update;

namespace DdoddoConvert.App;

/// <summary>Donation links. A null link hides its button; both null hides the section.</summary>
public static class SupportLinks
{
    /// <summary>KakaoPay money-transfer link. None yet, so its button stays hidden.</summary>
    public static readonly string? KakaoPay = null;
    public static readonly string? GitHubSponsors = "https://github.com/sponsors/dukdo2";
    public static bool Any => KakaoPay is not null || GitHubSponsors is not null;
}

/// <summary>Version, update, donation and links (same layout as the other DDODDO PC programs).</summary>
public partial class AboutWindow : Window
{
    const string ReportMail = "dukdo123@naver.com";   // the address the owner publishes for problem reports
    const string AuthorPageUrl = "https://github.com/dukdo2";
    readonly Func<Task<string>>? check;

    AboutWindow(Func<Task<string>>? check)
    {
        InitializeComponent();
        this.check = check;
        VersionText.Text = $"버전 {AppVersion.Current.Display} · 확장자를 안전하게 바꾸는 파일 변환 프로그램";
        UpdateNote.Text = UpdateService.IsInstalledCopy
            ? "새 버전이 나오면 자동으로 받아 두고, 창 위쪽 알림에서 한 번 눌러 설치합니다."
            : "압축 파일로 받은 프로그램입니다. 새 버전이 나오면 창 위쪽에 알림이 뜨고, 받으러 가기를 누르면 내려받는 곳이 열립니다.";
        KakaoButton.Visibility = SupportLinks.KakaoPay is null ? Visibility.Collapsed : Visibility.Visible;
        SponsorsButton.Visibility = SupportLinks.GitHubSponsors is null ? Visibility.Collapsed : Visibility.Visible;
        SupportBox.Visibility = SupportLinks.Any ? Visibility.Visible : Visibility.Collapsed;
        SupportButtons.Columns = SupportLinks.KakaoPay is not null && SupportLinks.GitHubSponsors is not null ? 2 : 1;
    }

    /// <param name="focusSupport">Opened from [♥ 후원]: put the keyboard focus on the donation buttons.</param>
    /// <param name="check">Runs an update check in the main window and returns a line to show here.</param>
    public static void Show(Window owner, bool focusSupport, Func<Task<string>>? check)
    {
        var w = new AboutWindow(check) { Owner = owner };
        if (focusSupport && SupportLinks.Any)
            w.Loaded += (_, _) => (SupportLinks.KakaoPay is not null ? w.KakaoButton : w.SponsorsButton).Focus();
        w.ShowDialog();
    }

    async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (check is null) return;
        CheckButton.IsEnabled = false;
        CheckResult.Text = "확인하는 중...";
        CheckResult.Text = await check();
        CheckButton.IsEnabled = true;
    }

    void Kakao_Click(object sender, RoutedEventArgs e) => OpenUrl(SupportLinks.KakaoPay);
    void Sponsors_Click(object sender, RoutedEventArgs e) => OpenUrl(SupportLinks.GitHubSponsors);
    void Repo_Click(object sender, RoutedEventArgs e) => OpenUrl(UpdateService.RepositoryUrl);
    void More_Click(object sender, RoutedEventArgs e) => OpenUrl(AuthorPageUrl);

    void License_Click(object sender, RoutedEventArgs e)
    {
        var local = Path.Combine(AppContext.BaseDirectory, "LICENSE.txt");
        OpenUrl(File.Exists(local) ? local : UpdateService.RepositoryUrl + "/blob/main/LICENSE.txt");
    }

    void Report_Click(object sender, RoutedEventArgs e)
    {
        var body = "어떤 파일을 어떤 형식으로 바꾸려 했는지 적어 주세요.\n\n";
        if (ErrorLog.FilePath is { } log && File.Exists(log))
            body += $"오류 기록 파일을 첨부해 주시면 원인을 찾는 데 도움이 됩니다. (파일 이름이 들어 있으니 확인 후 보내 주세요)\n{log}\n";
        OpenUrl($"mailto:{ReportMail}?subject={Uri.EscapeDataString($"[또또파일변환기 {AppVersion.Current}] 문제 신고")}&body={Uri.EscapeDataString(body)}");
    }

    void Log_Click(object sender, RoutedEventArgs e)
    {
        if (ErrorLog.FilePath is { } log && File.Exists(log))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{log}\"") { UseShellExecute = true });
        else
            MessageBox.Show(this, "아직 기록된 오류가 없습니다.", "또또파일변환기", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    System.Windows.Threading.DispatcherTimer? shareTimer;

    /// <summary>Copies the download page of the newest release, with a short confirmation.</summary>
    void Share_Click(object sender, RoutedEventArgs e)
    {
        bool ok = TryCopy(UpdateService.ShareUrl);
        ShareStatus.Text = ok ? "링크를 복사했어요" : "복사하지 못했어요";
        ShareStatus.Visibility = Visibility.Visible;
        shareTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        shareTimer.Stop();
        shareTimer.Tick -= HideShareStatus;
        shareTimer.Tick += HideShareStatus;
        shareTimer.Start();
    }

    void HideShareStatus(object? sender, EventArgs e)
    {
        shareTimer?.Stop();
        ShareStatus.Visibility = Visibility.Collapsed;
    }

    // The clipboard can be held by another program for a moment: try a few times.
    static bool TryCopy(string text)
    {
        for (int i = 0; i < 3; i++)
        {
            try { Clipboard.SetText(text); return true; }
            catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(60); }
        }
        return false;
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void OpenUrl(string? url)
    {
        if (url is null) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "링크를 열 프로그램이 없습니다.\n" + url, "또또파일변환기", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
