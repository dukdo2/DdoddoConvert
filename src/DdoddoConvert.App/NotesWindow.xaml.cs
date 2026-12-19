using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using DdoddoConvert.Core.Update;

namespace DdoddoConvert.App;

/// <summary>
/// What changed in the versions just installed (same window as the other DDODDO PC programs):
/// the "## 바뀐 점" part of each release's notes, newest first.
/// </summary>
public partial class NotesWindow : Window
{
    NotesWindow()
    {
        InitializeComponent();
        ThemeManager.Attach(this);
    }

    public static void ShowInstalled(Window? owner, IReadOnlyList<ReleaseInfo> releases)
    {
        var w = new NotesWindow { Title = SR.Get("notes.title", releases[0].Version.Display) };
        if (owner is { IsVisible: true }) w.Owner = owner;
        else { w.WindowStartupLocation = WindowStartupLocation.CenterScreen; w.ShowInTaskbar = true; }

        bool several = releases.Count > 1;
        foreach (var r in releases)
        {
            if (several)
            {
                var head = new TextBlock { Margin = new Thickness(0, w.Notes.Children.Count == 0 ? 0 : 10, 0, 2) };
                head.Inlines.Add(new Run(r.Version.Display) { FontWeight = FontWeights.SemiBold });
                if (r.Published is { } p)
                    head.Inlines.Add(new Run("  " + p.ToLocalTime().ToString(SR.Get("notes.dateFormat"), Core.Loc.Culture)) { Foreground = (Brush)Application.Current.Resources["Muted"], FontSize = 12 });
                w.Notes.Children.Add(head);
            }
            AddMarkdown(w.Notes, UpdateService.ChangesSection(r.Notes));
        }
        w.ShowDialog();
    }

    /// <summary>Just enough Markdown for release notes: headings, "-"/"*" bullets, **bold**. Links show as text.</summary>
    internal static void AddMarkdown(Panel panel, string text)
    {
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0) continue;

            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) };
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith('#'))
            {
                tb.FontWeight = FontWeights.SemiBold;
                tb.Margin = new Thickness(0, 6, 0, 2);
                AddInlines(tb, trimmed.TrimStart('#').Trim());
            }
            else if (trimmed.StartsWith("- ") || trimmed.StartsWith("* "))
            {
                var indent = (line.Length - trimmed.Length) / 2;
                var grid = new Grid { Margin = new Thickness(4 + indent * 14, 1, 0, 1) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.Children.Add(new TextBlock { Text = "•", Margin = new Thickness(0, 0, 8, 0) });
                tb.Margin = new Thickness(0);
                AddInlines(tb, trimmed[2..].Trim());
                Grid.SetColumn(tb, 1);
                grid.Children.Add(tb);
                panel.Children.Add(grid);
                continue;
            }
            else
            {
                AddInlines(tb, trimmed);
            }
            panel.Children.Add(tb);
        }
    }

    static void AddInlines(TextBlock tb, string text)
    {
        // [text](url) -> text, `code` -> code
        text = Regex.Replace(text, @"\[([^\]]+)\]\([^)]*\)", "$1").Replace("`", "");
        var parts = text.Split("**");
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            tb.Inlines.Add(i % 2 == 1 ? new Bold(new Run(parts[i])) : new Run(parts[i]));
        }
    }

    void Ok_Click(object sender, RoutedEventArgs e) => Close();
}
