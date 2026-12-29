namespace DdoddoConvert.Core;

/// <summary>
/// Moving one file in the list (buttons, Alt+arrows, dragging). The list order is the order files are joined in.
/// </summary>
public static class ListOrder
{
    public static bool CanMoveUp(int index, int count) => index > 0 && index < count;
    public static bool CanMoveDown(int index, int count) => index >= 0 && index < count - 1;

    /// <summary>
    /// Where a dragged item ends up. <paramref name="gap"/> is the space it was dropped into: 0 is above
    /// the first item, <paramref name="count"/> below the last. The same index means nothing moves.
    /// </summary>
    public static int DropIndex(int from, int gap, int count)
    {
        gap = Math.Clamp(gap, 0, count);
        return gap > from ? gap - 1 : gap;
    }

    /// <summary>The place for <paramref name="item"/> in a list already in order (after equal ones).</summary>
    public static int SortedIndex<T>(IReadOnlyList<T> sorted, T item, Comparison<T> compare)
    {
        int low = 0, high = sorted.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (compare(sorted[middle], item) <= 0) low = middle + 1;
            else high = middle;
        }
        return low;
    }
}
