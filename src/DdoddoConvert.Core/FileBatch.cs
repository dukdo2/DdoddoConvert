namespace DdoddoConvert.Core;

/// <summary>What happened when files were added to the list.</summary>
public sealed record AddResult(Category? SwitchedFrom, int Removed, IReadOnlyList<DetectedFile> Added,
    IReadOnlyList<DetectedFile> OtherKind, IReadOnlyList<DetectedFile> Unsupported);

/// <summary>
/// The files waiting to be converted. All are of one category; the category always follows the
/// files just added (not a tab the user clicked before).
/// </summary>
public sealed class FileBatch
{
    readonly List<DetectedFile> files = [];
    public IReadOnlyList<DetectedFile> Files => files;
    public Category? Category { get; private set; }

    /// <param name="prefer">The kind to keep when the files are mixed (e.g. the most common kind in a dropped folder);
    /// otherwise the first file decides.</param>
    public AddResult Add(IEnumerable<DetectedFile> incoming, Category? prefer = null)
    {
        var list = incoming.ToList();
        var unsupported = list.Where(d => d.Format is null).ToList();
        var ok = list.Where(d => d.Format is not null).ToList();
        Category? switchedFrom = null;
        int removed = 0;
        if (ok.Count > 0)
        {
            var kind = prefer is { } p && ok.Any(d => d.Format!.Category == p) ? p : ok[0].Format!.Category;
            if (Category is not null && Category != kind && files.Count > 0)
            {
                switchedFrom = Category;
                removed = files.Count;
                files.Clear();
            }
            Category = kind;
        }
        var added = new List<DetectedFile>();
        var other = new List<DetectedFile>();
        foreach (var d in ok)
        {
            if (d.Format!.Category != Category) { other.Add(d); continue; }
            if (files.Any(f => string.Equals(f.Path, d.Path, StringComparison.OrdinalIgnoreCase))) continue;
            files.Add(d);
            added.Add(d);
        }
        return new(switchedFrom, removed, added, other, unsupported);
    }

    public void Remove(string path)
    {
        files.RemoveAll(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase));
        if (files.Count == 0) Category = null;
    }

    public void Clear()
    {
        files.Clear();
        Category = null;
    }
}
