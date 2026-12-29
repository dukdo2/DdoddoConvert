using DdoddoConvert.Core.Engines;

namespace DdoddoConvert.Core;

public sealed record ConversionResult(string Input, string? Output, bool Success, string Message)
{
    /// <summary>Nothing to do (already in that format, a one-page PDF): shown quietly, not logged as an error.</summary>
    public bool Skipped { get; init; }
    /// <summary>Stopped by the person.</summary>
    public bool Cancelled { get; init; }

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

    /// <summary>Releases an idle background-removal model and asks the runtime to reclaim managed memory.</summary>
    public static void TrimIdleMemory()
    {
        BackgroundRemover.UnloadSession();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
    }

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
        _ when from.Family == DocFamily.Hangul => Loc.Get("note.hangul"),
        _ when from.Category == Category.Video && to.Id == "gif" => Loc.Get("note.videoGif", FfmpegEngine.MaxGifSeconds),
        _ when from.Category == Category.Video && to.Category == Category.Audio => Loc.Get("note.videoAudio"),
        (_, "csv") when from.Family == DocFamily.Excel => Loc.Get("note.csv"),
        (_, "jpg" or "png") when from.Category == Category.Document => Loc.Get("note.docImages"),
        (_, "pdf" or "docx") when from.Category == Category.Image => Loc.Get("note.imageDoc"),
        ("pdf", _) => Loc.Get("note.pdfWord"),
        (_, "txt") => Loc.Get("note.txt"),
        ("gif" or "webp", not ("gif" or "webp")) => Loc.Get("note.animated"),
        (_, "ico") => Loc.Get("note.ico"),
        (_, "jpg" or "bmp") when from.Id is "png" or "webp" or "gif" or "tiff" or "ico" or "heic" or "avif" => Loc.Get("note.transparent"),
        _ => null,
    };

    // Office, the Windows media converter, the Windows PDF reader and the picture engine cannot use
    // paths of 260 characters or more, even where Windows itself allows them.
    internal const int MaxShortPath = 259;
    internal static string LongPathMessage => Loc.Get("msg.longPath");

    public async Task<ConversionResult> ConvertAsync(string input, FileFormat from, FileFormat to, string? outputFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var reservations = new Reservations();
        var error = new System.Runtime.CompilerServices.StrongBox<Exception?>();
        var result = await ConvertCoreAsync(input, from, to, outputFolder, progress, error, ct);
        if (!result.Success && !result.Cancelled && !result.Skipped)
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
            if (nameRight) return new(input, null, false, Loc.Get("msg.skippedSame", to.Name)) { Skipped = true };
            // The content is already right, only the name was wrong: copy it under the right extension.
            try
            {
                string dir = outputFolder ?? Path.GetDirectoryName(Path.GetFullPath(input))!;
                Directory.CreateDirectory(dir);
                var fixedPath = UniquePath(dir, Path.GetFileNameWithoutExtension(input), to.OutputExtension);
                File.Copy(input, fixedPath, overwrite: false);
                return new(input, fixedPath, true, Loc.Get("msg.doneFixedExt"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError.Value = ex;
                return new(input, null, false, Loc.Get("msg.cannotCreate"));
            }
        }
        var engine = EngineFor(from, to);
        if (engine is null)
            return new(input, null, false, from.Family == DocFamily.Hangul
                ? Loc.Get("msg.hangulNeedsWord", to.Name)
                : from.Category == Category.Document && !HasOffice(from.Family)
                ? Loc.Get("msg.officeNeeded", FormatCatalog.FamilyName(from.Family))
                : from.Category == Category.Video && to.Id == "gif"
                ? Loc.Get("msg.ffmpegGif")
                : Loc.Get("msg.cannotConvert", from.Name, to.Name));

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
            return new(input, null, false, Loc.Get("msg.cannotCreate"));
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
            return new(input, written[0], true, written.Count > 1 ? Loc.Get("msg.donePagesFiles", written.Count) : Loc.Get("msg.done")) { Outputs = written };
        }
        catch (OperationCanceledException)
        {
            CleanUp(output, written);
            return new(input, null, false, Loc.Get("msg.cancelled")) { Cancelled = true };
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
            return new(input, null, false, Loc.Get("msg.failed", ex.GetType().Name, ex.Message));
        }
    }

    /// <summary>
    /// Puts several pictures into one PDF, one picture per page, in the order given.
    /// The file is named after the first picture ("사진 외 3장.pdf").
    /// </summary>
    public async Task<ConversionResult> CombineToPdfAsync(IReadOnlyList<(string Path, FileFormat Format)> pictures, string? outputFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (pictures.Count == 0) return new("", null, false, Loc.Get("msg.noPictures"));
        var first = pictures[0].Path;
        if (pictures.FirstOrDefault(p => Path.GetFullPath(p.Path).Length > MaxShortPath).Path is { } tooLong)
            return new(tooLong, null, false, LongPathMessage + " (" + Path.GetFileName(tooLong) + ")");
        using var reservations = new Reservations();
        string output;
        try
        {
            string folder = outputFolder ?? Path.GetDirectoryName(Path.GetFullPath(first))!;
            Directory.CreateDirectory(folder);
            var name = Path.GetFileNameWithoutExtension(first) + (pictures.Count > 1 ? Loc.Get("msg.nameMorePictures", pictures.Count - 1) : "");
            output = UniquePath(folder, name, ".pdf");
            if (output.Length > MaxShortPath) return new(first, null, false, LongPathMessage);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write($"PDF 묶기 ({pictures.Count}장): 폴더에 쓸 수 없음", ex);
            return new(first, null, false, Loc.Get("msg.cannotCreate"));
        }
        try
        {
            await ImagePdf.CombineAsync(pictures, output, progress, ct);
            ct.ThrowIfCancellationRequested();
            await ImagePdf.VerifyAsync(output, pictures.Count);
            return new(first, output, true, Loc.Get("msg.donePages", pictures.Count));
        }
        catch (OperationCanceledException)
        {
            TryDelete(output);
            return new(first, null, false, Loc.Get("msg.cancelled")) { Cancelled = true };
        }
        catch (Exception ex)
        {
            TryDelete(output);
            var msg = ex is ConversionException ? ex.Message : Loc.Get("msg.combineFail", ex.GetType().Name, ex.Message);
            ErrorLog.Write($"PDF 묶기 ({pictures.Count}장, 첫 파일 {Path.GetFileName(first)}): {msg}", ex);
            return new(first, null, false, msg);
        }
    }

    // ---------- PDF: join and take apart ----------

    /// <summary>Joins PDFs into one, in the order given. Named after the first ("보고서 외 2개.pdf").</summary>
    public Task<ConversionResult> MergePdfsAsync(IReadOnlyList<string> pdfs, string? outputFolder,
        IProgress<double>? progress = null, CancellationToken ct = default) =>
        PdfJobAsync(pdfs.Count == 0 ? "" : pdfs[0], outputFolder,
            first => Path.GetFileNameWithoutExtension(first) + (pdfs.Count > 1 ? Loc.Get("msg.nameMorePdfs", pdfs.Count - 1) : ""),
            async output =>
            {
                await PdfTools.MergeAsync(pdfs, output, progress, ct);
                int pages = 0;
                foreach (var f in pdfs) pages += PdfTools.PageCount(f);
                await ImagePdf.VerifyAsync(output, pages);
                return ([output], Loc.Get("msg.doneMerged", pdfs.Count, pages));
            }, $"PDF 합치기 ({pdfs.Count}개)", pdfs, ct);

    /// <summary>
    /// Takes pages out of a PDF: <paramref name="pages"/> like "1-3, 5" makes one new PDF of those pages;
    /// null makes one PDF per page ("보고서-1.pdf", "보고서-2.pdf", ...).
    /// </summary>
    public Task<ConversionResult> SplitPdfAsync(string pdf, string? pages, string? outputFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!TryPageCount(pdf, "PDF 나누기", out int count, out var failed)) return Task.FromResult(failed!);
        if (pages is not null)
        {
            var list = PdfTools.ParsePages(pages, count, out var error);
            if (list is null) return Task.FromResult(new ConversionResult(pdf, null, false, error!));
            var label = string.Join(",", pages.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries)).Replace('~', '-');
            return PdfJobAsync(pdf, outputFolder, first => Loc.Get("msg.nameExtract", Path.GetFileNameWithoutExtension(first), label),
                async output =>
                {
                    await PdfTools.ExtractAsync(pdf, list, output, ct);
                    await ImagePdf.VerifyAsync(output, list.Count);
                    return ([output], Loc.Get("msg.donePages", list.Count));
                }, $"PDF 쪽 뽑기 {label}", [pdf], ct);
        }
        if (count == 1) return Task.FromResult(new ConversionResult(pdf, null, false, Loc.Get("msg.alreadyOnePage")) { Skipped = true });
        return PdfJobAsync(pdf, outputFolder, first => Path.GetFileNameWithoutExtension(first),
            async output =>
            {
                // "output" is only the reserved base name; each page gets "-1", "-2", ...
                var folder = Path.GetDirectoryName(output)!;
                var name = Path.GetFileNameWithoutExtension(pdf);
                var written = await PdfTools.SplitAsync(pdf, (i, n) => UniquePath(folder, $"{name}-{i}", ".pdf"), progress, ct);
                foreach (var w in written) await ImagePdf.VerifyAsync(w, 1);
                return (written, Loc.Get("msg.donePagesFiles", written.Count));
            }, "PDF 쪽마다 나누기", [pdf], ct, reserveOnly: true);
    }

    /// <summary>
    /// Makes one PDF for each part of <paramref name="ranges"/> ("1-3, 4-6" makes "보고서_p1-3.pdf" and "보고서_p4-6.pdf").
    /// </summary>
    public Task<ConversionResult> SplitPdfRangesAsync(string pdf, string ranges, string? outputFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!TryPageCount(pdf, "PDF 구간 나누기", out int count, out var failed)) return Task.FromResult(failed!);
        var list = PdfTools.ParseRanges(ranges, count, out var error);
        if (list is null) return Task.FromResult(new ConversionResult(pdf, null, false, error!));
        return PdfJobAsync(pdf, outputFolder, first => Path.GetFileNameWithoutExtension(first),
            async output =>
            {
                var written = await PdfTools.SplitRangesAsync(pdf, Path.GetDirectoryName(output)!, ranges, ct, progress);
                for (int i = 0; i < written.Count; i++)
                    await ImagePdf.VerifyAsync(written[i], Math.Abs(list[i].To - list[i].From) + 1);
                return (written, Loc.Get("msg.donePagesFiles", written.Count));
            }, $"PDF 구간 나누기 {ranges}", [pdf], ct, reserveOnly: true);
    }

    /// <summary>
    /// Turns pages clockwise by 90, 180 or 270 degrees (-90 is 270) into a new PDF ("보고서 (회전).pdf").
    /// <paramref name="pages"/> like "1-3, 5" turns only those pages; null or blank turns all of them.
    /// </summary>
    public Task<ConversionResult> RotatePdfAsync(string pdf, int degrees, string? pages, string? outputFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (PdfTools.NormalizeRotation(degrees) is null)
            return Task.FromResult(new ConversionResult(pdf, null, false, Loc.Get("pdf.badAngle", degrees)));
        if (!TryPageCount(pdf, "PDF 쪽 회전", out int count, out var failed)) return Task.FromResult(failed!);
        int turned = count;
        if (!string.IsNullOrWhiteSpace(pages))
        {
            var list = PdfTools.ParsePages(pages, count, out var error);
            if (list is null) return Task.FromResult(new ConversionResult(pdf, null, false, error!));
            turned = list.Distinct().Count();
        }
        return PdfJobAsync(pdf, outputFolder, first => Loc.Get("msg.nameRotated", Path.GetFileNameWithoutExtension(first)),
            async output =>
            {
                await PdfTools.RotateAsync(pdf, output, degrees, pages, ct);
                progress?.Report(0.9);
                await ImagePdf.VerifyAsync(output, count);
                progress?.Report(1);
                return ([output], Loc.Get("msg.doneRotated", turned));
            }, $"PDF 쪽 회전 {degrees}", [pdf], ct);
    }

    /// <summary>The page count, or the result to show when the file cannot be read.</summary>
    static bool TryPageCount(string pdf, string what, out int count, out ConversionResult? failed)
    {
        failed = null;
        count = 0;
        try { count = PdfTools.PageCount(pdf); return true; }
        catch (ConversionException ex)
        {
            ErrorLog.Write($"{what} {Path.GetFileName(pdf)}: {ex.Message}", ex.InnerException);
            failed = new(pdf, null, false, ex.Message);
        }
        catch (IOException) { failed = new(pdf, null, false, Loc.Get("msg.fileInUse")); }
        return false;
    }

    async Task<ConversionResult> PdfJobAsync(string first, string? outputFolder, Func<string, string> nameFor,
        Func<string, Task<(IReadOnlyList<string> Written, string Message)>> work, string what, IReadOnlyList<string> inputs,
        CancellationToken ct, bool reserveOnly = false)
    {
        if (inputs.Count == 0) return new("", null, false, Loc.Get("msg.noPdf"));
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
            return new(first, null, false, Loc.Get("msg.cannotCreate"));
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
            return new(first, null, false, Loc.Get("msg.cancelled")) { Cancelled = true };
        }
        catch (Exception ex)
        {
            CleanUp(output, written);
            var msg = ex is ConversionException ? ex.Message : Loc.Get("msg.pdfFail", ex.GetType().Name, ex.Message);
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
