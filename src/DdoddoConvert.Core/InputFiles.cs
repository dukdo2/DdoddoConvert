namespace DdoddoConvert.Core;

/// <summary>A file to convert, and where it sits inside a dropped folder ("사진\2024"; null for a file dropped on its own).</summary>
public sealed record InputFile(string Path, string? RelativeFolder);

/// <summary>Turns dropped files and folders into the list of files; folders are searched with their subfolders.</summary>
public static class InputFiles
{
    public const int Limit = 5000;

    public sealed record Expanded(List<InputFile> Files, bool HadFolder, bool Truncated);

    public static Expanded Expand(IEnumerable<string> paths, int limit = Limit)
    {
        var list = new List<InputFile>();
        bool hadFolder = false, truncated = false;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            // Hidden and system files, and links to other places (which can loop), are left out.
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };
        foreach (var raw in paths)
        {
            if (list.Count >= limit) { truncated = true; break; }
            var p = Path.GetFullPath(raw);
            if (Directory.Exists(p))
            {
                hadFolder = true;
                var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p)) ?? p;
                List<string> found;
                try { found = Directory.EnumerateFiles(p, "*", options).Order(StringComparer.OrdinalIgnoreCase).ToList(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                foreach (var f in found)
                {
                    if (list.Count >= limit) { truncated = true; break; }
                    list.Add(new InputFile(f, Path.GetRelativePath(parent, Path.GetDirectoryName(f)!)));
                }
            }
            else list.Add(new InputFile(p, null));
        }
        return new(list, hadFolder, truncated);
    }

    /// <summary>The folder a converted file goes to: the chosen folder, plus the file's place inside a dropped folder.</summary>
    public static string? OutputFolder(InputFile file, string? chosenFolder, bool keepFolders) =>
        chosenFolder is null ? null
        : keepFolders && file.RelativeFolder is { Length: > 0 } rel && rel != "." ? Path.Combine(chosenFolder, rel)
        : chosenFolder;
}
