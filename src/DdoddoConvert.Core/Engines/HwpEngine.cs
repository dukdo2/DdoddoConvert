using System.Text;
using DdoddoConvert.Core.Engines.Hangul;

namespace DdoddoConvert.Core.Engines;

/// <summary>
/// Hangul documents (HWP, HWPX) without the Hangul program: their text, tables and pictures are read
/// here and written as a Word document (DOCX) or plain text. Other outputs (PDF, ODT, RTF, pictures)
/// go on from that DOCX through Word.
/// </summary>
public sealed class HwpEngine(OfficeEngine office) : IEngine
{
    internal static readonly string[] Outputs = ["docx", "pdf", "odt", "rtf", "txt"];

    public bool IsAvailable => true;

    public bool CanConvert(FileFormat from, FileFormat to) =>
        from.Family == DocFamily.Hangul && Outputs.Contains(to.Id) &&
        (to.Id is "docx" or "txt" || OfficeEngine.Has(DocFamily.Word));

    public async Task<IReadOnlyList<string>?> ConvertAsync(string input, FileFormat from, string output, FileFormat to, IProgress<double>? progress, CancellationToken ct)
    {
        progress?.Report(0.05);
        var doc = await Task.Run(() => Read(input, from), ct);
        ct.ThrowIfCancellationRequested();
        progress?.Report(0.3);
        if (to.Id == "txt")
        {
            await Task.Run(() =>
            {
                using var fs = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
                using var w = new StreamWriter(fs, new UTF8Encoding(true));
                w.Write(doc.ToText());
            }, ct);
        }
        else if (to.Id == "docx")
        {
            await Task.Run(() => doc.SaveDocx(output), ct);
        }
        else
        {
            var temp = Path.Combine(Path.GetTempPath(), "DdoddoConvert-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                var docx = Path.Combine(temp, "doc.docx");
                await Task.Run(() => doc.SaveDocx(docx), ct);
                await office.ConvertDocAsync(docx, FormatCatalog.Get("docx"), output, to,
                    new Progress<double>(p => progress?.Report(0.3 + p * 0.7)), ct);
            }
            finally
            {
                try { Directory.Delete(temp, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        progress?.Report(1);
        return null;
    }

    internal static HangulDoc Read(string input, FileFormat from)
    {
        HangulDoc doc;
        try
        {
            doc = from.Id == "hwpx" ? HwpxReader.Read(input) : HwpReader.Read(input);
        }
        catch (ConversionException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConversionException("파일을 열 수 없습니다. 다른 프로그램이 사용 중인지 확인해 주세요.", ex);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException or FormatException)
        {
            throw new ConversionException("한글 문서를 읽지 못했습니다. 파일이 손상되었을 수 있습니다.", ex);
        }
        if (doc.TextLength == 0 && doc.PictureCount == 0 && doc.TableCount == 0)
            throw new ConversionException("문서에서 옮길 글이나 그림을 찾지 못했습니다.");
        return doc;
    }

    public Task VerifyAsync(string output, FileFormat to, CancellationToken ct)
    {
        if (to.Id != "txt") return office.VerifyAsync(output, to, ct);
        var info = new FileInfo(output);
        if (!info.Exists || info.Length == 0) throw new ConversionException("텍스트 파일이 만들어지지 않았습니다.");
        return Task.CompletedTask;
    }
}
