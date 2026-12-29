using DdoddoConvert.Cli;
using DdoddoConvert.Core;

Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args.Length == 0 || PdfCommand.IsHelp(args[0]) && !File.Exists(args[0]))
{
    Console.WriteLine(PdfCommand.Usage);
    return args.Length == 0 ? 2 : 0;
}
// "pdf" is the PDF tools, unless it is the name of a file to look at or convert.
if (args[0] == "pdf" && (!File.Exists(args[0]) || args.Length > 1 && args[1] is "merge" or "split" or "extract" or "rotate"))
    return await PdfCommand.RunAsync(args[1..], Console.Out);

var file = FormatDetector.Detect(args[0]);
if (file.Format is null)
{
    Console.WriteLine("error: " + file.Error);
    return 1;
}
var conv = new Converter();
var targets = conv.CommonTargets([file]);
Console.WriteLine($"format: {file.Format.Id} ({FormatCatalog.CategoryName(file.Format.Category)})" +
                  (file.ExtensionMismatch ? $"  [name says {file.NamedFormat!.Id}]" : ""));
Console.WriteLine("targets: " + string.Join(" ", targets.Select(t => t.Id)));
if (args.Length < 2) return 0;

var to = FormatCatalog.FromExtension(args[1]);
if (to is null)
{
    Console.WriteLine("error: unknown target " + args[1]);
    return 2;
}
var note = Converter.NoteFor(file.Format, to);
if (note is not null) Console.WriteLine("note: " + note);
var sw = System.Diagnostics.Stopwatch.StartNew();
var r = await conv.ConvertAsync(file.Path, file.Format, to, args.Length > 2 ? args[2] : null);
Console.WriteLine($"{(r.Success ? "ok" : "fail")}: {r.Message} {r.Output} ({sw.ElapsedMilliseconds} ms)");
return r.Success ? 0 : 1;
