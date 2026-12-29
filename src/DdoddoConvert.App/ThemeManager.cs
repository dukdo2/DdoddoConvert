using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DdoddoConvert.Core;
using Microsoft.Win32;

namespace DdoddoConvert.App;

/// <summary>
/// Light, dark or follow-Windows colours for the whole program. The colours live in brushes in the application
/// resources. WPF freezes brushes kept there, so a theme change puts new brushes in their place: use them with
/// DynamicResource (or SetResourceReference), never StaticResource, or they keep the old colour. Code that holds
/// a brush takes the new one on <see cref="Changed"/>. The standard controls (boxes, check marks, scroll bars)
/// take the matching Fluent theme, and the title bars the matching dark setting of the window manager.
/// </summary>
public static class ThemeManager
{
    static readonly (string Key, string Light, string Dark)[] Palette =
    [
        ("Accent",      "#A82A6E", "#CC3F8E"),
        ("AccentHover", "#7A1650", "#E05AA5"),
        ("AccentSoft",  "#F8E8F1", "#3A1D2F"),
        ("Ink",         "#1F2328", "#E6EDF3"),
        ("Muted",       "#6E7781", "#9DA7B3"),
        ("Line",        "#D8DEE4", "#3B434D"),
        ("Panel",       "#F6F8FA", "#1D232B"),
        ("Surface",     "#FFFFFF", "#14181D"),
        ("Card",        "#FFFFFF", "#262D36"),
        ("Warn",        "#9A6700", "#D6A53A"),
        ("Bad",         "#CF222E", "#FF7B72"),
        ("Good",        "#1A7F37", "#3FB950"),
    ];

    static string mode = ThemeModes.System;
    static bool started;

    /// <summary>Whether the dark colours are in use now.</summary>
    public static bool IsDark { get; private set; }
    public static string Mode => mode;

    /// <summary>Raised after the colours changed (windows that colour things in code refresh themselves).</summary>
    public static event Action? Changed;

    /// <summary>Called once before the first window is made.</summary>
    public static void Start(string? savedMode)
    {
        mode = ThemeModes.Normalize(savedMode);
        var res = Application.Current.Resources;
        // Fresh brushes that can be changed later (brushes read from the XAML may be frozen).
        foreach (var (key, _, _) in Palette) res[key] = new SolidColorBrush();
        Recolor();
        if (started) return;
        started = true;
        // Windows changes its own setting: follow it while the choice is "system".
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (mode == ThemeModes.System && e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
                Application.Current?.Dispatcher.BeginInvoke(Recolor);
        };
    }

    /// <summary>Takes a new choice ("system", "light" or "dark") and applies it at once.</summary>
    public static void Set(string? newMode)
    {
        mode = ThemeModes.Normalize(newMode);
        Recolor();
    }

    static void Recolor()
    {
        bool dark = ThemeModes.IsDark(mode, SystemUsesDark);
        IsDark = dark;
        var res = Application.Current.Resources;
        foreach (var (key, light, darkColor) in Palette)
        {
            var color = (Color)ColorConverter.ConvertFromString(dark ? darkColor : light);
            if (res[key] is SolidColorBrush { IsFrozen: false } brush) brush.Color = color;
            else res[key] = new SolidColorBrush(color);
        }
        try
        {
#pragma warning disable WPF0001   // the Fluent theme switch is marked experimental
            Application.Current.ThemeMode = dark ? System.Windows.ThemeMode.Dark : System.Windows.ThemeMode.Light;
#pragma warning restore WPF0001
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.Xaml.XamlException or IOException) { }
        foreach (Window w in Application.Current.Windows) SetTitleBar(w);
        Changed?.Invoke();
    }

    /// <summary>Gives a window the dark or light title bar now and when it is shown.</summary>
    public static void Attach(Window window)
    {
        window.SourceInitialized += (_, _) => SetTitleBar(window);
        SetTitleBar(window);
    }

    static bool SystemUsesDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int i && i == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return false; }
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>DWMWA_USE_IMMERSIVE_DARK_MODE (20; 19 on Windows 10 before 20H1).</summary>
    static void SetTitleBar(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;   // not shown yet: SourceInitialized comes back here
        int on = IsDark ? 1 : 0;
        try
        {
            if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }
}
