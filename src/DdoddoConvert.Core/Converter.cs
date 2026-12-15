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
    readonly HwpEngine hwp;

    public Converter(FfmpegEngine? ffmpeg = null)
    {
        this.ffmpeg = ffmpeg ?? new FfmpegEngine();
        hwp = new HwpEngine(office);
        // Its own picture engine: the size and quality options are for picture-to-picture only.
        docImage = new DocImageEngine(office, new ImageEngine(), hwp);
    }

    public bool HasFfmpeg => ffmpeg.IsAvailable;

    /// <summary>Size and quality of converted pictures.</summary>
    public ImageOptions ImageOptions { get => image.Options; set => image.Options = value; }
    /// <summary>Excel to PDF (and Excel to picture) page setup.</summary>
    public PageOptions PageOptions { get => office.PageOptions; set => office.PageOptions = value; }
    /// <summary>Size preset of converted videos (needs ffmpeg).</summary>
    public VideoOptions VideoOptions { get => ffmpeg.Options; set => ffmpeg.Options = value; }
    public static bool HasOffice(DocFamily f) => OfficeEngine.Has(f);

    /// <summary>
    /// While the returned object is held, Word/Excel/PowerPoint stay open between documents instead of
    /// starting again for every file. Dispose it when the batch is done.
    /// </summary>
    public IDisposable KeepOfficeOpen() => OfficeEngine.KeepOpen();

    IEngine? EngineFor(FileFormat from, FileFormat to)
    {
        if (from.Category == Category.Video && to.Category == Category.Audio)   // the sound of a video
            return ffmpeg.CanConvert(from, to) ? ffmpeg : windowsMedia.CanConvert(from, to) ? windowsMedia : null;
        if (from.Category == Category.Video && to.Id == "gif")   // an animated picture needs ffmpeg
            return ffmpeg.CanConvert(from, to) ? ffmpeg : null;
        if (from.Category != to.Category)
            return docImage.CanConvert(from, to) ? docImage : null;
        return from.Category switch
        {
            Category.Image => image.CanConvert(from, to) ? image : null,
            Category.Audio or Category.Video =>
                ffmpeg.CanConvert(from, to) ? ffmpeg : windowsMedia.CanConvert(from, to) ? windowsMedia : null,
            Category.Document when from.Family == DocFamily.Hangul => hwp.CanConvert(from, to) ? hwp : null,
            Category.Document => office.CanConvert(from, to) ? office : null,
            _ => null,
        };
    }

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
                DocFamily.Hangul => HwpEngine.Outputs,
                _ => FormatCatalog.PowerPointOut,
            },
        };
        // Then the other side: documents to pictures, pictures to documents, videos to their sound.
        string[] cross = from.Category switch
        {
            Category.Document => DocImageEngine.DocToImage,
            Category.Image => DocImageEngine.ImageToDoc,
            Category.Video => [.. FormatCatalog.AudioOut, "gif"],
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

    /// <summary>
    /// How many files of this kind can be converted at the same time. Office and video work one at a
    /// time (Office is one program; video already uses the whole graphics chip); pictures and sound
    /// are spread over the processor cores.
    /// </summary>
    public static int Parallelism(FileFormat from, FileFormat to)
    {
        if (from.Category == Category.Document && from.Id != "pdf") return 1;          // Office
        if (to.Category == Category.Document && to.Id != "pdf") return 1;              // Office (image -> docx, pdf -> word)
        if (from.Category == Category.Document && to.Category == Category.Document) return 1;
        if (from.Category == Category.Video) return 1;
        int cores = Environment.ProcessorCount;
        return from.Category switch
        {
            Category.Image => Math.Clamp(cores / 2, 1, 4),
            Category.Audio => Math.Clamp(cores / 4, 1, 2),
            _ => Math.Clamp(cores / 4, 1, 2),                                           // pdf -> pictures
        };
    }

    /// <summary>Things worth knowing before converting, e.g. "only the first sheet is kept".</summary>
    public static string? NoteFor(FileFormat from, FileFormat to) => (from.Id, to.Id) switch
    {
        _ when from.Family == DocFamily.Hangul => "한글 문서의 글·표·그림과 글자·문단 모양(글꼴, 크기, 굵게, 색, 정렬, 들여쓰기)을 옮깁니다. 머리말·쪽 번호처럼 일부 모양은 원본과 다를 수 있습니다.",
        _ when from.Category == Category.Video && to.Id == "gif" => $"앞부분 {FfmpegEngine.MaxGifSeconds}초까지, 초당 12장으로 움직이는 GIF를 만듭니다. 크기를 고르지 않으면 세로 480픽셀로 줄입니다.",
        _ when from.Category == Category.Video && to.Category == Category.Audio => "영상의 소리만 뽑아 음원 파일로 만듭니다. 소리가 없는 영상은 바꿀 수 없습니다.",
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

    // Office, the Windows media converter, the Windows PDF reader and the picture engine cannot use
    // paths of 260 characters or more, even where Windows itself allows them.
    internal const int MaxShortPath = 259;
    internal const string LongPathMessage = "파일 경로가 너무 깁니다(260자 이상). 파일을 더 짧은 경로의 폴더로 옮기거나 [다른 폴더]에 저장해 주세요.";

    public async Task<ConversionResult> ConvertAsync(string input, FileFormat from, FileFormat to, string? outputFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var reservations = new Reservations();
        var error = new System.Runtime.CompilerServices.StrongBox<Exception?>();
        var result = await ConvertCoreAsync(input, from, to, outputFolder, progress, error, ct);
        if (!result.Success && result.Message != "취소했습니다." && !result.Message.StartsWith("이미 "))
            ErrorLog.Write($"{Path.GetFileName(input)} ({from.Id}, {SizeOf(input)}) -> {to.Id}: {result.Message}", error.Value);
        return result;
    }

    static string SizeOf(string path)
    {
        try { return new FileInfo(path).Length.ToString("N0") + " B"; }
        catch (Exception) { return "?"; }
    }

    async Task<ConversionResult> ConvertCoreAsync(string input, FileFormat from, FileFormat to, string? outputFolder,
        IProgress<double>? progress, System.Runtime.CompilerServices.StrongBox<Exception?> lastError, CancellationToken ct)
    {
        // Same format: only the name can be wrong, unless the picture is resized or recompressed.
        // (a picture with a new size or without hidden data, a video with a smaller size)
        bool rewrite = (from.Category == Category.Image && image.CanConvert(from, to)) || (from.Category == Category.Video && ffmpeg.CanConvert(from, to));
        if (from == to && !rewrite)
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
                lastError.Value = ex;
                return new(input, null, false, "저장할 폴더에 파일을 만들 수 없습니다.");
            }
        }
        var engine = EngineFor(from, to);
        if (engine is null)
            return new(input, null, false, from.Family == DocFamily.Hangul
                ? $"한글 문서를 {to.Name}(으)로 바꾸려면 Microsoft Word가 필요합니다. DOCX나 TXT로는 바로 바꿀 수 있습니다."
                : from.Category == Category.Document && !HasOffice(from.Family)
                ? $"Microsoft {FormatCatalog.FamilyName(from.Family)}가 설치되어 있어야 이 문서를 바꿀 수 있습니다."
                : from.Category == Category.Video && to.Id == "gif"
                ? "영상을 GIF로 바꾸려면 ffmpeg가 필요합니다. 프로그램 폴더의 ffmpeg 폴더에 ffmpeg.exe를 넣어 주세요."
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
            lastError.Value = ex;
            return new(input, null, false, "저장할 폴더에 파일을 만들 수 없습니다.");
        }
        // Page files ("name-12.png") are a few characters longer than the planned name.
        int extra = from.Category == Category.Document && to.Category == Category.Image ? 6 : 0;
        if ((Path.GetFullPath(input).Length > MaxShortPath || output.Length + extra > MaxShortPath))
            return new(input, null, false, LongPathMessage);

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
            lastError.Value = ex;
            return new(input, null, false, ex.Message);
        }
        catch (Exception ex)
        {
            CleanUp(output, written);
            lastError.Value = ex;
            return new(input, null, false, "변환하지 못했습니다. (" + ex.GetType().Name + ": " + ex.Message + ")");
        }
    }

    /// <summary>
    /// Puts several pictures into one PDF, one picture per page, in the order given.
    /// The file is named after the first picture ("사진 외 3장.pdf").
    /// </summary>
    public async Task<ConversionResult> CombineToPdfAsync(IReadOnlyList<(string Path, FileFormat Format)> pictures, string? outputFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (pictures.Count == 0) return new("", null, false, "묶을 그림이 없습니다.");
        var first = pictures[0].Path;
        if (pictures.FirstOrDefault(p => Path.GetFullPath(p.Path).Length > MaxShortPath).Path is { } tooLong)
            return new(tooLong, null, false, LongPathMessage + " (" + Path.GetFileName(tooLong) + ")");
        using var reservations = new Reservations();
        string output;
        try
        {
            string folder = outputFolder ?? Path.GetDirectoryName(Path.GetFullPath(first))!;
            Directory.CreateDirectory(folder);
            var name = Path.GetFileNameWithoutExtension(first) + (pictures.Count > 1 ? $" 외 {pictures.Count - 1}장" : "");
            output = UniquePath(folder, name, ".pdf");
            if (output.Length > MaxShortPath) return new(first, null, false, LongPathMessage);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write($"PDF 묶기 ({pictures.Count}장): 폴더에 쓸 수 없음", ex);
            return new(first, null, false, "저장할 폴더에 파일을 만들 수 없습니다.");
        }
        try
        {
            await ImagePdf.CombineAsync(pictures, output, progress, ct);
            ct.ThrowIfCancellationRequested();
            await ImagePdf.VerifyAsync(output, pictures.Count);
            return new(first, output, true, $"완료 ({pictures.Count}쪽)");
        }
        catch (OperationCanceledException)
        {
            TryDelete(output);
            return new(first, null, false, "취소했습니다.");
        }
        catch (Exception ex)
        {
            TryDelete(output);
            var msg = ex is ConversionException ? ex.Message : "PDF로 묶지 못했습니다. (" + ex.GetType().Name + ": " + ex.Message + ")";
            ErrorLog.Write($"PDF 묶기 ({pictures.Count}장, 첫 파일 {Path.GetFileName(first)}): {msg}", ex);
            return new(first, null, false, msg);
        }
    }

    // ---------- PDF: join and take apart ----------

    /// <summary>Joins PDFs into one, in the order given. Named after the first ("보고서 외 2개.pdf").</summary>
    public Task<ConversionResult> MergePdfsAsync(IReadOnlyList<string> pdfs, string? outputFolder,
        IProgress<double>? progress = null, CancellationToken ct = default) =>
        PdfJobAsync(pdfs.Count == 0 ? "" : pdfs[0], outputFolder,
            first => Path.GetFileNameWithoutExtension(first) + (pdfs.Count > 1 ? $" 외 {pdfs.Count - 1}개" : ""),
            async output =>
            {
                await PdfTools.MergeAsync(pdfs, output, progress, ct);
                int pages = 0;
                foreach (var f in pdfs) pages += PdfTools.PageCount(f);
                await ImagePdf.VerifyAsync(output, pages);
                return ([output], $"완료 ({pdfs.Count}개, {pages}쪽)");
            }, $"PDF 합치기 ({pdfs.Count}개)", pdfs, ct);

    /// <summary>
    /// Takes pages out of a PDF: <paramref name="pages"/> like "1-3, 5" makes one new PDF of those pages;
    /// null makes one PDF per page ("보고서-1.pdf", "보고서-2.pdf", ...).
    /// </summary>
    public Task<ConversionResult> SplitPdfAsync(string pdf, string? pages, string? outputFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        int count;
        try { count = PdfTools.PageCount(pdf); }
        catch (ConversionException ex)
        {
            ErrorLog.Write($"PDF 나누기 {Path.GetFileName(pdf)}: {ex.Message}", ex.InnerException);
            return Task.FromResult(new ConversionResult(pdf, null, false, ex.Message));
        }
        catch (IOException) { return Task.FromResult(new ConversionResult(pdf, null, false, "파일을 열 수 없습니다. 다른 프로그램이 사용 중인지 확인해 주세요.")); }
        if (pages is not null)
        {
            var list = PdfTools.ParsePages(pages, count, out var error);
            if (list is null) return Task.FromResult(new ConversionResult(pdf, null, false, error!));
            var label = string.Join(",", pages.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries)).Replace('~', '-');
            return PdfJobAsync(pdf, outputFolder, first => $"{Path.GetFileNameWithoutExtension(first)} ({label}쪽)",
                async output =>
                {
                    await PdfTools.ExtractAsync(pdf, list, output, ct);
                    await ImagePdf.VerifyAsync(output, list.Count);
                    return ([output], $"완료 ({list.Count}쪽)");
                }, $"PDF 쪽 뽑기 {label}", [pdf], ct);
        }
        if (count == 1) return Task.FromResult(new ConversionResult(pdf, null, false, "이미 한 쪽짜리 PDF라 나누지 않았습니다."));
        return PdfJobAsync(pdf, outputFolder, first => Path.GetFileNameWithoutExtension(first),
            async output =>
            {
                // "output" is only the reserved base name; each page gets "-1", "-2", ...
                var folder = Path.GetDirectoryName(output)!;
                var name = Path.GetFileNameWithoutExtension(output);
                var written = await PdfTools.SplitAsync(pdf, (i, n) => UniquePath(folder, $"{name}-{i}", ".pdf"), progress, ct);
                foreach (var w in written) await ImagePdf.VerifyAsync(w, 1);
                return (written, $"완료 ({written.Count}쪽, 파일 {written.Count}개)");
            }, "PDF 쪽마다 나누기", [pdf], ct, reserveOnly: true);
    }

    async Task<ConversionResult> PdfJobAsync(string first, string? outputFolder, Func<string, string> nameFor,
        Func<string, Task<(IReadOnlyList<string> Written, string Message)>> work, string what, IReadOnlyList<string> inputs,
        CancellationToken ct, bool reserveOnly = false)
    {
        if (inputs.Count == 0) return new("", null, false, "PDF가 없습니다.");
        if (inputs.FirstOrDefault(p => Path.GetFullPath(p).Length > MaxShortPath) is { } tooLong)
            return new(tooLong, null, false, LongPathMessage + " (" + Path.GetFileName(tooLong) + ")");
        using var reservations = new Reservations();
        string output;
        try
        {
            string folder = outputFolder ?? Path.GetDirectoryName(Path.GetFullPath(first))!;
            Directory.CreateDirectory(folder);
            output = UniquePath(folder, nameFor(first), ".pdf");
            if (output.Length + (reserveOnly ? 6 : 0) > MaxShortPath) return new(first, null, false, LongPathMessage);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write($"{what}: 폴더에 쓸 수 없음", ex);
            return new(first, null, false, "저장할 폴더에 파일을 만들 수 없습니다.");
        }
        IReadOnlyList<string>? written = null;
        try
        {
            var (files, message) = await work(output);
            written = files;
            ct.ThrowIfCancellationRequested();
            return new(first, files[0], true, message) { Outputs = files };
        }
        catch (OperationCanceledException)
        {
            CleanUp(output, written);
            return new(first, null, false, "취소했습니다.");
        }
        catch (Exception ex)
        {
            CleanUp(output, written);
            var msg = ex is ConversionException ? ex.Message : "PDF를 만들지 못했습니다. (" + ex.GetType().Name + ": " + ex.Message + ")";
            ErrorLog.Write($"{what}, 첫 파일 {Path.GetFileName(first)}: {msg}", ex);
            return new(first, null, false, msg);
        }
    }

    // ---------- output names ----------

    // Names handed out to conversions still running, so two files converted at the same time
    // ("a.png" and "a.jpg" both to WEBP) never get the same new name.
    static readonly HashSet<string> reserved = new(StringComparer.OrdinalIgnoreCase);
    static readonly AsyncLocal<Reservations?> scope = new();

    sealed class Reservations : IDisposable
    {
        readonly Reservations? outer = scope.Value;
        internal readonly List<string> Paths = [];
        public Reservations() => scope.Value = this;
        public void Dispose()
        {
            lock (reserved) foreach (var p in Paths) reserved.Remove(p);
            scope.Value = outer;
        }
    }

    internal static string UniquePath(string folder, string name, string ext)
    {
        lock (reserved)
        {
            var p = Path.Combine(folder, name + ext);
            for (int i = 2; File.Exists(p) || Directory.Exists(p) || reserved.Contains(p); i++)
                p = Path.Combine(folder, $"{name} ({i}){ext}");
            if (scope.Value is { } s) { reserved.Add(p); s.Paths.Add(p); }
            return p;
        }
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
