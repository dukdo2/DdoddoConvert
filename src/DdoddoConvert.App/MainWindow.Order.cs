using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DdoddoConvert.Core;

namespace DdoddoConvert.App;

/// <summary>
/// The order of the file list: it is the order PDFs and pictures are joined in. Files are kept in name
/// order until the person moves one (buttons, Alt+Up/Down or dragging); after that new files go to the end.
/// </summary>
public partial class MainWindow
{
    const string RowFormat = "DdoddoConvert.FileRow";

    bool movedByHand;
    Point dragStart;
    FileRow? dragRow;
    long lastDragScroll;

    static int ByName(FileRow a, FileRow b) => NaturalComparer.Instance.Compare(a.Name, b.Name);

    void AddRow(FileRow row) =>
        rows.Insert(movedByHand ? rows.Count : ListOrder.SortedIndex(rows, row, ByName), row);

    void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Move) UpdateMoveButtons();   // nothing else depends on the order
        else Refresh();
    }

    void OnRowSelected(object sender, SelectionChangedEventArgs e) => UpdateMoveButtons();

    void UpdateMoveButtons()
    {
        int index = FileList.SelectedIndex;
        MoveUpButton.IsEnabled = cts is null && ListOrder.CanMoveUp(index, rows.Count);
        MoveDownButton.IsEnabled = cts is null && ListOrder.CanMoveDown(index, rows.Count);
    }

    void OnMoveUp(object sender, RoutedEventArgs e) => MoveSelected(-1);
    void OnMoveDown(object sender, RoutedEventArgs e) => MoveSelected(1);

    void MoveSelected(int delta)
    {
        int from = FileList.SelectedIndex;
        if (from < 0) return;
        MoveRow(from, from + delta);
    }

    void MoveRow(int from, int to)
    {
        if (cts is not null || from < 0 || from >= rows.Count || to < 0 || to >= rows.Count || from == to) return;
        var row = rows[from];
        movedByHand = true;
        rows.Move(from, to);
        FileList.SelectedItem = row;
        FileList.ScrollIntoView(row);
        FileList.UpdateLayout();
        (FileList.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem)?.Focus();
        UpdateMoveButtons();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // With Alt held, WPF reports the arrow as a system key.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down && FileList.SelectedIndex >= 0)
        {
            MoveSelected(key == Key.Up ? -1 : 1);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    // ---------- dragging a row ----------

    /// <summary>The list row the mouse is on, unless it is on a button inside the row.</summary>
    FileRow? RowUnder(object source)
    {
        for (var d = source as DependencyObject; d is not null && d != FileList;
             d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is ButtonBase) return null;
            if (d is ListBoxItem item) return item.DataContext as FileRow;
        }
        return null;
    }

    void OnRowMouseDown(object sender, MouseButtonEventArgs e)
    {
        dragRow = cts is null ? RowUnder(e.OriginalSource) : null;
        dragStart = e.GetPosition(FileList);
    }

    void OnRowMouseMove(object sender, MouseEventArgs e)
    {
        if (dragRow is null) return;
        if (e.LeftButton != MouseButtonState.Pressed || cts is not null) { dragRow = null; return; }
        var moved = e.GetPosition(FileList) - dragStart;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var row = dragRow;
        dragRow = null;
        FileList.SelectedItem = row;
        try { DragDrop.DoDragDrop(FileList, new DataObject(RowFormat, row), DragDropEffects.Move); }
        finally { DropLine.Visibility = Visibility.Collapsed; }
    }

    /// <summary>The space between rows nearest to the pointer: 0 is above the first row.</summary>
    int DropGap(DragEventArgs e)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            if (FileList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item || !item.IsVisible) continue;
            if (e.GetPosition(item).Y < item.ActualHeight / 2) return i;
        }
        return rows.Count;
    }

    void OnRowDragOver(object sender, DragEventArgs e)
    {
        // Files from Explorer are left to the window.
        if (!e.Data.GetDataPresent(RowFormat)) return;
        e.Handled = true;
        e.Effects = cts is null ? DragDropEffects.Move : DragDropEffects.None;
        if (cts is not null) return;

        // A long list scrolls when the file is held near its top or bottom.
        var y = e.GetPosition(FileList).Y;
        if (Environment.TickCount64 - lastDragScroll > 80 && FindScrollViewer(FileList) is { } scroll)
        {
            if (y < 28) { scroll.LineUp(); lastDragScroll = Environment.TickCount64; }
            else if (y > FileList.ActualHeight - 28) { scroll.LineDown(); lastDragScroll = Environment.TickCount64; }
        }
        ShowDropLine(DropGap(e));
    }

    void ShowDropLine(int gap)
    {
        bool below = gap >= rows.Count;
        if (FileList.ItemContainerGenerator.ContainerFromIndex(below ? rows.Count - 1 : gap) is not ListBoxItem item)
        {
            DropLine.Visibility = Visibility.Collapsed;
            return;
        }
        // Rows are 4 apart: the line sits in that space.
        var top = item.TranslatePoint(new Point(0, below ? item.ActualHeight + 2 : -2), DropLayer);
        Canvas.SetLeft(DropLine, top.X);
        Canvas.SetTop(DropLine, Math.Max(0, top.Y - DropLine.Height / 2));
        DropLine.Width = item.ActualWidth;
        DropLine.Visibility = Visibility.Visible;
    }

    void OnRowDragLeave(object sender, DragEventArgs e) => DropLine.Visibility = Visibility.Collapsed;

    void OnRowDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(RowFormat)) return;
        e.Handled = true;
        DropLine.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(RowFormat) is not FileRow row) return;
        int from = rows.IndexOf(row);
        if (from >= 0) MoveRow(from, ListOrder.DropIndex(from, DropGap(e), rows.Count));
    }

    static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } inner) return inner;
        }
        return null;
    }
}
