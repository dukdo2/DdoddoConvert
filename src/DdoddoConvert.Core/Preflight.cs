namespace DdoddoConvert.Core;

/// <summary>Checks made before a batch starts, so it does not fail halfway for a reason known in advance.</summary>
public static class Preflight
{
    /// <summary>Null when a new file can be made in the folder; otherwise what is wrong, in plain words.</summary>
    public static string? CannotWrite(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".ddoddoconvert-{Guid.NewGuid():N}.tmp");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return null;
        }
        catch (UnauthorizedAccessException) { return Loc.Get("folder.noAccess"); }
        catch (PathTooLongException) { return Loc.Get("folder.pathLong"); }
        catch (DirectoryNotFoundException) { return Loc.Get("folder.notFound"); }
        catch (IOException ex) { return Loc.Get("folder.cannotCreate", ex.Message); }
        catch (ArgumentException) { return Loc.Get("folder.badName"); }
    }

    /// <summary>A generous guess of how big the new file can get, so the free space check errs on the safe side.</summary>
    public static long EstimateOutputBytes(long inputBytes, FileFormat from, FileFormat to)
    {
        double factor = to.Id switch
        {
            "jpg" or "png" when from.Category == Category.Document => 20,   // one picture per page
            "wav" => from.Id == "wav" ? 1 : 12,                    // uncompressed sound
            "flac" => 6,
            "bmp" => 12,                                            // uncompressed pictures
            "tiff" or "png" => from.Id is "jpg" or "heic" or "avif" or "webp" ? 8 : 2,
            _ => 2,
        };
        return (long)(inputBytes * factor) + 1024 * 1024;
    }

    /// <summary>Free space on the drive of the folder, or null when it cannot be read (network folders).</summary>
    public static long? FreeBytes(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return null;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Space to keep free on top of the estimate (Windows and other programs need some too).</summary>
    public const long Margin = 200L * 1024 * 1024;

    /// <summary>Drives where the batch may run out of space: (drive, needed bytes, free bytes).</summary>
    public static IReadOnlyList<(string Drive, long Need, long Free)> SpaceShortfalls(
        IEnumerable<(string Input, FileFormat From)> files, FileFormat to, string? outputFolder)
    {
        var need = new Dictionary<string, (long need, string folder)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (input, from) in files)
        {
            long size;
            try { size = new FileInfo(input).Length; } catch (Exception) { continue; }
            var folder = outputFolder ?? Path.GetDirectoryName(Path.GetFullPath(input))!;
            var root = Path.GetPathRoot(Path.GetFullPath(folder)) ?? folder;
            need.TryGetValue(root, out var cur);
            need[root] = (cur.need + EstimateOutputBytes(size, from, to), folder);
        }
        var list = new List<(string, long, long)>();
        foreach (var (root, (bytes, folder)) in need)
        {
            if (FreeBytes(folder) is long free && free < bytes + Margin) list.Add((root, bytes + Margin, free));
        }
        return list;
    }
}
