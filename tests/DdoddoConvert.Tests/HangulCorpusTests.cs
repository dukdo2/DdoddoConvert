using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;

namespace DdoddoConvert.Tests;

/// <summary>
/// Reads every .hwp/.hwpx under DDC_HWP_DIR (real documents on the developer's PC, never copied into
/// the repository) and writes a report. Skipped when the variable is not set.
/// </summary>
public class HangulCorpusTests
{
    [Fact]
    public void RealHangulDocumentsAreRead()
    {
        var dir = Environment.GetEnvironmentVariable("DDC_HWP_DIR");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        var outDir = Path.Combine(Samples.Root, "hwp-corpus");
        Directory.CreateDirectory(outDir);
        var report = new StringBuilder();
        int ok = 0, refused = 0, failed = 0, n = 0;
        var files = Directory.EnumerateFiles(dir, "*.hwp*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".hwp", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".hwpx", StringComparison.OrdinalIgnoreCase));
        foreach (var file in files)
        {
            n++;
            var d = FormatDetector.Detect(file);
            if (d.Format?.Family != DocFamily.Hangul) { failed++; report.AppendLine($"DETECT {d.Format?.Id ?? d.Error} | {file}"); continue; }
            try
            {
                var doc = HwpEngine.Read(file, d.Format);
                var docx = Path.Combine(outDir, $"{n:D4}.docx");
                if (File.Exists(docx)) File.Delete(docx);
                doc.SaveDocx(docx);
                using (var z = ZipFile.OpenRead(docx))
                using (var s = z.GetEntry("word/document.xml")!.Open())
                    XDocument.Load(s);   // must be well-formed
                File.WriteAllText(Path.Combine(outDir, $"{n:D4}.txt"), file + "\n\n" + doc.ToText());
                ok++;
                // How much of 한글's own preview text is found in what was read.
                string cover = "";
                if (d.Format.Id == "hwp")
                {
                    static string Norm(string s) => new(s.Where(c => !char.IsWhiteSpace(c) && c is not ('<' or '>')).ToArray());
                    var all = Norm(doc.ToText());
                    var words = Core.Engines.Hangul.HwpReader.PreviewText(file)
                        .Split([' ', '\r', '\n', '\t', '<', '>'], StringSplitOptions.RemoveEmptyEntries)
                        .Select(Norm).Where(w => w.Length >= 2).Take(150).ToList();
                    if (words.Count > 0)
                    {
                        double found = words.Count(w => all.Contains(w)) / (double)words.Count;
                        cover = $" cover={found:0.00}";
                    }
                }
                report.AppendLine($"OK text={doc.TextLength} tables={doc.TableCount} pictures={doc.PictureCount}{cover} | {n:D4} | {file}");
            }
            catch (ConversionException ex)
            {
                refused++;
                report.AppendLine($"REFUSED {ex.Message} | {file}");
            }
            catch (Exception ex)
            {
                failed++;
                report.AppendLine($"FAIL {ex.GetType().Name}: {ex.Message} | {file}\n{ex.StackTrace}");
            }
        }
        report.Insert(0, $"files={n} ok={ok} refused={refused} failed={failed}\n");
        File.WriteAllText(Path.Combine(outDir, "report.txt"), report.ToString());
        Assert.Equal(0, failed);
    }

    [Fact]
    public void DumpOneDocument()
    {
        var file = Environment.GetEnvironmentVariable("DDC_HWP_DUMP");
        if (string.IsNullOrEmpty(file)) return;
        File.WriteAllText(Path.Combine(Samples.Root, "hwp-dump.txt"), Core.Engines.Hangul.HwpReader.Dump(file));
    }
}

public class HangulTests
{
    [Theory]
    [InlineData("hwp")]
    [InlineData("hwpx")]
    public async Task TextTablesAndPicturesAreKept(string id)
    {
        var src = await Samples.Get(id);
        Assert.Equal(id, FormatDetector.Detect(src).Format?.Id);
        var doc = HwpEngine.Read(src, FormatCatalog.Get(id));
        var text = doc.ToText();
        Assert.Contains(HangulSamples.Text, text);
        foreach (var t in HangulSamples.CellTexts) Assert.Contains(t, text);
        Assert.Equal(1, doc.TableCount);
        Assert.Equal(1, doc.PictureCount);

        // The DOCX has the merged first row, the picture at its page size, and Word-readable XML.
        var dir = Path.Combine(Samples.Out, "hangul-" + id);
        var r = await new Converter().ConvertAsync(src, FormatCatalog.Get(id), FormatCatalog.Get("docx"), dir);
        Assert.True(r.Success, r.Message);
        using var z = ZipFile.OpenRead(r.Output!);
        string xml;
        using (var s = new StreamReader(z.GetEntry("word/document.xml")!.Open())) xml = s.ReadToEnd();
        Assert.Contains("<w:gridSpan w:val=\"2\"/>", xml);
        Assert.Contains("cx=\"1828800\"", xml);                    // 14400 HWPUNIT = 2 in = 1828800 EMU
        Assert.NotNull(z.GetEntry("word/media/image1.png"));
    }

    [Fact]
    public async Task HangulWithoutWordStillGivesDocxAndText()
    {
        var c = new Converter();
        var targets = c.TargetsFor(FormatCatalog.Get("hwp")).Select(t => t.Id).ToList();
        Assert.Contains("docx", targets);
        Assert.Contains("txt", targets);
        Assert.DoesNotContain("hwp", targets);
        Assert.NotNull(Converter.NoteFor(FormatCatalog.Get("hwp"), FormatCatalog.Get("pdf")));
        var src = await Samples.Get("hwp");
        var r = await c.ConvertAsync(src, FormatCatalog.Get("hwp"), FormatCatalog.Get("txt"), Path.Combine(Samples.Out, "hangul-txt"));
        Assert.True(r.Success, r.Message);
        Assert.Contains(HangulSamples.Text, File.ReadAllText(r.Output!));
    }

    [Fact]
    public void BrokenOrLockedHangulFilesSaySo()
    {
        var dir = Path.Combine(Samples.Out, "hangul-bad");
        Directory.CreateDirectory(dir);
        var bad = Path.Combine(dir, "bad.hwp");
        File.WriteAllBytes(bad, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 1, 2, 3]);
        var e = Assert.Throws<ConversionException>(() => HwpEngine.Read(bad, FormatCatalog.Get("hwp")));
        Assert.Contains("손상", e.Message);
        var badx = Path.Combine(dir, "bad.hwpx");
        File.WriteAllBytes(badx, [0x50, 0x4B, 3, 4, 0, 0]);
        Assert.Throws<ConversionException>(() => HwpEngine.Read(badx, FormatCatalog.Get("hwpx")));
    }
}
