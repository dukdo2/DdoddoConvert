using DdoddoConvert.Core.Engines;

namespace DdoddoConvert.Core;

public sealed record ConversionResult(string Input, string? Output, bool Success, string Message)
{
    /// <summary>Every file written (several when each page of a document became a picture).</summary>
    public IReadOnlyList<string> Outputs { get; init; } = Output is null ? [] : [Output];
}

/// <summary>Picks an engine, writes a new file next to the original (never over anything), and checks it.</summary>
public sealed class Converter
{
    readonly ImageEngine image = new();
    readonly WindowsMediaEngine windowsMedia = new();
    readonly FfmpegEngine ffmpeg;
    readonly OfficeEngine office = new();
    readonly DocImageEngine docImage;

    public Converter(FfmpegEngine? ffmpeg = null)
    {
        this.ffmpeg = ffmpeg ?? new FfmpegEngine();
        docImage = new DocImageEngine(office, image);
    }

    public bool HasFfmpeg => ffmpeg.IsAvailable;
    public static bool HasOffice(DocFamily f) => OfficeEngine.Has(f);

    IEngine? EngineFor(FileFormat from, FileFormat to) => from.Category != to.Category
        ? (docImage.CanConvert(from, to) ? docImage : null)
        : from.Category switch
    {
        Category.Image => image.CanConvert(from, to) ? image : null,
        Category.Audio or Category.Video =>
            ffmpeg.CanConvert(from, to) ? ffmpeg : windowsMedia.CanConvert(from, to) ? windowsMedia : null,
        Category.Document => office.CanConvert(from, to) ? office : null,
        _ => null,
    };

    /// <summary>Output formats offered for one input format, in screen order.</summary>
    public IReadOnlyList<FileFormat> TargetsFor(FileFormat from)
    {
        string[] order = from.Category switch
        {
            Category.Image => FormatCatalog.ImageOut,
            Category.Audio => FormatCatalog.AudioOut,
            Category.Video => FormatCatalog.VideoOut,
            _ => from.Family switch
            {
                DocFamily.Word => FormatCatalog.WordOut,
                DocFamily.Excel => FormatCatalog.ExcelOut,
                _ => FormatCatalog.PowerPointOut,
            },
        };
        // Then the other side: documents to pictures, pictures to documents.
        string[] cross = from.Category switch
        {
            Category.Document => DocImageEngine.DocToImage,
            Category.Image => DocImageEngine.ImageToDoc,
            _ => [],
        };
        return order.Concat(cross).Select(FormatCatalog.Get).Where(to => EngineFor(from, to) is not null).ToList();
    }

    /// <summary>
    /// Formats every one of the files can become (several files at once). A file whose name has the
    /// wrong extension also gets its real format, which just fixes the name.
    /// </summary>
    public IReadOnlyList<FileFormat> CommonTargets(IEnumerable<DetectedFile> files)
    {
        var list = files.Where(f => f.Format is not null).ToList();
        var formats = list.Select(f => f.Format!).Distinct().ToList();
        var candidates = list.Where(f => f.ExtensionMismatch).Select(f => f.Format!)
            .Concat(formats.SelectMany(TargetsFor)).Distinct();
        // A file already in the chosen format is skipped, so that format still counts as "possible" for it.
        return candidates
            .Where(t => formats.All(f => f == t || EngineFor(f, t) is not null))
            .ToList();
    }

    /// <summary>Things worth knowing before converting, e.g. "only the first sheet is kept".</summary>
    public static string? NoteFor(FileFormat from, FileFormat to) => (from.Id, to.Id) switch
    {
        (_, "csv") when from.Family == DocFamily.Excel => "CSV에는 첫 번째 시트의 값만 저장됩니다.",
        (_, "jpg" or "png") when from.Category == Category.Document => "한 쪽마다 그림 파일이 하나씩 만들어집니다. 여러 쪽이면 이름 뒤에 -1, -2처럼 쪽 번호가 붙습니다.",
        (_, "pdf" or "docx") when from.Category == Category.Image => "그림 한 장이 문서 한 쪽에 들어갑니다.",
        ("pdf", _) => "PDF를 Word 문서로 바꾸면 모양이 원본과 조금 달라질 수 있습니다.",
        (_, "txt") => "텍스트 파일에는 글자만 남고 서식과 그림은 빠집니다.",
        ("gif" or "webp", not ("gif" or "webp")) => "움직이는 그림이면 첫 장면만 저장됩니다.",
        (_, "ico") => "아이콘은 정사각형으로 맞추고, 256픽셀보다 크면 줄여서 저장합니다.",
        (_, "jpg" or "bmp") when from.Id is "png" or "webp" or "gif" or "tiff" or "ico" or "heic" or "avif" => "투명한 부분은 흰색으로 채워집니다.",
        _ => null,
    };

    public async Task<ConversionResult> ConvertAsync(string input, FileFormat from, FileFormat to, string? outputFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (from == to)
        {
            bool nameRight = to.Extensions.Contains(Path.GetExtension(input).TrimStart('.').ToLowerInvariant());
            if (nameRight) return new(input, null, false, $"이미 {to.Name} 형식이라 건너뛰었습니다.");
            // The content is already right, only the name was wrong: copy it under the right extension.
            try
            {
                string dir = outputFolder ?? Path.GetDirectoryName(Path.GetFullPath(input))!;
                Directory.CreateDirectory(dir);
                var fixedPath = UniquePath(dir, Path.GetFileNameWithoutExtension(input), to.OutputExtension);
                File.Copy(input, fixedPath, overwrite: false);
                return new(input, fixedPath, true, "완료 (내용은 그대로, 확장자만 바로잡음)");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(input, null, false, "저장할 폴더에 파일을 만들 수 없습니다.");
            }
        }
        var engine = EngineFor(from, to);
        if (engine is null)
            return new(input, null, false, from.Category == Category.Document && !HasOffice(from.Family)
                ? $"Microsoft {FormatCatalog.FamilyName(from.Family)}가 설치되어 있어야 이 문서를 바꿀 수 있습니다."
                : $"{from.Name}에서 {to.Name}(으)로는 바꿀 수 없습니다.");

        string folder = outputFolder ?? Path.GetDirectoryName(Path.GetFullPath(input))!;
        string output;
        try
        {
            Directory.CreateDirectory(folder);
            output = UniquePath(folder, Path.GetFileNameWithoutExtension(input), to.OutputExtension);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(input, null, false, "저장할 폴더에 파일을 만들 수 없습니다.");
        }

        IReadOnlyList<string>? written = null;
        try
        {
            written = await engine.ConvertAsync(input, from, output, to, progress, ct) ?? [output];
            ct.ThrowIfCancellationRequested();
            foreach (var w in written) await engine.VerifyAsync(w, to, ct);
            return new(input, written[0], true, written.Count > 1 ? $"완료 ({written.Count}쪽, 파일 {written.Count}개)" : "완료") { Outputs = written };
        }
        catch (OperationCanceledException)
        {
            CleanUp(output, written);
            return new(input, null, false, "취소했습니다.");
        }
        catch (ConversionException ex)
        {
            CleanUp(output, written);
            return new(input, null, false, ex.Message);
        }
        catch (Exception ex)
        {
            CleanUp(output, written);
            return new(input, null, false, "변환하지 못했습니다. (" + ex.GetType().Name + ": " + ex.Message + ")");
        }
    }

    internal static string UniquePath(string folder, string name, string ext)
    {
        var p = Path.Combine(folder, name + ext);
        for (int i = 2; File.Exists(p) || Directory.Exists(p); i++)
            p = Path.Combine(folder, $"{name} ({i}){ext}");
        return p;
    }

    static void CleanUp(string output, IReadOnlyList<string>? written)
    {
        TryDelete(output);
        foreach (var w in written ?? []) TryDelete(w);
    }

    static void TryDelete(string path)
    {
        for (int i = 0; i < 5; i++)
        {
            try { if (File.Exists(path)) File.Delete(path); return; }
            catch (IOException) { Thread.Sleep(200); }
            catch (UnauthorizedAccessException) { return; }
        }
    }
}
