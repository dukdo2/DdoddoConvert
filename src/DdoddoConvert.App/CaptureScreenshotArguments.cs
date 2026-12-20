namespace DdoddoConvert.App;

/// <summary>Parses the optional screenshot-only startup mode.</summary>
public static class CaptureScreenshotArguments
{
    public static bool TryParse(IReadOnlyList<string> args, out string? outputPath, out string? error)
    {
        outputPath = null;
        error = null;
        var optionIndex = -1;
        for (var i = 0; i < args.Count; i++)
        {
            if (!string.Equals(args[i], "--capture-screenshot", StringComparison.Ordinal)) continue;
            if (optionIndex >= 0)
            {
                error = "Use --capture-screenshot <path> once, with an output path.";
                return false;
            }
            optionIndex = i;
        }

        if (optionIndex < 0) return true;
        if (optionIndex != 0 || args.Count != 2 || string.IsNullOrWhiteSpace(args[1]) || args[1].StartsWith("--", StringComparison.Ordinal))
        {
            error = "Use --capture-screenshot <path> as the only command-line option.";
            return false;
        }

        outputPath = args[1];
        return true;
    }
}
