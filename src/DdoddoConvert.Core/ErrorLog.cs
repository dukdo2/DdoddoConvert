using DdoddoConvert.Core.Update;

namespace DdoddoConvert.Core;

/// <summary>
/// A small text file on this PC that records why conversions failed, so a problem report can include it.
/// Off until the program sets <see cref="Folder"/>. Nothing is sent anywhere.
/// </summary>
public static class ErrorLog
{
    const long MaxBytes = 512 * 1024;
    static readonly object gate = new();

    public static string? Folder { get; set; }
    public static string? FilePath => Folder is null ? null : Path.Combine(Folder, "errors.log");

    public static void Write(string what, Exception? ex = null)
    {
        var path = FilePath;
        if (path is null) return;
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(Folder!);
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(path, Path.Combine(Folder!, "errors.old.log"), overwrite: true);
                var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {AppVersion.Current} · Windows {Environment.OSVersion.Version}\n{what}\n";
                if (ex is not null) text += ex + "\n";
                File.AppendAllText(path, text + "\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the log must never break the program */ }
        }
    }
}
