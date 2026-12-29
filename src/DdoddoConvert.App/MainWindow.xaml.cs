using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;
using Microsoft.Win32;

namespace DdoddoConvert.App;

public sealed class FileRow(DetectedFile file) : INotifyPropertyChanged
{
    public DetectedFile File { get; } = file;
    public string Path => File.Path;
    public string Name => System.IO.Path.GetFileName(File.Path);
    public string Kind => File.Format!.Category == Category.Document && File.Format.Id is not ("pdf" or "txt" or "rtf" or "csv")
        ? SR.Get("row.docKind", FormatCatalog.FamilyName(File.Format.Family), File.Format.Name)
        : $"{FormatCatalog.CategoryName(File.Format.Category)} · {File.Format.Name}";
    public string Size => FormatSize(File.SizeBytes);
    public string Warning => File.ExtensionMismatch ? SR.Get("row.mismatch", File.NamedFormat!.Name, File.Format!.Name) : "";

    string status = "";
    public string Status { get => status; set { status = value; On(); On(nameof(StatusVisibility)); } }
    public Visibility StatusVisibility => status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    Brush statusBrush = Brushes.Gray;
    public Brush StatusBrush { get => statusBrush; set { statusBrush = value; On(); } }
    bool canRemove = true;
    public bool CanRemove { get => canRemove; set { canRemove = value; On(); } }
    public string? Output { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    void On([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));

    /// <summary>The kind and the warning are texts: ask the list to read them again after a language change.</summary>
    public void RefreshLanguage() { On(nameof(Kind)); On(nameof(Warning)); }

    static string FormatSize(long b) => b switch
    {
        < 1024 => $"{b} B",
        < 1024 * 1024 => $"{b / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{b / 1024.0 / 1024:0.#} MB",
        _ => $"{b / 1024.0 / 1024 / 1024:0.##} GB",
    };
}

public partial class MainWindow : Window
{
    readonly Converter converter = new();
    readonly FileBatch batch = new();
    readonly ObservableCollection<FileRow> rows = [];
    Category? category;
    string? otherFolder;
    string? lastOutputFolder;
    CancellationTokenSource? cts;
    // Where each file sits inside a dropped folder, to rebuild the same folders when saving elsewhere.
    readonly Dictionary<string, string?> relFolders = new(StringComparer.OrdinalIgnoreCase);
    readonly AppSettings settings;
    bool applyingSettings;
    readonly Stopwatch clock = new();
    // Status colours looked up once. A theme change replaces the brushes: the cache and the rows take the new ones.
    Brush goodBrush = Brushes.Green, badBrush = Brushes.Red, mutedBrush = Brushes.Gray;
    bool detecting;

    enum PdfTool { Merge, Split, Extract, Rotate }

    static string SettingsFile => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DdoddoConvert", "settings.json");

    public MainWindow()
    {
        InitializeComponent();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized && cts is null) Converter.TrimIdleMemory();
        };
        Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height));   // small screens
        settings = App.CaptureScreenshotPath is null ? AppSettings.Load(SettingsFile) : new AppSettings();
        if (App.CaptureScreenshotPath is not null)
        {
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -10000;
            Top = -10000;
        }
        ThemeManager.Attach(this);
        CacheStatusBrushes();
        ThemeManager.Changed += CacheStatusBrushes;
        // The model download and loading take a while the first time: say so.
        BackgroundRemover.Notice += text => Dispatcher.BeginInvoke(() => { if (cts is not null) StatusText.Text = text; });
        FileList.ItemsSource = rows;
        rows.CollectionChanged += OnRowsChanged;
        OtherFolder.Unchecked += (_, _) => UpdateFolderOptions();
        ApplySettings();
        FillPresets();
        Loaded += async (_, _) =>
        {
            if (App.CaptureScreenshotPath is { } capturePath)
            {
                UpdateBanner.Visibility = Visibility.Collapsed;
                try
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        UpdateLayout();
                        var width = Math.Max(1, (int)Math.Ceiling(ActualWidth));
                        var height = Math.Max(1, (int)Math.Ceiling(ActualHeight));
                        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(this);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        var fullPath = System.IO.Path.GetFullPath(capturePath);
                        var folder = System.IO.Path.GetDirectoryName(fullPath);
                        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                        using var stream = File.Create(fullPath);
                        encoder.Save(stream);
                    });
                    Application.Current.Shutdown(0);
                }
                catch (Exception)
                {
                    Application.Current.Shutdown(1);
                }
                return;
            }

            var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
            if (args.Length > 0) AddFiles(args);
            StartPendingTimer();
            await StartupUpdateAsync();
        };
        InitVersion();
        Loc.Changed += OnLanguageApplied;
        Refresh();
    }

    void CacheStatusBrushes()
    {
        var (good, bad, muted) = (goodBrush, badBrush, mutedBrush);
        goodBrush = (Brush)FindResource("Good");
        badBrush = (Brush)FindResource("Bad");
        mutedBrush = (Brush)FindResource("Muted");
        foreach (var r in rows)
            r.StatusBrush = r.StatusBrush == good ? goodBrush : r.StatusBrush == bad ? badBrush : r.StatusBrush == muted ? mutedBrush : r.StatusBrush;
    }

    /// <summary>Adds the files other copies of the program passed on (several files chosen in Explorer's right-click menu).</summary>
    void StartPendingTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) =>
        {
            if (cts is not null) return;   // not while converting
            var files = App.TakePending();
            if (files.Count == 0) return;
            AddFiles(files);
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        };
        timer.Start();
    }

    // ---------- remembered choices ----------

    void ApplySettings()
    {
        applyingSettings = true;
        try
        {
            // Kept while its drive is there; a folder that is gone is made again when saving.
            if (settings.OtherFolder is { } f && System.IO.Path.GetPathRoot(f) is { Length: > 0 } drive && Directory.Exists(drive))
            {
                otherFolder = f;
                FolderText.Text = f;
                if (settings.UseOtherFolder) OtherFolder.IsChecked = true;
            }
            KeepFoldersBox.IsChecked = settings.KeepFolders;
            CombinePdf.IsChecked = settings.CombinePdf;
            Select(SizeBox, settings.ImageMaxSide.ToString());
            Select(QualityBox, settings.ImageQuality);
            StripBox.IsChecked = settings.StripMetadata;
            RemoveBgBox.IsChecked = settings.RemoveBackground;
            Select(ThemeBox, ThemeModes.Normalize(settings.ThemeMode));
            Select(LanguageBox, Loc.Normalize(settings.Language));
            converter.ImageOptions = settings.ToImageOptions();
            Select(VideoSizeBox, settings.VideoSize);
            converter.VideoOptions = settings.ToVideoOptions();
            Select(OrientationBox, settings.PageOrientation);
            Select(FitBox, settings.PageFit);
            Select(PaperBox, settings.PaperSize);
            OpenFolderBox.IsChecked = settings.OpenOutputFolder;
            converter.PageOptions = settings.ToPageOptions();
        }
        finally { applyingSettings = false; }

        static void Select(ComboBox box, string tag) =>
            box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? box.Items[0];
    }

    void SaveSettings()
    {
        settings.OtherFolder = otherFolder;
        settings.UseOtherFolder = OtherFolder.IsChecked == true && otherFolder is not null;
        settings.KeepFolders = KeepFoldersBox.IsChecked == true;
        settings.CombinePdf = CombinePdf.IsChecked == true;
        settings.ImageMaxSide = int.TryParse((SizeBox.SelectedItem as ComboBoxItem)?.Tag as string, out var side) ? side : 0;
        settings.ImageQuality = (QualityBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "high";
        settings.StripMetadata = StripBox.IsChecked == true;
        settings.RemoveBackground = RemoveBgBox.IsChecked == true;
        settings.ThemeMode = ThemeModes.Normalize((ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string);
        settings.Language = Loc.Normalize((LanguageBox.SelectedItem as ComboBoxItem)?.Tag as string);
        settings.VideoSize = (VideoSizeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "keep";
        settings.PageOrientation = (OrientationBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "keep";
        settings.PageFit = (FitBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "keep";
        settings.PaperSize = (PaperBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "keep";
        settings.OpenOutputFolder = OpenFolderBox.IsChecked == true;
        if (category is { } c && SelectedTarget is { } t) settings.LastTarget[c.ToString()] = t.Id;
        settings.Save(SettingsFile);
    }

    void OnImageOptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (applyingSettings || !IsLoaded) return;
        SaveSettings();
        converter.ImageOptions = settings.ToImageOptions();
        Refresh();   // with a size or quality set, the same format can be chosen too
    }

    void OnImageCheckChanged(object sender, RoutedEventArgs e)
    {
        if (applyingSettings || !IsLoaded) return;
        SaveSettings();
        converter.ImageOptions = settings.ToImageOptions();
        Refresh();   // removing hidden data also works for the same format
    }

    void OnOpenFolderOptionChanged(object sender, RoutedEventArgs e)
    {
        if (applyingSettings || !IsLoaded) return;
        SaveSettings();
    }

    // ---------- presets ----------

    void FillPresets(string? select = null)
    {
        applyingSettings = true;
        try
        {
            PresetBox.Items.Clear();
            PresetBox.Items.Add(new ComboBoxItem { Content = SR.Get("preset.pick"), Tag = null });
            foreach (var p in ConvertPreset.BuiltIn) PresetBox.Items.Add(new ComboBoxItem { Content = SR.Get("preset.recommended", p.DisplayName), Tag = p });
            foreach (var p in settings.Presets) PresetBox.Items.Add(new ComboBoxItem { Content = SR.Get("preset.mine", p.Name), Tag = p });
            PresetBox.SelectedItem = PresetBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (i.Tag as ConvertPreset)?.Name == select) ?? PresetBox.Items[0];
            PresetDeleteButton.IsEnabled = IsUserPreset(PresetBox.SelectedItem);
        }
        finally { applyingSettings = false; }
    }

    bool IsUserPreset(object? item) => (item as ComboBoxItem)?.Tag is ConvertPreset p && settings.Presets.Contains(p);

    void OnPresetPicked(object sender, SelectionChangedEventArgs e)
    {
        if (applyingSettings || !IsLoaded) return;
        PresetDeleteButton.IsEnabled = IsUserPreset(PresetBox.SelectedItem);
        if ((PresetBox.SelectedItem as ComboBoxItem)?.Tag is not ConvertPreset p) return;
        p.ApplyTo(settings);
        ApplySettings();
        converter.ImageOptions = settings.ToImageOptions();
        converter.VideoOptions = settings.ToVideoOptions();
        converter.PageOptions = settings.ToPageOptions();
        Refresh();
        var chip = Chips.FirstOrDefault(c => c.Tag is FileFormat f && f.Id == p.Target);
        if (chip is not null) chip.IsChecked = true;
        else if (p.Target is not null && rows.Count > 0) StatusText.Text = SR.Get("preset.optionsOnly", p.DisplayName);
        SaveSettings();
    }

    void OnPresetSave(object sender, RoutedEventArgs e)
    {
        var name = AskName();
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (ConvertPreset.BuiltIn.Any(b => b.HasName(name))) name += SR.Get("preset.mineSuffix");
        SaveSettings();
        settings.SavePreset(name, SelectedTarget?.Id);
        settings.Save(SettingsFile);
        FillPresets(name);
        StatusText.Text = SR.Get("preset.saved", name);
    }

    void OnPresetDelete(object sender, RoutedEventArgs e)
    {
        if ((PresetBox.SelectedItem as ComboBoxItem)?.Tag is not ConvertPreset p || !IsUserPreset(PresetBox.SelectedItem)) return;
        settings.DeletePreset(p.Name);
        settings.Save(SettingsFile);
        FillPresets();
        StatusText.Text = SR.Get("preset.deleted", p.Name);
    }

    /// <summary>A small box asking for the preset name.</summary>
    string? AskName()
    {
        var box = new TextBox { MinWidth = 260, Padding = new Thickness(4, 3, 4, 3), MaxLength = 30 };
        var ok = new Button { Content = SR.Get("dlg.save"), IsDefault = true, Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = SR.Get("main.cancel"), IsCancel = true, Padding = new Thickness(16, 4, 16, 4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(18, 18, 18, 18) };
        panel.Children.Add(new TextBlock { Text = SR.Get("dlg.presetName"), Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        var dlg = new Window
        {
            Title = SR.Get("dlg.presetTitle"), Content = panel, SizeToContent = SizeToContent.WidthAndHeight, Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
        };
        dlg.SetResourceReference(BackgroundProperty, "Card");
        dlg.SetResourceReference(ForegroundProperty, "Ink");
        ok.Click += (_, _) => dlg.DialogResult = true;
        dlg.Loaded += (_, _) => box.Focus();
        return dlg.ShowDialog() == true ? box.Text : null;
    }

    void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (applyingSettings || !IsLoaded) return;
        SaveSettings();
        ThemeManager.Set(settings.ThemeMode);
    }

    void OnVideoOptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (applyingSettings || !IsLoaded) return;
        SaveSettings();
        converter.VideoOptions = settings.ToVideoOptions();
        Refresh();   // with a smaller size, the same format can be chosen too
    }

    void OnPageOptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (applyingSettings || !IsLoaded) return;
        SaveSettings();
        converter.PageOptions = settings.ToPageOptions();
    }

    void OnPagesChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) UpdateNote();
    }

    void UpdateFolderOptions()
    {
        KeepFoldersBox.Visibility = OtherFolder.IsChecked == true && relFolders.Values.Any(v => v is not null)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- adding files ----------

    void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && cts is null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (cts is null && e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddFiles(paths);
    }

    /// <summary>A category tab only opens the file picker on that kind; what is added decides the category.</summary>
    void OnCategoryClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (cts is null && sender is Border { Tag: string tag } && Enum.TryParse<Category>(tag, out var c))
            OpenPicker(c);
    }

    void OnAddFiles(object sender, RoutedEventArgs e) => OpenPicker(category);

    void OpenPicker(Category? focus)
    {
        static string Pattern(Category c) => string.Join(";",
            FormatCatalog.All.Where(f => f.Category == c && FormatCatalog.IsInput(f)).SelectMany(f => f.Extensions).Select(x => "*." + x));
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Title = SR.Get("dlg.pickFiles"),
            Filter = SR.Get("dlg.filterAll") + "|" + string.Join(";", Enum.GetValues<Category>().Select(Pattern)) +
                     "|" + FormatCatalog.CategoryName(Category.Image) + "|" + Pattern(Category.Image) +
                     "|" + FormatCatalog.CategoryName(Category.Audio) + "|" + Pattern(Category.Audio) +
                     "|" + FormatCatalog.CategoryName(Category.Video) + "|" + Pattern(Category.Video) +
                     "|" + FormatCatalog.CategoryName(Category.Document) + "|" + Pattern(Category.Document) +
                     "|" + SR.Get("dlg.filterEvery") + "|*.*",
            // 1 = all supported, then image, audio, video, document in enum order
            FilterIndex = focus is null ? 1 : (int)focus.Value + 2,
        };
        if (dlg.ShowDialog(this) == true) AddFiles(dlg.FileNames);
    }

    /// <summary>Searches folders and reads the file types away from the window's thread, then adds the rows.</summary>
    async void AddFiles(IEnumerable<string> paths)
    {
        var given = paths.ToList();
        if (given.Count == 0) return;
        // Another drop is still being examined: take this one right after it.
        while (detecting) await Task.Delay(50);
        if (cts is not null) return;
        detecting = true;
        InputFiles.Expanded expanded;
        List<(InputFile File, DetectedFile Found)> detected;
        try
        {
            StatusText.Text = SR.Get("status.detecting");
            Cursor = System.Windows.Input.Cursors.AppStarting;
            (expanded, detected) = await Task.Run(() =>
            {
                var e = InputFiles.Expand(given);
                return (e, e.Files.Select(f => (File: f, Found: FormatDetector.Detect(f.Path))).ToList());
            });
        }
        catch (Exception ex)   // async void: nothing may escape
        {
            StatusText.Text = ex.Message;
            return;
        }
        finally
        {
            Cursor = null;
            detecting = false;
        }
        AddDetected(expanded, detected);
    }

    void AddDetected(InputFiles.Expanded expanded, List<(InputFile File, DetectedFile Found)> detected)
    {
        // A dropped folder: the most common kind of file in it wins (a folder of photos with one text file).
        Category? prefer = expanded.HadFolder
            ? detected.Where(x => x.Found.Format is not null).GroupBy(x => x.Found.Format!.Category)
                      .OrderByDescending(g => g.Count()).Select(g => (Category?)g.Key).FirstOrDefault()
            : null;

        var result = batch.Add(detected.Select(x => x.Found), prefer);
        // The kind of the files just brought in always wins, whatever tab or files were there before.
        if (result.SwitchedFrom is not null) { rows.Clear(); relFolders.Clear(); }
        category = batch.Category;
        var added = result.Added.ToHashSet();
        foreach (var x in detected.Where(x => added.Contains(x.Found))) relFolders[x.Found.Path] = x.File.RelativeFolder;
        foreach (var d in result.Added) AddRow(new FileRow(d));
        Refresh();
        UpdateFolderOptions();

        // Files from inside folders are only counted; files dropped one by one are named.
        bool InFolder(DetectedFile d) => detected.Any(x => ReferenceEquals(x.Found, d) && x.File.RelativeFolder is not null);
        var status = new List<string>();
        if (result.SwitchedFrom is { } old)
            status.Add(SR.Get("status.switched", SR.Kind(category!.Value), SR.Kind(old), result.Removed));
        int folderSkipped = result.OtherKind.Count(InFolder) + result.Unsupported.Count(InFolder);
        if (expanded.HadFolder)
            status.Add(SR.Get("status.folderAdded", SR.Kind(category ?? Category.Image), result.Added.Count(InFolder)) +
                       (folderSkipped > 0 ? SR.Get("status.folderSkipped", folderSkipped) : ""));
        if (expanded.Truncated) status.Add(SR.Get("status.truncated", InputFiles.Limit));
        StatusText.Text = string.Join(" ", status);

        var otherKind = result.OtherKind.Where(d => !InFolder(d)).Select(d => System.IO.Path.GetFileName(d.Path)).ToList();
        var unsupported = result.Unsupported.Where(d => !InFolder(d)).Select(d => $"{System.IO.Path.GetFileName(d.Path)}: {d.Error}").ToList();
        var msg = new List<string>();
        if (otherKind.Count > 0)
            msg.Add(SR.Get("dlg.otherKind", SR.Kind(category!.Value)) + "\n- " +
                    string.Join("\n- ", otherKind.Take(10)) + (otherKind.Count > 10 ? SR.Get("dlg.andMore", otherKind.Count - 10) : ""));
        if (unsupported.Count > 0)
            msg.Add(SR.Get("dlg.notAdded") + "\n- " + string.Join("\n- ", unsupported.Take(10)) +
                    (unsupported.Count > 10 ? SR.Get("dlg.andMore", unsupported.Count - 10) : ""));
        if (msg.Count > 0) MessageBox.Show(this, string.Join("\n\n", msg), SR.Get("app.name"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void OnRemove(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is FileRow r) { batch.Remove(r.Path); relFolders.Remove(r.Path); rows.Remove(r); UpdateFolderOptions(); }
    }

    void OnClear(object sender, RoutedEventArgs e) { batch.Clear(); relFolders.Clear(); rows.Clear(); UpdateFolderOptions(); StatusText.Text = ""; }

    void OnRowDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (FileList.SelectedItem is FileRow r)
            ShowInExplorer(r.Output ?? r.Path);
    }

    // ---------- state ----------

    IEnumerable<RadioButton> Chips => TargetPanel.Children.OfType<RadioButton>()
        .Concat(CrossPanel.Children.OfType<RadioButton>()).Concat(PdfPanel.Children.OfType<RadioButton>());

    FileFormat? SelectedTarget => Chips.FirstOrDefault(b => b.IsChecked == true)?.Tag as FileFormat;
    PdfTool? SelectedTool => Chips.FirstOrDefault(b => b.IsChecked == true)?.Tag is PdfTool t ? t : null;
    bool AllPdf => rows.Count > 0 && rows.All(r => r.File.Format!.Id == "pdf");

    void Refresh()
    {
        if (rows.Count == 0) { category = null; movedByHand = false; }
        bool hasFiles = rows.Count > 0;
        EmptyState.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        ListPanel.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = hasFiles ? SR.Get("status.count", rows.Count) : "";
        UpdateMoveButtons();

        foreach (var b in new[] { CatImage, CatAudio, CatVideo, CatDoc })
        {
            bool on = category?.ToString() == (string)b.Tag;
            b.SetResourceReference(Border.BackgroundProperty, on ? "AccentSoft" : "Card");
            b.SetResourceReference(Border.BorderBrushProperty, on ? "Accent" : "Line");
            (b.Child as TextBlock)?.SetResourceReference(TextBlock.ForegroundProperty, on ? "Accent" : "Muted");
        }
        CategoryHint.Text = category switch
        {
            null => SR.Get("hint.auto"),
            Category.Document when rows.Select(r => r.File.Format!.Family).Distinct().Count() > 1
                => SR.Get("hint.mixedDocs"),
            Category.Audio or Category.Video when !converter.HasFfmpeg
                => SR.Get("hint.noFfmpeg", SR.Kind(category.Value)),
            _ => SR.Get("hint.kind", SR.Kind(category.Value)),
        };

        // Rebuild the chips, keeping the choice if it is still possible (else the one used last time for this kind).
        var keep = SelectedTarget;
        var keepTool = SelectedTool;
        string? remembered = keep is null && keepTool is null && category is { } cat
            && settings.LastTarget.TryGetValue(cat.ToString(), out var last) ? last : null;
        TargetPanel.Children.Clear();
        CrossPanel.Children.Clear();
        PdfPanel.Children.Clear();
        var targets = hasFiles ? converter.CommonTargets(rows.Select(r => r.File)) : [];
        foreach (var t in targets)
        {
            var chip = new RadioButton
            {
                Content = t.Name,
                Tag = t,
                GroupName = "target",
                Style = (Style)FindResource("Chip"),
                IsChecked = t == keep || t.Id == remembered,
                ToolTip = rows.Any(r => r.File.Format == t) ? SR.Get("chip.sameFormat") : null,
            };
            chip.Checked += (_, _) => UpdateNote();
            // Same kind first; documents-as-pictures and pictures-as-documents on their own line.
            (t.Category == category ? TargetPanel : CrossPanel).Children.Add(chip);
        }
        if (AllPdf)
        {
            var tools = new List<(PdfTool Tool, string Text, string Tip)>();
            if (rows.Count > 1) tools.Add((PdfTool.Merge, SR.Get("tool.merge"), SR.Get("tool.mergeTip")));
            tools.Add((PdfTool.Split, SR.Get("tool.split"), SR.Get("tool.splitTip")));
            tools.Add((PdfTool.Extract, SR.Get("tool.extract"), SR.Get("tool.extractTip")));
            tools.Add((PdfTool.Rotate, SR.Get("tool.rotate"), SR.Get("tool.rotateTip")));
            foreach (var (tool, text, tip) in tools)
            {
                var chip = new RadioButton
                {
                    Content = text, Tag = tool, GroupName = "target", Style = (Style)FindResource("Chip"),
                    IsChecked = keepTool == tool, ToolTip = tip,
                };
                chip.Checked += (_, _) =>
                {
                    UpdateNote();
                    Dispatcher.BeginInvoke(() => NoteText.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
                };
                PdfPanel.Children.Add(chip);
            }
        }
        PdfSection.Visibility = PdfPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CrossSection.Visibility = CrossPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CrossLabel.Text = SR.Get(category switch { Category.Document => "cross.document", Category.Video => "cross.video", _ => "cross.image" });
        TargetEmpty.Visibility = targets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TargetEmpty.Text = !hasFiles
            ? SR.Get("empty.noFiles")
            : category == Category.Document && !rows.Any(r => Converter.HasOffice(r.File.Format!.Family))
                ? SR.Get("empty.needOffice")
                : SR.Get("empty.noCommon");
        UpdateNote();
    }

    bool Combining => SelectedTarget?.Id == "pdf" && category == Category.Image && rows.Count > 1 && CombinePdf.IsChecked == true;

    void OnCombineChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) UpdateNote();   // the XAML sets IsChecked before the rest of the window exists
    }

    void UpdateNote()
    {
        var to = SelectedTarget;
        var tool = SelectedTool;
        CombinePdf.Visibility = to?.Id == "pdf" && category == Category.Image && rows.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        PagesRow.Visibility = tool is PdfTool.Extract or PdfTool.Split or PdfTool.Rotate ? Visibility.Visible : Visibility.Collapsed;
        RotatePanel.Visibility = tool == PdfTool.Rotate ? Visibility.Visible : Visibility.Collapsed;
        PagesLabel.Text = SR.Get(tool switch { PdfTool.Split => "main.pagesToSplit", PdfTool.Rotate => "main.pagesToRotate", _ => "main.pagesToTake" });
        PagesHint.Text = SR.Get(tool switch { PdfTool.Split => "main.pagesExampleSplit", PdfTool.Rotate => "main.pagesExampleRotate", _ => "main.pagesExample" });
        bool imageOut = category == Category.Image && to?.Category == Category.Image;
        ImageOptionsRow.Visibility = imageOut || (category == Category.Image && to is null && rows.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
        VideoOptionsRow.Visibility = category == Category.Video && converter.HasFfmpeg && rows.Count > 0 &&
            (to is null || to.Category == Category.Video || to.Id == "gif") ? Visibility.Visible : Visibility.Collapsed;
        BackgroundRow.Visibility = ImageOptionsRow.Visibility;
        bool removeBg = RemoveBgBox.IsChecked == true;
        bool noAlpha = to?.Id is "jpg" or "bmp";
        BackgroundHint.Visibility = removeBg ? Visibility.Visible : Visibility.Collapsed;
        BackgroundHint.Text = !removeBg ? "" : noAlpha
            ? SR.Get("bg.noAlpha", to!.Name)
            : OnnxMaskProvider.IsModelReady ? SR.Get("bg.saved")
            : SR.Get("bg.firstTime");
        BackgroundHint.SetResourceReference(TextBlock.ForegroundProperty, removeBg && noAlpha ? "Warn" : "Muted");
        QualityBox.IsEnabled = QualityLabel.IsEnabled = to is null || to.Id is "jpg" or "webp" or "avif";
        // Excel to PDF, and Excel to pictures (made from the PDF), take a page setup.
        PageOptionsRow.Visibility = tool is null && to is not null && (to.Id == "pdf" || to.Category == Category.Image) &&
            rows.Any(r => r.File.Format!.Family == DocFamily.Excel) ? Visibility.Visible : Visibility.Collapsed;
        string? note = null;
        if (tool is not null)
            note = tool switch
            {
                PdfTool.Merge => SR.Get("note.merge", rows.Count),
                PdfTool.Split => SR.Get(PagesBox.Text.Trim().Length > 0 ? "note.splitRanges" : "note.split"),
                PdfTool.Rotate => SR.Get("note.rotate") + (rows.Count > 1 ? SR.Get("note.rotateMany") : ""),
                _ => SR.Get("note.extract") + (rows.Count > 1 ? SR.Get("note.extractMany") : ""),
            };
        else if (Combining)
            note = SR.Get("note.combine", rows.Count);
        else if (to is not null)
            note = rows.Select(r => Converter.NoteFor(r.File.Format!, to)).FirstOrDefault(n => n is not null);
        NoteText.Text = note ?? "";
        NoteText.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
        ConvertButton.IsEnabled = cts is null && rows.Count > 0 &&
            (to is not null || (tool is not null && (tool != PdfTool.Extract || PagesBox.Text.Trim().Length > 0)));
    }

    // ---------- save location ----------

    void OnOtherFolderChecked(object sender, RoutedEventArgs e)
    {
        if (otherFolder is null) OnPickFolder(sender, e);
        UpdateFolderOptions();
    }

    void OnPickFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = SR.Get("dlg.pickFolder") };
        if (otherFolder is not null) dlg.InitialDirectory = otherFolder;
        if (dlg.ShowDialog(this) == true)
        {
            otherFolder = dlg.FolderName;
            FolderText.Text = otherFolder;
            OtherFolder.IsChecked = true;
        }
        else if (otherFolder is null) SameFolder.IsChecked = true;
    }

    // ---------- converting ----------

    async void OnConvert(object sender, RoutedEventArgs e)
    {
        var to = SelectedTarget;
        var tool = SelectedTool;
        if ((to is null && tool is null) || rows.Count == 0 || detecting) return;   // not while new files are still being examined
        SaveSettings();
        converter.ImageOptions = settings.ToImageOptions();
        converter.VideoOptions = settings.ToVideoOptions();
        converter.PageOptions = settings.ToPageOptions();
        string? folder = OtherFolder.IsChecked == true ? otherFolder : null;
        if (!CheckBeforeConverting(to ?? FormatCatalog.Get("pdf"), folder)) return;

        cts = new CancellationTokenSource();
        SetBusy(true);
        try
        {
            if (tool is { } t) await PdfToolAsync(t, folder, cts.Token);
            else if (Combining) await CombineAsync(folder, cts.Token);
            else await ConvertEachAsync(to!, folder, cts.Token);
        }
        finally
        {
            cts.Dispose();
            cts = null;
            SetBusy(false);
            OpenFolderButton.Visibility = lastOutputFolder is null ? Visibility.Collapsed : Visibility.Visible;
            Converter.TrimIdleMemory();
        }
        // Once, and only when something was made (not for failures or a cancelled run with nothing done).
        if (settings.OpenOutputFolder && rows.Any(r => r.Output is not null)) OnOpenFolder(this, new RoutedEventArgs());
    }

    /// <summary>Folders that cannot be written and drives that may fill up, before anything starts.</summary>
    bool CheckBeforeConverting(FileFormat to, string? folder)
    {
        var folders = folder is not null
            ? [folder]
            : rows.Select(r => System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(r.Path))!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var f in folders)
        {
            if (Preflight.CannotWrite(f) is { } problem)
            {
                MessageBox.Show(this, SR.Get("dlg.cannotWrite", problem, f), SR.Get("app.name"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }
        var shortfalls = Preflight.SpaceShortfalls(rows.Select(r => (r.Path, r.File.Format!)), to, folder);
        if (shortfalls.Count > 0)
        {
            var lines = string.Join("\n", shortfalls.Select(s => SR.Get("dlg.spaceLine", s.Drive, FileSize(s.Free), FileSize(s.Need))));
            var answer = MessageBox.Show(this, SR.Get("dlg.spaceWarn", lines), SR.Get("app.name"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return false;
        }
        return true;
    }

    static string FileSize(long b) => b >= 1024L * 1024 * 1024 ? $"{b / 1024.0 / 1024 / 1024:0.#} GB" : $"{b / 1024.0 / 1024:0} MB";

    async Task CombineAsync(string? folder, CancellationToken ct)
    {
        var list = rows.ToList();   // the order on screen
        foreach (var r in list) { r.Status = SR.Get("st.addingToPdf"); r.StatusBrush = mutedBrush; r.Output = null; }
        StatusText.Text = SR.Get("st.combining", list.Count);
        var progress = new Progress<double>(SetProgress);
        var result = await converter.CombineToPdfAsync(list.Select(r => (r.Path, r.File.Format!)).ToList(), folder, progress, ct);
        foreach (var r in list)
        {
            r.Output = result.Output;
            r.Status = result.Success ? SR.Get("st.combined", System.IO.Path.GetFileName(result.Output)) : result.Message;
            r.StatusBrush = (result.Success ? goodBrush : badBrush);
        }
        if (result.Success) lastOutputFolder = System.IO.Path.GetDirectoryName(result.Output);
        SetProgress(1);
        StatusText.Text = result.Success ? SR.Get("st.combineDone", System.IO.Path.GetFileName(result.Output), list.Count) : result.Message;
    }

    /// <summary>Joining PDFs, or taking pages out of each PDF.</summary>
    async Task PdfToolAsync(PdfTool tool, string? folder, CancellationToken ct)
    {
        var list = rows.ToList();   // the order on screen
        foreach (var r in list) { r.Status = SR.Get("st.waiting"); r.StatusBrush = mutedBrush; r.Output = null; }
        if (tool == PdfTool.Merge)
        {
            StatusText.Text = SR.Get("st.merging", list.Count);
            var result = await converter.MergePdfsAsync(list.Select(r => r.Path).ToList(), folder, new Progress<double>(SetProgress), ct);
            foreach (var r in list)
            {
                r.Output = result.Output;
                r.Status = result.Success ? SR.Get("st.merged", System.IO.Path.GetFileName(result.Output)) : result.Message;
                r.StatusBrush = (result.Success ? goodBrush : badBrush);
            }
            if (result.Success) lastOutputFolder = System.IO.Path.GetDirectoryName(result.Output);
            SetProgress(1);
            StatusText.Text = result.Success ? $"{result.Message}: {System.IO.Path.GetFileName(result.Output)}" : result.Message;
            return;
        }
        int ok = 0, fail = 0;
        var pages = PagesBox.Text.Trim();
        int degrees = int.Parse((string)((ComboBoxItem)RotateBox.SelectedItem).Tag);
        for (int i = 0; i < list.Count; i++)
        {
            if (ct.IsCancellationRequested) { for (int j = i; j < list.Count; j++) list[j].Status = Loc.Get("msg.cancelled"); break; }
            var r = list[i];
            r.Status = SR.Get(tool switch { PdfTool.Split => "st.splitting", PdfTool.Rotate => "st.rotating", _ => "st.extracting" });
            StatusText.Text = SR.Get("st.progress", i, list.Count, r.Name);
            int index = i;
            var outFolder = InputFiles.OutputFolder(new InputFile(r.Path, relFolders.GetValueOrDefault(r.Path)), folder, KeepFoldersBox.IsChecked == true);
            var progress = new Progress<double>(p => SetProgress((index + Math.Clamp(p, 0, 1)) / list.Count));
            var result = await (tool switch
            {
                PdfTool.Rotate => converter.RotatePdfAsync(r.Path, degrees, pages, outFolder, progress, ct),
                PdfTool.Split when pages.Length > 0 => converter.SplitPdfRangesAsync(r.Path, pages, outFolder, progress, ct),
                PdfTool.Split => converter.SplitPdfAsync(r.Path, null, outFolder, progress, ct),
                _ => converter.SplitPdfAsync(r.Path, pages, outFolder, progress, ct),
            });
            if (result.Success)
            {
                ok++;
                r.Output = result.Output;
                r.Status = $"{result.Message}: {System.IO.Path.GetFileName(result.Output)}";
                r.StatusBrush = goodBrush;
                lastOutputFolder = System.IO.Path.GetDirectoryName(result.Output);
            }
            else
            {
                fail++;
                r.Status = result.Message;
                r.StatusBrush = (result.Skipped ? mutedBrush : badBrush);
            }
            SetProgress((i + 1.0) / list.Count);
        }
        StatusText.Text = ct.IsCancellationRequested ? SR.Get("st.cancelledSummary", ok) : fail == 0 ? SR.Get("st.doneAll", ok) : SR.Get("st.doneFailPdf", ok, fail);
    }

    /// <summary>The progress bar, and the time left once there is enough to go on.</summary>
    void SetProgress(double fraction)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        Progress.Value = fraction;
        var elapsed = clock.Elapsed;
        if (!clock.IsRunning || fraction >= 1 || fraction < 0.03 || elapsed < TimeSpan.FromSeconds(4)) { EtaText.Text = ""; return; }
        var left = TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - fraction) / fraction);
        EtaText.Text = left.TotalSeconds < 60 ? SR.Get("st.etaSeconds", Math.Max(5, (int)Math.Ceiling(left.TotalSeconds / 5) * 5))
            : left.TotalMinutes < 90 ? SR.Get("st.etaMinutes", (int)Math.Ceiling(left.TotalMinutes))
            : SR.Get("st.etaHours", left.TotalHours);
    }

    /// <summary>
    /// Each file on its own. Several run at the same time where that helps (pictures, sound); Office keeps
    /// running between documents. Everything here runs on the window's thread, so no locking is needed.
    /// </summary>
    async Task ConvertEachAsync(FileFormat to, string? folder, CancellationToken ct)
    {
        var list = rows.ToList();
        int ok = 0, fail = 0, finished = 0;
        long originalBytes = 0, convertedBytes = 0;   // only files that were converted
        var parts = new double[list.Count];
        foreach (var r in list) { r.Status = SR.Get("st.waiting"); r.StatusBrush = mutedBrush; r.Output = null; }
        int width = list.Select(r => Converter.Parallelism(r.File.Format!, to)).DefaultIfEmpty(1).Min();
        using var keepOffice = converter.KeepOfficeOpen();

        void Show(string? name = null) =>
            StatusText.Text = SR.Get("st.progressShort", finished, list.Count) + (name is null ? "" : $"  ·  {name}");

        async Task One(int i)
        {
            var r = list[i];
            r.Status = SR.Get("st.converting");
            Show(r.Name);
            var progress = new Progress<double>(p =>
            {
                parts[i] = Math.Clamp(p, 0, 1);
                SetProgress(parts.Sum() / list.Count);
            });
            var outFolder = InputFiles.OutputFolder(new InputFile(r.Path, relFolders.GetValueOrDefault(r.Path)), folder, KeepFoldersBox.IsChecked == true);
            var result = await converter.ConvertAsync(r.Path, r.File.Format!, to, outFolder, progress, ct);
            parts[i] = 1;
            finished++;
            if (result.Success)
            {
                ok++;
                AddSizes(r.Path, result.Outputs, ref originalBytes, ref convertedBytes);
                r.Output = result.Output;
                r.Status = $"{result.Message}: {System.IO.Path.GetFileName(result.Output)}";
                r.StatusBrush = goodBrush;
                lastOutputFolder = System.IO.Path.GetDirectoryName(result.Output);
            }
            else
            {
                fail++;
                r.Status = result.Message;
                r.StatusBrush = (result.Skipped ? mutedBrush : badBrush);
            }
            SetProgress(parts.Sum() / list.Count);
            Show();
        }

        var running = new List<Task>();
        for (int i = 0; i < list.Count; i++)
        {
            if (ct.IsCancellationRequested)
            {
                for (int j = i; j < list.Count; j++) list[j].Status = Loc.Get("msg.cancelled");
                break;
            }
            running.Add(One(i));
            if (running.Count >= width) running.Remove(await Task.WhenAny(running));
        }
        await Task.WhenAll(running);

        bool cancelled = ct.IsCancellationRequested;
        var done = cancelled ? SR.Get("st.cancelledSummary", ok) : fail == 0 ? SR.Get("st.doneAll", ok) : SR.Get("st.doneFail", ok, fail);
        StatusText.Text = ok > 0 && originalBytes > 0 ? SR.Get("st.sizeChange", done, SizeSummaryFormatter.Format(originalBytes, convertedBytes)) : done;
    }

    /// <summary>Adds the size of the original and of what was written for it (a file that cannot be read counts for neither).</summary>
    static void AddSizes(string input, IReadOnlyList<string> outputs, ref long original, ref long converted)
    {
        try
        {
            long before = new FileInfo(input).Length, after = outputs.Sum(o => new FileInfo(o).Length);
            original += before;
            converted += after;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    void SetBusy(bool busy)
    {
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy;
        ClearButton.IsEnabled = AddButton.IsEnabled = !busy;
        PickFolderButton.IsEnabled = !busy;
        foreach (var r in rows) r.CanRemove = !busy;
        foreach (var c in Chips) c.IsEnabled = !busy;
        SameFolder.IsEnabled = OtherFolder.IsEnabled = !busy;
        SizeBox.IsEnabled = !busy;
        QualityBox.IsEnabled = !busy && (SelectedTarget is null || SelectedTarget.Id is "jpg" or "webp" or "avif");
        PagesBox.IsEnabled = RotateBox.IsEnabled = CombinePdf.IsEnabled = KeepFoldersBox.IsEnabled = !busy;
        OrientationBox.IsEnabled = FitBox.IsEnabled = PaperBox.IsEnabled = !busy;
        UpdateMoveButtons();
        if (busy) { ConvertButton.IsEnabled = false; clock.Restart(); Progress.Value = 0; EtaText.Text = ""; OpenFolderButton.Visibility = Visibility.Collapsed; }
        else { UpdateNote(); clock.Stop(); EtaText.Text = ""; }
    }

    void OnCancel(object sender, RoutedEventArgs e)
    {
        cts?.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = SR.Get("st.cancelling");
    }

    void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        var last = rows.LastOrDefault(r => r.Output is not null)?.Output;
        if (last is not null) ShowInExplorer(last);
        else if (lastOutputFolder is not null) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{lastOutputFolder}\"") { UseShellExecute = true });
    }

    static void ShowInExplorer(string path)
    {
        if (System.IO.File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (cts is not null)
        {
            var r = MessageBox.Show(this, SR.Get("dlg.closeBusy"), SR.Get("app.name"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) { e.Cancel = true; return; }
            cts.Cancel();
        }
        if (App.CaptureScreenshotPath is null) SaveSettings();
        Loc.Changed -= OnLanguageApplied;
        ThemeManager.Changed -= CacheStatusBrushes;
        base.OnClosing(e);
    }
}

/// <summary>"사진2" before "사진10", the way Windows Explorer sorts names.</summary>
sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();
    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int StrCmpLogicalW(string a, string b);
    public int Compare(string? a, string? b) => StrCmpLogicalW(a ?? "", b ?? "");
}
