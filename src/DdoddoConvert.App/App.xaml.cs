using System.IO;
using System.Windows;
using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;

namespace DdoddoConvert.App;

public partial class App : Application
{
    public static string? CaptureScreenshotPath { get; private set; }

    public static string StateFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DdoddoConvert");

    /// <summary>Files handed over by other copies of the program (Explorer right-click starts one program per file).</summary>
    public static string PendingFolder { get; } = Path.Combine(StateFolder, "pending");

    Mutex? primary;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (!CaptureScreenshotArguments.TryParse(e.Args, out var capturePath, out var argumentError))
        {
            MessageBox.Show(argumentError, "DdoddoConvert", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(2);
            return;
        }
        CaptureScreenshotPath = capturePath;

        // With several files chosen in Explorer, only the first copy opens a window; the others pass their file on and end.
        primary = new Mutex(true, @"Local\DdoddoConvert.Primary", out bool first);
        var files = e.Args.Where(a => !a.StartsWith('/') && File.Exists(a)).ToArray();
        if (!first && files.Length > 0 && HandOver(files))
        {
            Shutdown();
            return;
        }
        ErrorLog.Folder = Path.Combine(StateFolder, "logs");
        // Language and colours first: the windows pick up the texts and brushes when they are made.
        // Screenshot captures use defaults and must not read or write the user's settings.
        var saved = CaptureScreenshotPath is null
            ? AppSettings.Load(Path.Combine(StateFolder, "settings.json"))
            : new AppSettings();
        Loc.Set(saved.Language);
        ThemeManager.Start(saved.ThemeMode);
        // Anything not handled elsewhere: write it down and keep the program open where possible.
        DispatcherUnhandledException += (_, args) =>
        {
            ErrorLog.Write("처리하지 못한 오류 (화면)", args.Exception);
            MessageBox.Show(SR.Get("app.unexpected") + args.Exception.Message,
                SR.Get("app.name"), MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            ErrorLog.Write("처리하지 못한 오류 (종료)", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            ErrorLog.Write("처리하지 못한 오류 (작업)", args.Exception);
            args.SetObserved();
        };
        base.OnStartup(e);
    }

    static bool HandOver(string[] files)
    {
        try
        {
            Directory.CreateDirectory(PendingFolder);
            var name = Path.Combine(PendingFolder, Guid.NewGuid().ToString("N"));
            File.WriteAllLines(name + ".tmp", files.Select(Path.GetFullPath));
            File.Move(name + ".tmp", name + ".txt");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Takes the files other copies passed on (see <see cref="HandOver"/>).</summary>
    public static List<string> TakePending()
    {
        var list = new List<string>();
        try
        {
            if (!Directory.Exists(PendingFolder)) return list;
            foreach (var f in Directory.EnumerateFiles(PendingFolder, "*.txt"))
            {
                try
                {
                    list.AddRange(File.ReadAllLines(f).Where(l => l.Length > 0));
                    File.Delete(f);
                }
                catch (IOException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Never leave a hidden Word/Excel/PowerPoint behind.
        OfficeEngine.Shutdown();
        base.OnExit(e);
    }
}
