namespace DdoddoConvert.Core.Engines;

public interface IEngine
{
    /// <summary>False when the program it needs is missing on this PC (Office, ffmpeg).</summary>
    bool IsAvailable { get; }
    bool CanConvert(FileFormat from, FileFormat to);
    /// <summary>
    /// Writes <paramref name="output"/> (which does not exist yet). Progress is 0..1.
    /// Returns the files written when they are not just <paramref name="output"/> (e.g. one image per page), else null.
    /// </summary>
    Task<IReadOnlyList<string>?> ConvertAsync(string input, FileFormat from, string output, FileFormat to, IProgress<double>? progress, CancellationToken ct);
    /// <summary>Opens the finished file again; throws <see cref="ConversionException"/> if it is not usable.</summary>
    Task VerifyAsync(string output, FileFormat to, CancellationToken ct);
}

/// <summary>A failure with a message meant for the user.</summary>
public sealed class ConversionException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Trying again cannot help (a password is needed).</summary>
    public bool Permanent { get; init; }
}
