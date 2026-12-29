using System.IO;
using System.Windows;
using System.Windows.Controls;
using DdoddoConvert.Core;

namespace DdoddoConvert.App;

/// <summary>Changing the language of the window (system / Korean / English) takes effect at once, without a restart.</summary>
public partial class MainWindow
{
    void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (applyingSettings || !IsLoaded) return;
        SaveSettings();
        Loc.Set(settings.Language);   // raises Loc.Changed (-> OnLanguageApplied) only when the language really differs
    }

    /// <summary>
    /// The texts written in XAML (<see cref="L"/>) are already new when this runs; this redoes the ones the
    /// code puts into the window: title, version, presets, hints, file kinds, the update banner and the Explorer menu.
    /// </summary>
    void OnLanguageApplied()
    {
        var selectedPreset = ((PresetBox.SelectedItem as ComboBoxItem)?.Tag as ConvertPreset)?.Name;
        InitVersion();
        FillPresets(selectedPreset);
        // A combo box shows a copy of its chosen item's text: choose again so it is read anew.
        applyingSettings = true;
        try
        {
            foreach (var box in new[] { ThemeBox, LanguageBox, SizeBox, QualityBox, VideoSizeBox, OrientationBox, FitBox, PaperBox, RotateBox })
            {
                int i = box.SelectedIndex;
                box.SelectedIndex = -1;
                box.SelectedIndex = i;
            }
        }
        finally { applyingSettings = false; }
        foreach (var r in rows) r.RefreshLanguage();
        RefreshBanner();
        StatusText.Text = "";
        Refresh();
        UpdateFolderOptions();

        // The entry in Explorer's right-click menu carries the program's name: write it in the new language.
        try
        {
            if (ShellMenu.IsRegistered() && Environment.ProcessPath is { } exe) ShellMenu.Register(exe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }
}
