using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
        ? $"문서 · {FormatCatalog.FamilyName(File.Format.Family)} · {File.Format.Name}"
        : $"{FormatCatalog.CategoryName(File.Format.Category)} · {File.Format.Name}";
    public string Size => FormatSize(new FileInfo(File.Path).Length);
    public string Warning => File.ExtensionMismatch ? $"이름은 {File.NamedFormat!.Name}이지만 실제 형식은 {File.Format!.Name}입니다" : "";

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
    readonly AppSettings settings = AppSettings.Load(SettingsFile);
    bool applyingSettings;
    readonly Stopwatch clock = new();

    enum PdfTool { Merge, Split, Extract }

    static string SettingsFile => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DdoddoConvert", "settings.json");

    public MainWindow()
    {
        InitializeComponent();
        ThemeManager.Attach(this);
        // The model download and loading take a while the first time: say so.
        BackgroundRemover.Notice += text => Dispatcher.BeginInvoke(() => { if (cts is not null) StatusText.Text = text; });
        FileList.ItemsSource = rows;
        rows.CollectionChanged += (_, _) => Refresh();
        OtherFolder.Unchecked += (_, _) => UpdateFolderOptions();
        ApplySettings();
        FillPresets();
        Loaded += async (_, _) =>
        {
            var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
            if (args.Length > 0) AddFiles(args);
            StartPendingTimer();
            await StartupUpdateAsync();
        };
        InitVersion();
        Refresh();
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
            PresetBox.Items.Add(new ComboBoxItem { Content = "프리셋 고르기", Tag = null });
            foreach (var p in ConvertPreset.BuiltIn) PresetBox.Items.Add(new ComboBoxItem { Content = "추천 · " + p.Name, Tag = p });
            foreach (var p in settings.Presets) PresetBox.Items.Add(new ComboBoxItem { Content = "내 설정 · " + p.Name, Tag = p });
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
        else if (p.Target is not null && rows.Count > 0) StatusText.Text = $"이 파일에는 '{p.Name}'의 형식을 쓸 수 없어 옵션만 적용했습니다.";
        SaveSettings();
    }

    void OnPresetSave(object sender, RoutedEventArgs e)
    {
        var name = AskName();
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (ConvertPreset.BuiltIn.Any(b => b.Name == name)) name += " (내 설정)";
        SaveSettings();
        settings.SavePreset(name, SelectedTarget?.Id);
        settings.Save(SettingsFile);
        FillPresets(name);
        StatusText.Text = $"'{name}' 프리셋을 저장했습니다.";
    }

    void OnPresetDelete(object sender, RoutedEventArgs e)
    {
        if ((PresetBox.SelectedItem as ComboBoxItem)?.Tag is not ConvertPreset p || !IsUserPreset(PresetBox.SelectedItem)) return;
        settings.DeletePreset(p.Name);
        settings.Save(SettingsFile);
        FillPresets();
        StatusText.Text = $"'{p.Name}' 프리셋을 지웠습니다.";
    }

    /// <summary>A small box asking for the preset name.</summary>
    string? AskName()
    {
        var box = new TextBox { MinWidth = 260, Padding = new Thickness(4, 3, 4, 3), MaxLength = 30 };
        var ok = new Button { Content = "저장", IsDefault = true, Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "취소", IsCancel = true, Padding = new Thickness(16, 4, 16, 4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(18, 18, 18, 18) };
        panel.Children.Add(new TextBlock { Text = "프리셋 이름", Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        var dlg = new Window
        {
            Title = "프리셋 저장", Content = panel, SizeToContent = SizeToContent.WidthAndHeight, Owner = this,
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
            Title = "바꿀 파일 고르기",
            Filter = "지원하는 모든 파일|" + string.Join(";", Enum.GetValues<Category>().Select(Pattern)) +
                     "|이미지|" + Pattern(Category.Image) + "|음원|" + Pattern(Category.Audio) +
                     "|영상|" + Pattern(Category.Video) + "|문서|" + Pattern(Category.Document) + "|모든 파일|*.*",
            // 1 = all supported, then 이미지, 음원, 영상, 문서 in enum order
            FilterIndex = focus is null ? 1 : (int)focus.Value + 2,
        };
        if (dlg.ShowDialog(this) == true) AddFiles(dlg.FileNames);
    }

    void AddFiles(IEnumerable<string> paths)
    {
        var expanded = InputFiles.Expand(paths);
        var detected = expanded.Files.Select(f => (File: f, Found: FormatDetector.Detect(f.Path))).ToList();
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
        foreach (var d in result.Added) rows.Add(new FileRow(d));
        Refresh();
        UpdateFolderOptions();

        // Files from inside folders are only counted; files dropped one by one are named.
        bool InFolder(DetectedFile d) => detected.Any(x => ReferenceEquals(x.Found, d) && x.File.RelativeFolder is not null);
        var status = new List<string>();
        if (result.SwitchedFrom is { } old)
            status.Add($"{FormatCatalog.CategoryName(category!.Value)} 파일을 넣어 종류를 바꿨습니다. 이전 {FormatCatalog.CategoryName(old)} 파일 {result.Removed}개는 목록에서 뺐습니다.");
        int folderSkipped = result.OtherKind.Count(InFolder) + result.Unsupported.Count(InFolder);
        if (expanded.HadFolder)
            status.Add($"폴더에서 {FormatCatalog.CategoryName(category ?? Category.Image)} 파일 {result.Added.Count(InFolder)}개를 넣었습니다." +
                       (folderSkipped > 0 ? $" 다른 종류이거나 바꿀 수 없는 파일 {folderSkipped}개는 넣지 않았습니다." : ""));
        if (expanded.Truncated) status.Add($"파일이 많아 처음 {InputFiles.Limit:N0}개까지만 살펴봤습니다.");
        StatusText.Text = string.Join(" ", status);

        var otherKind = result.OtherKind.Where(d => !InFolder(d)).Select(d => System.IO.Path.GetFileName(d.Path)).ToList();
        var unsupported = result.Unsupported.Where(d => !InFolder(d)).Select(d => $"{System.IO.Path.GetFileName(d.Path)}: {d.Error}").ToList();
        var msg = new List<string>();
        if (otherKind.Count > 0)
            msg.Add($"한 번에 같은 종류의 파일만 바꿀 수 있습니다. 먼저 고른 {FormatCatalog.CategoryName(category!.Value)} 파일만 넣고 다음 파일은 넣지 않았습니다.\n- " +
                    string.Join("\n- ", otherKind.Take(10)) + (otherKind.Count > 10 ? $"\n외 {otherKind.Count - 10}개" : ""));
        if (unsupported.Count > 0)
            msg.Add("다음 파일은 넣지 않았습니다.\n- " + string.Join("\n- ", unsupported.Take(10)) +
                    (unsupported.Count > 10 ? $"\n외 {unsupported.Count - 10}개" : ""));
        if (msg.Count > 0) MessageBox.Show(this, string.Join("\n\n", msg), "또또변환기", MessageBoxButton.OK, MessageBoxImage.Information);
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
        if (rows.Count == 0) category = null;
        bool hasFiles = rows.Count > 0;
        EmptyState.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        ListPanel.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = hasFiles ? $"{rows.Count}개" : "";

        foreach (var b in new[] { CatImage, CatAudio, CatVideo, CatDoc })
        {
            bool on = category?.ToString() == (string)b.Tag;
            b.Background = (Brush)FindResource(on ? "AccentSoft" : "Card");
            b.BorderBrush = on ? (Brush)FindResource("Accent") : (Brush)FindResource("Line");
            TextElementForeground(b, on ? (Brush)FindResource("Accent") : (Brush)FindResource("Muted"));
        }
        CategoryHint.Text = category switch
        {
            null => "파일을 넣으면 종류가 자동으로 정해집니다.",
            Category.Document when rows.Select(r => r.File.Format!.Family).Distinct().Count() > 1
                => "문서 파일입니다. Word, Excel, PowerPoint 파일이 섞여 있어 모두 가능한 확장자만 보입니다.",
            Category.Audio or Category.Video when !converter.HasFfmpeg
                => $"{FormatCatalog.CategoryName(category.Value)} 파일입니다. 윈도우 기본 기능으로 바꿀 수 있는 확장자가 보입니다.",
            _ => $"{FormatCatalog.CategoryName(category.Value)} 파일입니다.",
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
                ToolTip = rows.Any(r => r.File.Format == t) ? "이미 이 형식인 파일은 확장자만 바로잡거나 건너뜁니다." : null,
            };
            chip.Checked += (_, _) => UpdateNote();
            // Same kind first; documents-as-pictures and pictures-as-documents on their own line.
            (t.Category == category ? TargetPanel : CrossPanel).Children.Add(chip);
        }
        if (AllPdf)
        {
            var tools = new List<(PdfTool Tool, string Text, string Tip)>();
            if (rows.Count > 1) tools.Add((PdfTool.Merge, "한 PDF로 합치기", "파일 이름 순서로 PDF들을 이어 붙여 한 파일로 만듭니다."));
            tools.Add((PdfTool.Split, "쪽마다 나누기", "한 쪽이 PDF 한 파일이 되도록 나눕니다."));
            tools.Add((PdfTool.Extract, "쪽 골라 뽑기", "적은 쪽만 모아 새 PDF를 만듭니다."));
            foreach (var (tool, text, tip) in tools)
            {
                var chip = new RadioButton
                {
                    Content = text, Tag = tool, GroupName = "target", Style = (Style)FindResource("Chip"),
                    IsChecked = keepTool == tool, ToolTip = tip,
                };
                chip.Checked += (_, _) => UpdateNote();
                PdfPanel.Children.Add(chip);
            }
        }
        PdfSection.Visibility = PdfPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CrossSection.Visibility = CrossPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CrossLabel.Text = category switch { Category.Document => "이미지로", Category.Video => "소리만", _ => "문서로" };
        TargetEmpty.Visibility = targets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TargetEmpty.Text = !hasFiles
            ? "파일을 넣으면 고를 수 있는 확장자가 나타납니다."
            : category == Category.Document && !rows.Any(r => Converter.HasOffice(r.File.Format!.Family))
                ? "문서를 바꾸려면 이 PC에 Microsoft Office(Word, Excel, PowerPoint)가 설치되어 있어야 합니다."
                : "이 파일들을 함께 바꿀 수 있는 확장자가 없습니다.";
        UpdateNote();
    }

    static void TextElementForeground(Border b, Brush brush)
    {
        if (b.Child is TextBlock t) t.Foreground = brush;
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
        PagesRow.Visibility = tool == PdfTool.Extract ? Visibility.Visible : Visibility.Collapsed;
        bool imageOut = category == Category.Image && to?.Category == Category.Image;
        ImageOptionsRow.Visibility = imageOut || (category == Category.Image && to is null && rows.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
        VideoOptionsRow.Visibility = category == Category.Video && converter.HasFfmpeg && rows.Count > 0 &&
            (to is null || to.Category == Category.Video || to.Id == "gif") ? Visibility.Visible : Visibility.Collapsed;
        BackgroundRow.Visibility = ImageOptionsRow.Visibility;
        bool removeBg = RemoveBgBox.IsChecked == true;
        bool noAlpha = to?.Id is "jpg" or "bmp";
        BackgroundHint.Visibility = removeBg ? Visibility.Visible : Visibility.Collapsed;
        BackgroundHint.Text = !removeBg ? "" : noAlpha
            ? $"{to!.Name}은(는) 투명을 담지 못합니다. PNG나 WEBP를 고르세요."
            : OnnxMaskProvider.IsModelReady ? "투명을 담는 형식(PNG, WEBP 등)으로 저장됩니다."
            : "처음 한 번 모델 파일(약 5MB)을 내려받습니다. 인터넷 연결이 필요합니다.";
        BackgroundHint.Foreground = (Brush)FindResource(removeBg && noAlpha ? "Warn" : "Muted");
        QualityBox.IsEnabled = QualityLabel.IsEnabled = to is null || to.Id is "jpg" or "webp" or "avif";
        // Excel to PDF, and Excel to pictures (made from the PDF), take a page setup.
        PageOptionsRow.Visibility = tool is null && to is not null && (to.Id == "pdf" || to.Category == Category.Image) &&
            rows.Any(r => r.File.Format!.Family == DocFamily.Excel) ? Visibility.Visible : Visibility.Collapsed;
        string? note = null;
        if (tool is not null)
            note = tool switch
            {
                PdfTool.Merge => $"PDF {rows.Count}개를 파일 이름 순서로 이어 붙여 한 파일로 만듭니다.",
                PdfTool.Split => "쪽마다 PDF 파일을 하나씩 만듭니다. 이름 뒤에 -1, -2처럼 쪽 번호가 붙습니다.",
                _ => "적은 쪽만 적은 순서대로 모아 새 PDF를 만듭니다." + (rows.Count > 1 ? " 넣은 PDF마다 같은 쪽을 뽑습니다." : ""),
            };
        else if (Combining)
            note = $"그림 {rows.Count}장을 파일 이름 순서로 PDF 한 파일에 넣습니다. 한 장이 한 쪽이 됩니다.";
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
        var dlg = new OpenFolderDialog { Title = "저장할 폴더 고르기" };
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
        if ((to is null && tool is null) || rows.Count == 0) return;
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
                MessageBox.Show(this, $"{problem}\n{f}\n\n[다른 폴더]를 골라 저장할 곳을 바꿔 주세요.", "또또변환기", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }
        var shortfalls = Preflight.SpaceShortfalls(rows.Select(r => (r.Path, r.File.Format!)), to, folder);
        if (shortfalls.Count > 0)
        {
            var lines = string.Join("\n", shortfalls.Select(s => $"{s.Drive} 남은 공간 {FileSize(s.Free)}, 필요할 수 있는 공간 약 {FileSize(s.Need)}"));
            var answer = MessageBox.Show(this, $"저장할 드라이브의 공간이 모자랄 수 있습니다.\n{lines}\n\n그래도 바꿀까요?", "또또변환기",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return false;
        }
        return true;
    }

    static string FileSize(long b) => b >= 1024L * 1024 * 1024 ? $"{b / 1024.0 / 1024 / 1024:0.#} GB" : $"{b / 1024.0 / 1024:0} MB";

    async Task CombineAsync(string? folder, CancellationToken ct)
    {
        var list = rows.OrderBy(r => r.Name, NaturalComparer.Instance).ToList();
        foreach (var r in list) { r.Status = "PDF에 넣는 중"; r.StatusBrush = (Brush)FindResource("Muted"); r.Output = null; }
        StatusText.Text = $"그림 {list.Count}장을 PDF로 묶는 중";
        var progress = new Progress<double>(SetProgress);
        var result = await converter.CombineToPdfAsync(list.Select(r => (r.Path, r.File.Format!)).ToList(), folder, progress, ct);
        foreach (var r in list)
        {
            r.Output = result.Output;
            r.Status = result.Success ? $"PDF에 넣었습니다: {System.IO.Path.GetFileName(result.Output)}" : result.Message;
            r.StatusBrush = (Brush)FindResource(result.Success ? "Good" : "Bad");
        }
        if (result.Success) lastOutputFolder = System.IO.Path.GetDirectoryName(result.Output);
        SetProgress(1);
        StatusText.Text = result.Success ? $"완료: {System.IO.Path.GetFileName(result.Output)} ({list.Count}쪽)" : result.Message;
    }

    /// <summary>Joining PDFs, or taking pages out of each PDF.</summary>
    async Task PdfToolAsync(PdfTool tool, string? folder, CancellationToken ct)
    {
        var list = rows.OrderBy(r => r.Name, NaturalComparer.Instance).ToList();
        foreach (var r in list) { r.Status = "기다리는 중"; r.StatusBrush = (Brush)FindResource("Muted"); r.Output = null; }
        if (tool == PdfTool.Merge)
        {
            StatusText.Text = $"PDF {list.Count}개를 합치는 중";
            var result = await converter.MergePdfsAsync(list.Select(r => r.Path).ToList(), folder, new Progress<double>(SetProgress), ct);
            foreach (var r in list)
            {
                r.Output = result.Output;
                r.Status = result.Success ? $"합쳤습니다: {System.IO.Path.GetFileName(result.Output)}" : result.Message;
                r.StatusBrush = (Brush)FindResource(result.Success ? "Good" : "Bad");
            }
            if (result.Success) lastOutputFolder = System.IO.Path.GetDirectoryName(result.Output);
            SetProgress(1);
            StatusText.Text = result.Success ? $"{result.Message}: {System.IO.Path.GetFileName(result.Output)}" : result.Message;
            return;
        }
        int ok = 0, fail = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (ct.IsCancellationRequested) { for (int j = i; j < list.Count; j++) list[j].Status = "취소했습니다."; break; }
            var r = list[i];
            r.Status = tool == PdfTool.Split ? "나누는 중" : "뽑는 중";
            StatusText.Text = $"{i}/{list.Count} 완료  ·  {r.Name}";
            int index = i;
            var result = await converter.SplitPdfAsync(r.Path, tool == PdfTool.Extract ? PagesBox.Text : null,
                InputFiles.OutputFolder(new InputFile(r.Path, relFolders.GetValueOrDefault(r.Path)), folder, KeepFoldersBox.IsChecked == true),
                new Progress<double>(p => SetProgress((index + Math.Clamp(p, 0, 1)) / list.Count)), ct);
            if (result.Success)
            {
                ok++;
                r.Output = result.Output;
                r.Status = $"{result.Message}: {System.IO.Path.GetFileName(result.Output)}";
                r.StatusBrush = (Brush)FindResource("Good");
                lastOutputFolder = System.IO.Path.GetDirectoryName(result.Output);
            }
            else
            {
                fail++;
                r.Status = result.Message;
                r.StatusBrush = (Brush)FindResource(result.Message.StartsWith("이미") ? "Muted" : "Bad");
            }
            SetProgress((i + 1.0) / list.Count);
        }
        StatusText.Text = ct.IsCancellationRequested ? $"취소했습니다. 완료 {ok}개" : fail == 0 ? $"완료 {ok}개" : $"완료 {ok}개, 못 한 파일 {fail}개";
    }

    /// <summary>The progress bar, and the time left once there is enough to go on.</summary>
    void SetProgress(double fraction)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        Progress.Value = fraction;
        var elapsed = clock.Elapsed;
        if (!clock.IsRunning || fraction >= 1 || fraction < 0.03 || elapsed < TimeSpan.FromSeconds(4)) { EtaText.Text = ""; return; }
        var left = TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - fraction) / fraction);
        EtaText.Text = left.TotalSeconds < 60 ? $"남은 시간 약 {Math.Max(5, (int)Math.Ceiling(left.TotalSeconds / 5) * 5)}초"
            : left.TotalMinutes < 90 ? $"남은 시간 약 {(int)Math.Ceiling(left.TotalMinutes)}분"
            : $"남은 시간 약 {left.TotalHours:0.#}시간";
    }

    /// <summary>
    /// Each file on its own. Several run at the same time where that helps (pictures, sound); Office keeps
    /// running between documents. Everything here runs on the window's thread, so no locking is needed.
    /// </summary>
    async Task ConvertEachAsync(FileFormat to, string? folder, CancellationToken ct)
    {
        var list = rows.ToList();
        int ok = 0, fail = 0, finished = 0;
        var parts = new double[list.Count];
        foreach (var r in list) { r.Status = "기다리는 중"; r.StatusBrush = (Brush)FindResource("Muted"); r.Output = null; }
        int width = list.Select(r => Converter.Parallelism(r.File.Format!, to)).DefaultIfEmpty(1).Min();
        using var keepOffice = converter.KeepOfficeOpen();

        void Show(string? name = null) =>
            StatusText.Text = $"{finished}/{list.Count} 완료" + (name is null ? "" : $"  ·  {name}");

        async Task One(int i)
        {
            var r = list[i];
            r.Status = "바꾸는 중";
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
                r.Output = result.Output;
                r.Status = $"{result.Message}: {System.IO.Path.GetFileName(result.Output)}";
                r.StatusBrush = (Brush)FindResource("Good");
                lastOutputFolder = System.IO.Path.GetDirectoryName(result.Output);
            }
            else
            {
                fail++;
                r.Status = result.Message;
                r.StatusBrush = (Brush)FindResource(result.Message.StartsWith("이미") ? "Muted" : "Bad");
            }
            SetProgress(parts.Sum() / list.Count);
            Show();
        }

        var running = new List<Task>();
        for (int i = 0; i < list.Count; i++)
        {
            if (ct.IsCancellationRequested)
            {
                for (int j = i; j < list.Count; j++) list[j].Status = "취소했습니다.";
                break;
            }
            running.Add(One(i));
            if (running.Count >= width) running.Remove(await Task.WhenAny(running));
        }
        await Task.WhenAll(running);

        bool cancelled = ct.IsCancellationRequested;
        StatusText.Text = cancelled ? $"취소했습니다. 완료 {ok}개" : fail == 0 ? $"완료 {ok}개" : $"완료 {ok}개, 못 바꾼 파일 {fail}개";
    }
    void SetBusy(bool busy)
    {
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy;
        ConvertButton.IsEnabled = !busy && SelectedTarget is not null;
        ClearButton.IsEnabled = AddButton.IsEnabled = !busy;
        PickFolderButton.IsEnabled = !busy;
        foreach (var r in rows) r.CanRemove = !busy;
        foreach (var c in Chips) c.IsEnabled = !busy;
        SameFolder.IsEnabled = OtherFolder.IsEnabled = !busy;
        SizeBox.IsEnabled = !busy;
        QualityBox.IsEnabled = !busy && (SelectedTarget is null || SelectedTarget.Id is "jpg" or "webp" or "avif");
        PagesBox.IsEnabled = CombinePdf.IsEnabled = KeepFoldersBox.IsEnabled = !busy;
        OrientationBox.IsEnabled = FitBox.IsEnabled = PaperBox.IsEnabled = !busy;
        if (busy) { clock.Restart(); Progress.Value = 0; EtaText.Text = ""; OpenFolderButton.Visibility = Visibility.Collapsed; }
        else { clock.Stop(); EtaText.Text = ""; }
    }

    void OnCancel(object sender, RoutedEventArgs e)
    {
        cts?.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "취소하는 중... (지금 바꾸는 파일이 끝나면 멈춥니다)";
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
            var r = MessageBox.Show(this, "아직 바꾸는 중입니다. 멈추고 닫을까요?", "또또변환기", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) { e.Cancel = true; return; }
            cts.Cancel();
        }
        SaveSettings();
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