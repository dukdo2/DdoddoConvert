using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using DdoddoConvert.Core;

namespace DdoddoConvert.App;

/// <summary>
/// Text keys for XAML: <c>loc:L.Text="main.addFiles"</c> puts the text of that key into the element
/// (Content of a button, Text of a TextBlock or Run, Title of a window), <c>loc:L.Tip</c> its tooltip.
/// When the language changes, every element that is still alive gets its new text at once.
/// </summary>
public static class L
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached("Text", typeof(string), typeof(L), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty TipProperty =
        DependencyProperty.RegisterAttached("Tip", typeof(string), typeof(L), new PropertyMetadata(null, OnChanged));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);
    public static string? GetTip(DependencyObject d) => (string?)d.GetValue(TipProperty);
    public static void SetTip(DependencyObject d, string? value) => d.SetValue(TipProperty, value);

    static readonly List<WeakReference<DependencyObject>> Tracked = [];

    static L() => Loc.Changed += ApplyAll;

    static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        lock (Tracked)
        {
            if (!Tracked.Any(w => w.TryGetTarget(out var t) && ReferenceEquals(t, d))) Tracked.Add(new(d));
        }
        Apply(d);
    }

    static void ApplyAll()
    {
        List<DependencyObject> alive;
        lock (Tracked)
        {
            Tracked.RemoveAll(w => !w.TryGetTarget(out _));
            alive = Tracked.Select(w => w.TryGetTarget(out var t) ? t : null).OfType<DependencyObject>().ToList();
        }
        foreach (var d in alive) Apply(d);
    }

    static void Apply(DependencyObject d)
    {
        if (GetText(d) is { } key)
        {
            var text = SR.Get(key);
            switch (d)
            {
                case TextBlock t: t.Text = text; break;
                case Run r: r.Text = text; break;
                case Window w: w.Title = text; break;
                case ContentControl c: c.Content = text; break;
            }
        }
        if (GetTip(d) is { } tip && d is FrameworkElement fe) fe.ToolTip = SR.Get(tip);
    }
}
