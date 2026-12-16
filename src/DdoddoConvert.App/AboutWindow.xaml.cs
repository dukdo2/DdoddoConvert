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
        ThemeManager.Attach(this);
        this.check = check;
        VersionText.Text = $"버전 {AppVersion.Current.Display} · 확장자를 안전하게 바꾸는 파일 변환 프로그램";
        UpdateNote.Text = UpdateService.IsInstalledCopy
            ? "새 버전이 나오면 자동으로 받아 두고, 창 위쪽 알림에서 한 번 눌러 설치합니다."
            : "압축 파일로 받은 프로그램입니다. 새 버전이 나오면 창 위쪽에 알림이 뜨고, 받으러 가기를 누르면 내려받는 곳이 열립니다.";
        KakaoButton.Visibility = SupportLinks.KakaoPay is null ? Visibility.Collapsed : Visibility.Visible;
        SponsorsButton.Visibility = SupportLinks.GitHubSponsors is null ? Visibility.Collapsed : Visibility.Visible;
        SupportBox.Visibility = SupportLinks.Any ? Visibility.Visible : Visibility.Collapsed;
        SupportButtons.Columns = SupportLinks.KakaoPay is not null && SupportLinks.GitHubSponsors is not null ? 2 : 1;
        ShowShellMenuState();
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
        OpenUrl($"mailto:{ReportMail}?subject={Uri.EscapeDataString($"[또또변환기 {AppVersion.Current}] 문제 신고")}&body={Uri.EscapeDataString(body)}");
    }

    void Log_Click(object sender, RoutedEventArgs e)
    {
        if (ErrorLog.FilePath is { } log && File.Exists(log))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{log}\"") { UseShellExecute = true });
        else
            MessageBox.Show(this, "아직 기록된 오류가 없습니다.", "또또변환기", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ---------- Explorer right-click menu ----------

    bool loadingShellMenu;

    void ShowShellMenuState()
    {
        loadingShellMenu = true;
        try { ShellMenuBox.IsChecked = ShellMenu.IsRegistered(); }
        finally { loadingShellMenu = false; }
    }

    void ShellMenu_Changed(object sender, RoutedEventArgs e)
    {
        if (loadingShellMenu) return;
        try
        {
            if (ShellMenuBox.IsChecked == true)
            {
                var exe = Environment.ProcessPath;
                if (exe is null) throw new InvalidOperationException();
                ShellMenu.Register(exe);
            }
            else ShellMenu.Unregister();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or IOException)
        {
            ErrorLog.Write("탐색기 메뉴 설정", ex);
            MessageBox.Show(this, "탐색기 메뉴를 바꾸지 못했습니다.", "또또변환기", MessageBoxButton.OK, MessageBoxImage.Information);
            ShowShellMenuState();
        }
    }

    // ---------- share: copy the link, tell it in a floating pill ----------

    System.Windows.Media.Animation.Storyboard? toastStory;

    /// <summary>Copies the download page of the newest release, with a short confirmation.</summary>
    void Share_Click(object sender, RoutedEventArgs e) => ShowShareToast(TryCopy(UpdateService.ShareUrl));

    /// <summary>Fades in (150 ms), stays 2 seconds, fades out (250 ms). A new click starts it over.</summary>
    void ShowShareToast(bool ok)
    {
        toastStory?.Stop(ShareToast);
        var (back, edge, text, icon) = ShareToastColors(ok, ThemeManager.IsDark);
        ShareToast.Background = new System.Windows.Media.SolidColorBrush(back);
        ShareToast.BorderBrush = new System.Windows.Media.SolidColorBrush(edge);
        ShareToastText.Foreground = new System.Windows.Media.SolidColorBrush(text);
        ShareToastIcon.Text = ok ? "✓" : "✕";
        ShareToastIcon.Foreground = new System.Windows.Media.SolidColorBrush(icon);
        ShareToastText.Text = ok ? "링크를 복사했어요" : "복사하지 못했어요";
        ShareToast.Visibility = Visibility.Visible;

        static System.Windows.Media.Animation.LinearDoubleKeyFrame Key(double value, double ms) => new(value, TimeSpan.FromMilliseconds(ms));
        var story = new System.Windows.Media.Animation.Storyboard();
        var fade = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(Key(0, 0));
        fade.KeyFrames.Add(Key(1, 150));
        fade.KeyFrames.Add(Key(1, 2150));
        fade.KeyFrames.Add(Key(0, 2400));
        System.Windows.Media.Animation.Storyboard.SetTarget(fade, ShareToast);
        System.Windows.Media.Animation.Storyboard.SetTargetProperty(fade, new PropertyPath(OpacityProperty));
        var slide = new System.Windows.Media.Animation.DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(150));
        System.Windows.Media.Animation.Storyboard.SetTarget(slide, ShareToast);
        System.Windows.Media.Animation.Storyboard.SetTargetProperty(slide, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.Y)"));
        story.Children.Add(fade);
        story.Children.Add(slide);
        story.Completed += (_, _) =>
        {
            if (toastStory != story) return;   // replaced by a newer one
            ShareToast.Visibility = Visibility.Collapsed;
        };
        toastStory = story;
        story.Begin(ShareToast, true);
    }

    /// <summary>
    /// Pill, border, text and mark colours. Light window: the dark pill (#EB1F2328 / #EB9A1B24) with white text.
    /// Dark window: the pill would melt into the window, so it turns light (#EBE6EDF3 / #EBFFE1E3) with dark text.
    /// </summary>
    internal static (System.Windows.Media.Color Back, System.Windows.Media.Color Edge, System.Windows.Media.Color Text, System.Windows.Media.Color Icon) ShareToastColors(bool ok, bool darkWindow)
    {
        static System.Windows.Media.Color C(byte a, byte r, byte g, byte b) => System.Windows.Media.Color.FromArgb(a, r, g, b);
        if (!darkWindow)
            return ok
                ? (C(0xEB, 0x1F, 0x23, 0x28), C(0x33, 0xFF, 0xFF, 0xFF), C(0xFF, 0xFF, 0xFF, 0xFF), C(0xFF, 0x4A, 0xDE, 0x80))
                : (C(0xEB, 0x9A, 0x1B, 0x24), C(0x33, 0xFF, 0xFF, 0xFF), C(0xFF, 0xFF, 0xFF, 0xFF), C(0xFF, 0xFF, 0xFF, 0xFF));
        return ok
            ? (C(0xEB, 0xE6, 0xED, 0xF3), C(0x55, 0xFF, 0xFF, 0xFF), C(0xFF, 0x1F, 0x23, 0x28), C(0xFF, 0x1A, 0x7F, 0x37))
            : (C(0xEB, 0xFF, 0xE1, 0xE3), C(0x55, 0xFF, 0xFF, 0xFF), C(0xFF, 0x5A, 0x0F, 0x16), C(0xFF, 0xCF, 0x22, 0x2E));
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
            MessageBox.Show(this, "링크를 열 프로그램이 없습니다.\n" + url, "또또변환기", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
