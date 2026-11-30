using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DdoddoConvert.Core;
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

    public MainWindow()
    {
        InitializeComponent();
        FileList.ItemsSource = rows;
        rows.CollectionChanged += (_, _) => Refresh();
        Loaded += async (_, _) =>
        {
            var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
            if (args.Length > 0) AddFiles(args);
            await StartupUpdateAsync();
        };
        InitVersion();
        Refresh();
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
        var files = new List<string>();
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                try { files.AddRange(Directory.EnumerateFiles(p)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            else files.Add(p);
        }

        var result = batch.Add(files.Select(FormatDetector.Detect));
        // The kind of the files just brought in always wins, whatever tab or files were there before.
        if (result.SwitchedFrom is not null) rows.Clear();
        category = batch.Category;
        foreach (var d in result.Added) rows.Add(new FileRow(d));
        Refresh();
        StatusText.Text = result.SwitchedFrom is { } old
            ? $"{FormatCatalog.CategoryName(category!.Value)} 파일을 넣어 종류를 바꿨습니다. 이전 {FormatCatalog.CategoryName(old)} 파일 {result.Removed}개는 목록에서 뺐습니다."
            : "";
        var otherKind = result.OtherKind.Select(d => System.IO.Path.GetFileName(d.Path)).ToList();
        var unsupported = result.Unsupported.Select(d => $"{System.IO.Path.GetFileName(d.Path)}: {d.Error}").ToList();
        var msg = new List<string>();
        if (otherKind.Count > 0)
            msg.Add($"한 번에 같은 종류의 파일만 바꿀 수 있습니다. 먼저 고른 {FormatCatalog.CategoryName(category!.Value)} 파일만 넣고 다음 파일은 넣지 않았습니다.\n- " +
                    string.Join("\n- ", otherKind.Take(10)) + (otherKind.Count > 10 ? $"\n외 {otherKind.Count - 10}개" : ""));
        if (unsupported.Count > 0)
            msg.Add("다음 파일은 넣지 않았습니다.\n- " + string.Join("\n- ", unsupported.Take(10)) +
                    (unsupported.Count > 10 ? $"\n외 {unsupported.Count - 10}개" : ""));
        if (msg.Count > 0) MessageBox.Show(this, string.Join("\n\n", msg), "또또파일변환기", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void OnRemove(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is FileRow r) { batch.Remove(r.Path); rows.Remove(r); }
    }

    void OnClear(object sender, RoutedEventArgs e) { batch.Clear(); rows.Clear(); }

    void OnRowDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (FileList.SelectedItem is FileRow r)
            ShowInExplorer(r.Output ?? r.Path);
    }

    // ---------- state ----------

    IEnumerable<RadioButton> Chips => TargetPanel.Children.OfType<RadioButton>().Concat(CrossPanel.Children.OfType<RadioButton>());

    FileFormat? SelectedTarget => Chips.FirstOrDefault(b => b.IsChecked == true)?.Tag as FileFormat;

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
            b.Background = on ? (Brush)FindResource("AccentSoft") : Brushes.White;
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

        // Rebuild the chips, keeping the choice if it is still possible.
        var keep = SelectedTarget;
        TargetPanel.Children.Clear();
        CrossPanel.Children.Clear();
        var targets = hasFiles ? converter.CommonTargets(rows.Select(r => r.File)) : [];
        foreach (var t in targets)
        {
            var chip = new RadioButton
            {
                Content = t.Name,
                Tag = t,
                GroupName = "target",
                Style = (Style)FindResource("Chip"),
                IsChecked = t == keep,
                ToolTip = rows.Any(r => r.File.Format == t) ? "이미 이 형식인 파일은 확장자만 바로잡거나 건너뜁니다." : null,
            };
            chip.Checked += (_, _) => UpdateNote();
            // Same kind first; documents-as-pictures and pictures-as-documents on their own line.
            (t.Category == category ? TargetPanel : CrossPanel).Children.Add(chip);
        }
        CrossSection.Visibility = CrossPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CrossLabel.Text = category == Category.Document ? "이미지로" : "문서로";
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

    void UpdateNote()
    {
        var to = SelectedTarget;
        string? note = null;
        if (to is not null)
            note = rows.Select(r => Converter.NoteFor(r.File.Format!, to)).FirstOrDefault(n => n is not null);
        NoteText.Text = note ?? "";
        NoteText.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
        ConvertButton.IsEnabled = cts is null && to is not null && rows.Count > 0;
    }

    // ---------- save location ----------

    void OnOtherFolderChecked(object sender, RoutedEventArgs e)
    {
        if (otherFolder is null) OnPickFolder(sender, e);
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
        if (to is null || rows.Count == 0) return;
        string? folder = OtherFolder.IsChecked == true ? otherFolder : null;

        cts = new CancellationTokenSource();
        SetBusy(true);
        var list = rows.ToList();
        int ok = 0, fail = 0;
        foreach (var r in list) { r.Status = "기다리는 중"; r.StatusBrush = (Brush)FindResource("Muted"); r.Output = null; }

        for (int i = 0; i < list.Count; i++)
        {
            var r = list[i];
            if (cts.IsCancellationRequested) { r.Status = "취소했습니다."; continue; }
            r.Status = "바꾸는 중";
            StatusText.Text = $"{i + 1}/{list.Count}  {r.Name}";
            int index = i;
            var progress = new Progress<double>(p => Progress.Value = (index + Math.Clamp(p, 0, 1)) / list.Count);
            var result = await converter.ConvertAsync(r.Path, r.File.Format!, to, folder, progress, cts.Token);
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
            Progress.Value = (i + 1.0) / list.Count;
        }

        bool cancelled = cts.IsCancellationRequested;
        cts.Dispose();
        cts = null;
        SetBusy(false);
        StatusText.Text = cancelled ? $"취소했습니다. 완료 {ok}개" : fail == 0 ? $"완료 {ok}개" : $"완료 {ok}개, 못 바꾼 파일 {fail}개";
        OpenFolderButton.Visibility = lastOutputFolder is null ? Visibility.Collapsed : Visibility.Visible;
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
        if (busy) { Progress.Value = 0; OpenFolderButton.Visibility = Visibility.Collapsed; }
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
            var r = MessageBox.Show(this, "아직 바꾸는 중입니다. 멈추고 닫을까요?", "또또파일변환기", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) { e.Cancel = true; return; }
            cts.Cancel();
        }
        base.OnClosing(e);
    }
}
