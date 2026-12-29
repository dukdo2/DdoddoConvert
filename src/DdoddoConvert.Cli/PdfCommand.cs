using DdoddoConvert.Core;

namespace DdoddoConvert.Cli;

/// <summary>"ddcv pdf merge|split|extract|rotate": the PDF tools of the window from the command line.</summary>
public static class PdfCommand
{
    public const string Usage = """
        usage: ddcv <file> [target-ext] [output-folder]
               ddcv pdf merge   <a.pdf> <b.pdf> ... [--out <folder>]
               ddcv pdf split   <file.pdf> [--pages "1-3,4-6"] [--out <folder>]
               ddcv pdf extract <file.pdf> --pages "1-3,5" [--out <folder>]
               ddcv pdf rotate  <file.pdf> --rotate 90|180|270|-90 [--pages "1-3,5"] [--out <folder>]

          merge    joins the PDFs in the order given
          split    one PDF per page, or with --pages one PDF per comma-separated range
          extract  the given pages, in that order, into one PDF
          rotate   turns pages clockwise (-90 is counter-clockwise); all pages without --pages
          --out    folder for the new files (default: next to the input). Nothing is overwritten.
          Put the page list in quotes, so that the shell does not split it at the commas.
        """;

    public static bool IsHelp(string arg) => arg is "--help" or "-h" or "/?" or "help";

    public sealed record Options(string Action, IReadOnlyList<string> Inputs, string? Pages, int? Rotate, string? Out);

    /// <summary>Reads the arguments after "pdf". Returns null and what is wrong with them.</summary>
    public static Options? Parse(IReadOnlyList<string> args, out string? error)
    {
        error = null;
        if (args.Count == 0 || args[0] is not ("merge" or "split" or "extract" or "rotate"))
        {
            error = args.Count == 0 ? "a pdf command is needed: merge, split, extract or rotate" : "unknown pdf command " + args[0];
            return null;
        }
        var action = args[0];
        var inputs = new List<string>();
        string? pages = null, output = null;
        int? rotate = null;
        for (int i = 1; i < args.Count; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--", StringComparison.Ordinal)) { inputs.Add(a); continue; }
            if (a is not ("--pages" or "--rotate" or "--out")) { error = "unknown option " + a; return null; }
            if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal)) { error = a + " needs a value"; return null; }
            var value = args[++i];
            if (a == "--pages") pages = value;
            else if (a == "--out") output = value;
            else if (int.TryParse(value, out var degrees) && degrees is 90 or 180 or 270 or -90) rotate = degrees;
            else { error = "--rotate takes 90, 180, 270 or -90, not " + value; return null; }
        }

        if (inputs.Count == 0) error = "no input file";
        else if (action == "merge" && inputs.Count < 2) error = "merge needs two or more PDF files";
        else if (action != "merge" && inputs.Count > 1) error = $"{action} takes one file; put the page list in quotes (--pages \"1-3,5\")";
        else if (action == "extract" && string.IsNullOrWhiteSpace(pages)) error = "extract needs --pages";
        else if (action == "rotate" && rotate is null) error = "rotate needs --rotate";
        else if (action != "rotate" && rotate is not null) error = "--rotate is only for rotate";
        else if (action == "merge" && pages is not null) error = "merge does not take --pages";
        // An empty value would quietly mean "everything": say so instead.
        else if (pages is not null && string.IsNullOrWhiteSpace(pages)) error = "--pages is empty";
        else if (output is not null && (string.IsNullOrWhiteSpace(output) || output.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
            error = "--out is a folder, not a file name";
        return error is null ? new Options(action, inputs, pages, rotate, output) : null;
    }

    /// <summary>Runs "ddcv pdf ...". 0: done, 1: could not, 2: wrong arguments.</summary>
    public static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output)
    {
        if (args.Any(IsHelp))
        {
            output.WriteLine(Usage);
            return 0;
        }
        if (Parse(args, out var error) is not { } options)
        {
            output.WriteLine("error: " + error);
            output.WriteLine(Usage);
            return 2;
        }
        foreach (var input in options.Inputs)
        {
            var file = FormatDetector.Detect(input);
            if (file.Format?.Id != "pdf")
            {
                output.WriteLine($"error: {input}: {file.Error ?? "not a PDF"}");
                return 1;
            }
        }

        var converter = new Converter();
        string? folder;
        List<string> inputs;
        try
        {
            folder = options.Out is null ? null : Path.GetFullPath(options.Out);
            inputs = options.Inputs.Select(Path.GetFullPath).ToList();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            output.WriteLine("error: " + ex.Message);
            return 2;
        }
        var result = options.Action switch
        {
            "merge" => await converter.MergePdfsAsync(inputs, folder),
            "extract" => await converter.SplitPdfAsync(inputs[0], options.Pages, folder),
            "rotate" => await converter.RotatePdfAsync(inputs[0], options.Rotate!.Value, options.Pages, folder),
            _ when options.Pages is not null => await converter.SplitPdfRangesAsync(inputs[0], options.Pages, folder),
            _ => await converter.SplitPdfAsync(inputs[0], null, folder),
        };
        output.WriteLine($"{(result.Success ? "ok" : "fail")}: {result.Message}");
        foreach (var written in result.Outputs) output.WriteLine(written);
        return result.Success ? 0 : 1;
    }
}
