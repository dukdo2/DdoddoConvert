using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace DdoddoConvert.Core.Engines;

/// <summary>
/// Documents through the Microsoft Office installed on this PC (Word, Excel, PowerPoint).
/// Each job starts its own hidden Office instance on an STA thread, opens the file read-only
/// with alerts and macros off, saves the new format, and closes only what it opened.
/// </summary>
public sealed class OfficeEngine : IEngine
{
    static readonly Lazy<bool> word = new(() => Registered("Word.Application"));
    static readonly Lazy<bool> excel = new(() => Registered("Excel.Application"));
    static readonly Lazy<bool> powerPoint = new(() => Registered("PowerPoint.Application"));

    static bool Registered(string progId) => Type.GetTypeFromProgID(progId) is not null;

    public bool IsAvailable => word.Value || excel.Value || powerPoint.Value;

    public static bool Has(DocFamily f) => f switch
    {
        DocFamily.Word => word.Value,
        DocFamily.Excel => excel.Value,
        DocFamily.PowerPoint => powerPoint.Value,
        _ => false,
    };

    public bool CanConvert(FileFormat from, FileFormat to) =>
        from.Category == Category.Document && to.Category == Category.Document && from != to && Has(from.Family) &&
        from.Family switch
        {
            DocFamily.Word => FormatCatalog.WordOut.Contains(to.Id),
            DocFamily.Excel => FormatCatalog.ExcelOut.Contains(to.Id),
            DocFamily.PowerPoint => FormatCatalog.PowerPointOut.Contains(to.Id),
            _ => false,
        };

    /// <summary>Page setup for Excel to PDF (also the PDF step of Excel to picture).</summary>
    public PageOptions PageOptions { get; set; } = PageOptions.Default;

    // Office asks for a password in a dialog when given none; a dummy one makes it fail instead.
    const string NoPassword = "\u0001DdoddoConvert";

    public async Task<IReadOnlyList<string>?> ConvertAsync(string input, FileFormat from, string output, FileFormat to, IProgress<double>? progress, CancellationToken ct)
    {
        await ConvertDocAsync(input, from, output, to, progress, ct);
        return null;
    }

    /// <summary>Any Office input to any Office output, also used for the PDF step of document-to-image.</summary>
    internal async Task ConvertDocAsync(string input, FileFormat from, string output, FileFormat to, IProgress<double>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        output = Path.GetFullPath(output);
        // Office opens a private copy in a new folder (same file name), never the original:
        // - when Office was stopped while opening a file, it asks "open it anyway?" the next time that
        //   file is opened, in a window nobody sees, and waits forever; a new path never matches;
        // - the original is never locked or touched by Office.
        var copyDir = Path.Combine(Path.GetTempPath(), "DdoddoConvert-" + Guid.NewGuid().ToString("N"));
        string copy;
        try
        {
            Directory.CreateDirectory(copyDir);
            copy = Path.Combine(copyDir, Path.GetFileName(input));
            if (copy.Length > 259) copy = Path.Combine(copyDir, "doc" + Path.GetExtension(input));
            await Task.Run(() => File.Copy(Path.GetFullPath(input), copy), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteDir(copyDir);
            throw new ConversionException("파일을 열 수 없습니다. 다른 프로그램이 사용 중인지 확인해 주세요.", ex);
        }
        catch (OperationCanceledException) { TryDeleteDir(copyDir); throw; }
        try { await ConvertCopyAsync(copy, from, output, to, progress, ct).ConfigureAwait(false); }
        finally { TryDeleteDir(copyDir); }
    }

    static void TryDeleteDir(string dir)
    {
        for (int i = 0; i < 5; i++)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); return; }
            catch (IOException) { Thread.Sleep(200); }       // Office may let go of the file a moment later
            catch (UnauthorizedAccessException) { Thread.Sleep(200); }
        }
    }

    Task ConvertCopyAsync(string input, FileFormat from, string output, FileFormat to, IProgress<double>? progress, CancellationToken ct)
    {
        var page = PageOptions;   // the choice at the time the job starts
        return RunSta(() =>
        {
            progress?.Report(0.1);
            // Starting Office right after another instance quit sometimes fails for a moment: try again.
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    switch (from.Family)
                    {
                        case DocFamily.Word: Word(input, from, output, to); break;
                        case DocFamily.Excel: Excel(input, from, output, to, page); break;
                        case DocFamily.PowerPoint: PowerPoint(input, output, to); break;
                    }
                    break;
                }
                catch (Exception ex) when (attempt < 3 && Transient(ex) && job?.Stopped != true)
                {
                    CloseApps();   // a program that failed once is not trusted again
                    try { if (File.Exists(output)) File.Delete(output); } catch (IOException) { }
                    if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                    Thread.Sleep(1500 * attempt);
                }
            }
            progress?.Report(1);
        }, input, ct);
    }

    static bool Transient(Exception ex)
    {
        if (ex is ConversionException { InnerException: null }) return false;   // e.g. Office not installed
        var com = ex as COMException ?? ex.InnerException as COMException;
        if (ex is ConversionException && ex.Message.Contains("암호")) return false;
        if (com is null) return ex is ConversionException && ex.InnerException is not null;   // could not start Office
        return true;
    }

    static void Word(string input, FileFormat from, string output, FileFormat to)
    {
        int format = to.Id switch
        {
            "docx" => 16, "doc" => 0, "rtf" => 6, "txt" => 2, "html" => 10, "pdf" => 17, "xps" => 18, "odt" => 23,
            _ => throw new ArgumentException(to.Id),
        };
        dynamic app = Acquire("Word.Application", "Word");
        dynamic? doc = null;
        try
        {
            app.Visible = false;
            app.DisplayAlerts = 0;                 // wdAlertsNone
            app.AutomationSecurity = 3;            // msoAutomationSecurityForceDisable: no macros
            try { app.Options.ConfirmConversions = false; } catch { }
            try
            {
                doc = app.Documents.Open(FileName: input, ConfirmConversions: false, ReadOnly: true,
                    AddToRecentFiles: false, PasswordDocument: NoPassword, Visible: false, NoEncodingDialog: true);
            }
            catch (COMException ex) { throw OpenError(ex); }
            if (to.Id == "txt")
                doc.SaveAs2(FileName: output, FileFormat: format, AddToRecentFiles: false, Encoding: 65001);
            else
                doc.SaveAs2(FileName: output, FileFormat: format, AddToRecentFiles: false);
        }
        finally
        {
            if (doc is not null) { try { doc.Close(SaveChanges: 0); } catch { } Release(doc); }
        }
    }

    static void Excel(string input, FileFormat from, string output, FileFormat to, PageOptions page)
    {
        dynamic app = Acquire("Excel.Application", "Excel");
        dynamic? wb = null;
        try
        {
            app.Visible = false;
            app.DisplayAlerts = false;
            app.ScreenUpdating = false;
            app.AskToUpdateLinks = false;
            app.EnableEvents = false;
            app.AutomationSecurity = 3;
            try
            {
                if (from.Id == "csv")
                {
                    // Opening a CSV directly uses the PC's legacy code page; read it with the right one.
                    app.Workbooks.OpenText(Filename: input, Origin: CsvCodePage(input), DataType: 1, Comma: true,
                        TextQualifier: 1, Local: false);
                    wb = app.ActiveWorkbook;
                }
                else
                {
                    wb = app.Workbooks.Open(Filename: input, UpdateLinks: 0, ReadOnly: true, Password: NoPassword,
                        IgnoreReadOnlyRecommended: true, AddToMru: false, Notify: false);
                }
            }
            catch (COMException ex) { throw OpenError(ex); }
            try { wb.CheckCompatibility = false; } catch { }
            if (to.Id == "pdf")
            {
                int? paper = null;
                if (page.Active)
                {
                    ApplyPageSetup(app, wb, page);
                    paper = page.Paper switch { PaperChoice.A4 => 9, PaperChoice.A3 => 8, PaperChoice.Letter => 1, _ => null };
                    if (paper is null)
                        try { dynamic first = wb.Worksheets[1]; paper = Convert.ToInt32(first.PageSetup.PaperSize); Release(first); } catch { }
                }
                wb.ExportAsFixedFormat(Type: 0, Filename: output);
                if (page.Active)
                {
                    try { PdfTools.ShrinkEnlargedPages(output, paper); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        throw new ConversionException("쪽 설정에 맞춰 PDF 쪽 크기를 맞추지 못했습니다.", ex);
                    }
                }
            }
            else
            {
                int format = to.Id switch
                {
                    "xlsx" => 51, "xls" => 56, "csv" => 62, "ods" => 60,
                    _ => throw new ArgumentException(to.Id),
                };
                wb.SaveAs(Filename: output, FileFormat: format, AddToMru: false);
            }
        }
        finally
        {
            if (wb is not null) { try { wb.Close(SaveChanges: false); } catch { } Release(wb); }
        }
    }

    /// <summary>
    /// Sets orientation, fit and paper on every sheet of the opened (read-only) workbook; the file itself is never saved.
    /// Chart sheets take orientation and paper only (fitting is a worksheet setting).
    /// </summary>
    static void ApplyPageSetup(dynamic app, dynamic wb, PageOptions page)
    {
        bool batched = false;
        try { app.PrintCommunication = false; batched = true; } catch { }   // much faster; Excel 2010 and later
        try
        {
            foreach (dynamic sheet in wb.Worksheets)
            {
                try { Setup(sheet.PageSetup, fit: true); }
                finally { Release(sheet); }
            }
            // Chart sheets set while printer communication is off come out several times too big: set them normally.
            if (batched) { try { app.PrintCommunication = true; } catch { } batched = false; }
            foreach (dynamic chart in wb.Charts)
            {
                try { Setup(chart.PageSetup, fit: false); }
                finally { Release(chart); }
            }
        }
        catch (COMException ex)
        {
            throw new ConversionException("Excel이 쪽 설정(방향·맞춤·용지)을 바꾸지 못했습니다. 이 PC에 프린터가 하나도 없으면 바꿀 수 없습니다. 쪽 설정을 '원본대로'로 두고 다시 해 보세요.", ex);
        }
        finally
        {
            if (batched) try { app.PrintCommunication = true; } catch { }
        }

        void Setup(dynamic ps, bool fit)
        {
            try
            {
                if (page.Orientation != PageOrientationChoice.Keep)
                    ps.Orientation = page.Orientation == PageOrientationChoice.Landscape ? 2 : 1;   // xlLandscape / xlPortrait
                if (page.Paper != PaperChoice.Keep)
                    ps.PaperSize = page.Paper switch { PaperChoice.A3 => 8, PaperChoice.Letter => 1, _ => 9 };   // xlPaperA3 / Letter / A4
                if (fit && page.Fit != PageFitChoice.Keep)
                {
                    ps.Zoom = false;
                    ps.FitToPagesWide = 1;
                    // false = as many pages tall as needed
                    ps.FitToPagesTall = page.Fit == PageFitChoice.Page ? 1 : (object)false;
                }
            }
            finally { Release(ps); }
        }
    }

    static void PowerPoint(string input, string output, FileFormat to)
    {
        int format = to.Id switch
        {
            "pptx" => 24, "ppt" => 1, "odp" => 35, "pdf" => 32,
            _ => throw new ArgumentException(to.Id),
        };
        // PowerPoint runs as one shared instance: if the user already has it open we must not quit it.
        dynamic app = Acquire("PowerPoint.Application", "PowerPoint");
        dynamic? pres = null;
        try
        {
            try { app.DisplayAlerts = 1; } catch { }      // ppAlertsNone
            try { app.AutomationSecurity = 3; } catch { }
            try
            {
                // ReadOnly, Untitled = false, WithWindow = false
                pres = app.Presentations.Open(input + "::" + NoPassword + "::", -1, 0, 0);
            }
            catch (COMException ex) { throw OpenError(ex); }
            pres.SaveAs(output, format);
        }
        finally
        {
            if (pres is not null) { try { pres.Close(); } catch { } Release(pres); }
        }
    }

    /// <summary>A Word document holding one picture, scaled down to fit the page.</summary>
    internal Task ImageToDocxAsync(string png, string output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        output = Path.GetFullPath(output);
        return RunSta(() =>
        {
            for (int attempt = 1; ; attempt++)
            {
                try { ImageToDocx(png, output); break; }
                catch (Exception ex) when (attempt < 3 && Transient(ex) && job?.Stopped != true)
                {
                    CloseApps();   // a program that failed once is not trusted again
                    try { if (File.Exists(output)) File.Delete(output); } catch (IOException) { }
                    Thread.Sleep(1500 * attempt);
                }
            }
        }, png, ct);
    }

    static void ImageToDocx(string png, string output)
    {
        dynamic app = Acquire("Word.Application", "Word");
        dynamic? doc = null;
        try
        {
            app.Visible = false;
            app.DisplayAlerts = 0;
            doc = app.Documents.Add();
            dynamic setup = doc.PageSetup;
            float usableW = (float)setup.PageWidth - (float)setup.LeftMargin - (float)setup.RightMargin;
            float usableH = (float)setup.PageHeight - (float)setup.TopMargin - (float)setup.BottomMargin;
            dynamic shape = doc.InlineShapes.AddPicture(FileName: png, LinkToFile: false, SaveWithDocument: true);
            float w = (float)shape.Width, h = (float)shape.Height;
            float scale = Math.Min(1f, Math.Min(usableW / w, usableH / h));
            if (scale < 1f)
            {
                shape.LockAspectRatio = -1;
                shape.Width = w * scale;
            }
            doc.SaveAs2(FileName: output, FileFormat: 16, AddToRecentFiles: false);
        }
        finally
        {
            if (doc is not null) { try { doc.Close(SaveChanges: 0); } catch { } Release(doc); }
        }
    }

    static int CsvCodePage(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return 65001;
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return 1200;
        try { new UTF8Encoding(false, true).GetString(bytes); return 65001; }
        catch (DecoderFallbackException) { return 949; }
    }

    // ---------- Office programs kept open between documents ----------

    /// <summary>The Office process this job uses (0 if it is one the user already had open).</summary>
    sealed class Job { public volatile int Pid; public volatile bool Stopped; }
    [ThreadStatic] static Job? job;

    sealed class OpenApp(object app, int pid) { public dynamic App = app; public readonly int Pid = pid; }
    // Per Office thread: if a thread is given up (Office hung), its programs are never reused.
    [ThreadStatic] static Dictionary<string, OpenApp>? openApps;
    static int keepOpen;

    /// <summary>While held, finished jobs leave Word/Excel/PowerPoint running for the next document.</summary>
    internal static IDisposable KeepOpen()
    {
        Interlocked.Increment(ref keepOpen);
        return new Releaser(() =>
        {
            if (Interlocked.Decrement(ref keepOpen) == 0) OfficeThread.Post(CloseApps);
        });
    }

    /// <summary>Closes every Office program this program opened (waits a few seconds). For program exit.</summary>
    public static void Shutdown()
    {
        var done = new ManualResetEventSlim();
        OfficeThread.Post(() => { CloseApps(); done.Set(); });
        done.Wait(TimeSpan.FromSeconds(10));
    }

    sealed class Releaser(Action action) : IDisposable
    {
        int done;
        public void Dispose() { if (Interlocked.Exchange(ref done, 1) == 0) action(); }
    }

    static string ExeName(string progId) => progId switch
    {
        "Word.Application" => "WINWORD",
        "Excel.Application" => "EXCEL",
        _ => "POWERPNT",
    };

    /// <summary>An Office program for this job: the one left open by the previous job if it still answers, or a new one.</summary>
    static dynamic Acquire(string progId, string name)
    {
        openApps ??= [];
        if (openApps.TryGetValue(progId, out var open))
        {
            if (Answers(open.App))
            {
                if (job is not null) job.Pid = open.Pid;
                return open.App;
            }
            openApps.Remove(progId);
            ReleaseCom(open.App);
        }
        var (app, pid) = Create(progId, name);
        if (job is not null) job.Pid = pid;
        openApps[progId] = new OpenApp(app, pid);
        return app;
    }

    static bool Answers(dynamic app)
    {
        try { _ = (string)app.Name; return true; }
        catch (Exception) { return false; }
    }

    static (object app, int pid) Create(string progId, string name)
    {
        var type = Type.GetTypeFromProgID(progId)
            ?? throw new ConversionException($"Microsoft {name}가 설치되어 있어야 이 문서를 바꿀 수 있습니다.");
        var exe = ExeName(progId);
        var before = System.Diagnostics.Process.GetProcessesByName(exe).Select(p => p.Id).ToHashSet();
        object app;
        try { app = Activator.CreateInstance(type)!; }
        catch (Exception ex) { throw new ConversionException($"Microsoft {name}를 시작하지 못했습니다.", ex); }
        // Remember only a process that was not running before: never touch the user's own Office window.
        var started = System.Diagnostics.Process.GetProcessesByName(exe).Select(p => p.Id).Where(id => !before.Contains(id)).ToList();
        return (app, started.Count == 1 ? started[0] : 0);
    }

    /// <summary>
    /// Closes the Office programs this thread opened. A program that holds a document we did not open
    /// (the user opened a file while it was running hidden) is shown instead of closed, so nothing is lost.
    /// </summary>
    static void CloseApps()
    {
        if (openApps is null || openApps.Count == 0) return;
        foreach (var (progId, open) in openApps)
        {
            var app = open.App;
            try
            {
                int count = progId switch
                {
                    "Word.Application" => (int)app.Documents.Count,
                    "Excel.Application" => (int)app.Workbooks.Count,
                    _ => (int)app.Presentations.Count,
                };
                if (count == 0)
                {
                    if (progId == "Word.Application") app.Quit(SaveChanges: 0); else app.Quit();
                }
                else if (open.Pid > 0 && progId != "PowerPoint.Application")
                {
                    app.Visible = true;
                    try { app.UserControl = true; } catch { }
                }
            }
            catch (Exception) { /* already gone */ }
            ReleaseCom(app);
        }
        openApps.Clear();
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    static ConversionException OpenError(COMException ex)
    {
        var m = ex.Message ?? "";
        if (m.Contains("암호") || m.Contains("password", StringComparison.OrdinalIgnoreCase))
            return new("암호가 걸린 문서는 바꿀 수 없습니다. 암호를 푼 뒤 다시 시도해 주세요.", ex);
        return new("문서를 열지 못했습니다. 파일이 손상되었거나 Office가 읽지 못하는 형식입니다.", ex);
    }

    static void Release(object? o) => ReleaseCom(o);

    static void ReleaseCom(object? o)
    {
        try { if (o is not null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); }
        catch (Exception) { }
    }

    /// <summary>One STA thread that does all Office work in order and keeps the open programs.</summary>
    static class OfficeThread
    {
        static readonly object gate = new();
        static System.Collections.Concurrent.BlockingCollection<Action>? queue;

        public static void Post(Action a)
        {
            lock (gate)
            {
                if (queue is null) Start();
                queue!.Add(a);
            }
        }

        static void Start()
        {
            var q = new System.Collections.Concurrent.BlockingCollection<Action>();
            var t = new Thread(() =>
            {
                foreach (var a in q.GetConsumingEnumerable())
                {
                    try { a(); } catch (Exception) { }
                }
            }) { IsBackground = true, Name = "Office" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            queue = q;
        }

        /// <summary>The thread is stuck in Office: leave it behind and move waiting work to a new one.</summary>
        public static void Abandon()
        {
            lock (gate)
            {
                var old = queue;
                queue = null;
                if (old is null) return;
                old.CompleteAdding();
                Start();
                while (old.TryTake(out var a)) queue!.Add(a);
            }
        }
    }

    /// <summary>
    /// Runs Office work on the Office thread. If Office stops answering (a hidden dialog, a hang) or the
    /// user cancels, the Office process this job uses is ended so nothing waits forever.
    /// </summary>
    static async Task RunSta(Action work, string input, CancellationToken ct)
    {
        var current = new Job();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        OfficeThread.Post(() =>
        {
            if (current.Stopped || ct.IsCancellationRequested) { tcs.TrySetCanceled(); return; }
            job = current;
            bool failed = false;
            try { work(); tcs.TrySetResult(); }
            catch (Exception ex)
            {
                failed = true;
                tcs.TrySetException(ex is ConversionException ? ex : new ConversionException("문서 변환 중 오류가 났습니다. " + ex.Message, ex));
            }
            finally
            {
                job = null;
                // After a failure start fresh next time; outside a batch close right away (as before).
                if (failed || current.Stopped || Volatile.Read(ref keepOpen) == 0) CloseApps();
            }
        });

        long size = 0;
        try { size = new FileInfo(input).Length; } catch (IOException) { }
        var limit = TimeSpan.FromMinutes(3 + size / (5 * 1024 * 1024));
        // Cancelling does not stop Office in the middle of a document: a Word that was killed can hang the
        // next start (its "start in safe mode?" question is invisible). The document finishes, then the
        // converter sees the cancel and deletes what was made. Only a stuck Office is killed (below).
        using var stop = new CancellationTokenSource();
        var done = await Task.WhenAny(tcs.Task, Task.Delay(limit, stop.Token)).ConfigureAwait(false);
        if (done == tcs.Task) { stop.Cancel(); await tcs.Task.ConfigureAwait(false); return; }

        current.Stopped = true;
        if (current.Pid > 0)
            try { using var p = System.Diagnostics.Process.GetProcessById(current.Pid); p.Kill(); } catch (Exception) { }
        var after = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(15))).ConfigureAwait(false);
        if (after != tcs.Task) OfficeThread.Abandon();
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        throw new ConversionException("Office가 응답하지 않아 변환을 멈췄습니다. 이 파일을 Office에서 직접 열어 경고 창이 뜨는지 확인해 주세요.");
    }

    public Task VerifyAsync(string output, FileFormat to, CancellationToken ct) => Task.Run(() =>
    {
        var info = new FileInfo(output);
        if (!info.Exists || info.Length == 0) throw new ConversionException("문서 파일이 만들어지지 않았습니다.");
        var head = new byte[8];
        using (var fs = info.OpenRead()) fs.ReadAtLeast(head, Math.Min(8, (int)info.Length), false);
        bool ok = to.Id switch
        {
            "pdf" => Encoding.ASCII.GetString(head, 0, 4) == "%PDF",
            "doc" or "xls" or "ppt" => head.AsSpan().SequenceEqual(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }),
            "docx" or "xlsx" or "pptx" or "odt" or "ods" or "odp" or "xps" => ZipOk(output),
            "rtf" => Encoding.ASCII.GetString(head, 0, 5) == "{\\rtf",
            _ => true,
        };
        if (!ok) throw new ConversionException("만든 문서가 올바른 형식이 아닙니다.");
    }, ct);

    static bool ZipOk(string path)
    {
        try { using var z = ZipFile.OpenRead(path); return z.Entries.Count > 0; }
        catch (InvalidDataException) { return false; }
    }
}