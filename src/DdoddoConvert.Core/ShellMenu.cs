using Microsoft.Win32;

namespace DdoddoConvert.Core;

/// <summary>
/// The "또또변환기로 변환" entry of the Explorer right-click menu. It is written under the current user's
/// classes (HKCU\Software\Classes), so no administrator rights are needed, and only for the file types the
/// program can read. On Windows 11 the entry is under "Show more options".
/// </summary>
public static class ShellMenu
{
    public const string KeyName = "DdoddoConvert";
    internal static string Label => Loc.Get("shell.label");
    const string Root = @"Software\Classes\*\shell\" + KeyName;

    public static bool IsRegistered(string? subKeyRoot = null)
    {
        using var key = Registry.CurrentUser.OpenSubKey((subKeyRoot ?? Root) + @"\command");
        return key is not null;
    }

    /// <summary>The Explorer filter ("System.FileExtension:=.png OR ...") that limits the entry to files the program reads.</summary>
    internal static string AppliesTo() =>
        string.Join(" OR ", FormatCatalog.All.Where(FormatCatalog.IsInput).SelectMany(f => f.Extensions).Distinct()
            .Select(e => "System.FileExtension:=." + e));

    /// <summary>Adds the entry; <paramref name="subKeyRoot"/> is only for tests (another key under HKCU).</summary>
    public static void Register(string exePath, string? subKeyRoot = null)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKeyRoot ?? Root);
        key.SetValue("", Label);
        key.SetValue("MUIVerb", Label);
        key.SetValue("Icon", $"\"{exePath}\",0");
        key.SetValue("AppliesTo", AppliesTo());
        using var cmd = key.CreateSubKey("command");
        cmd.SetValue("", $"\"{exePath}\" \"%1\"");
    }

    public static void Unregister(string? subKeyRoot = null)
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(subKeyRoot ?? Root, throwOnMissingSubKey: false); }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>The program the entry starts, or null when there is none.</summary>
    public static string? RegisteredExe(string? subKeyRoot = null)
    {
        using var key = Registry.CurrentUser.OpenSubKey((subKeyRoot ?? Root) + @"\command");
        var cmd = key?.GetValue("") as string;
        if (cmd is null || !cmd.StartsWith('"')) return null;
        int end = cmd.IndexOf('"', 1);
        return end > 1 ? cmd[1..end] : null;
    }
}
