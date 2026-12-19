using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace DdoddoConvert.Core.Engines;

/// <summary>Audio and video through the media converter built into Windows (no extra download).</summary>
public sealed class WindowsMediaEngine : IEngine
{
    public bool IsAvailable => true;

    internal static readonly string[] AudioOut = ["mp3", "wav", "m4a", "flac", "wma"];
    internal static readonly string[] VideoOut = ["mp4", "wmv"];

    public bool CanConvert(FileFormat from, FileFormat to) => from != to && (from.Category, to.Category) switch
    {
        (Category.Audio, Category.Audio) => AudioOut.Contains(to.Id),
        (Category.Video, Category.Video) => VideoOut.Contains(to.Id),
        (Category.Video, Category.Audio) => AudioOut.Contains(to.Id),     // the sound of a video
        _ => false,
    };

    static MediaEncodingProfile Profile(FileFormat to) => to.Id switch
    {
        "mp3" => MediaEncodingProfile.CreateMp3(AudioEncodingQuality.High),
        "wav" => MediaEncodingProfile.CreateWav(AudioEncodingQuality.High),
        "m4a" => MediaEncodingProfile.CreateM4a(AudioEncodingQuality.High),
        "flac" => MediaEncodingProfile.CreateFlac(AudioEncodingQuality.High),
        "wma" => MediaEncodingProfile.CreateWma(AudioEncodingQuality.High),
        "mp4" => MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Auto),
        "wmv" => MediaEncodingProfile.CreateWmv(VideoEncodingQuality.Auto),
        _ => throw new ArgumentException(to.Id),
    };

    public async Task<IReadOnlyList<string>?> ConvertAsync(string input, FileFormat from, string output, FileFormat to, IProgress<double>? progress, CancellationToken ct)
    {
        var src = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(input));
        if (from.Category == Category.Video && to.Category == Category.Audio && !await HasSound(src))
            throw new ConversionException(Loc.Get("media.noAudio"));
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(output))!);
        var dst = await folder.CreateFileAsync(Path.GetFileName(output), CreationCollisionOption.FailIfExists);

        var profile = Profile(to);
        if (from.Category == Category.Audio || to.Category == Category.Audio) profile.Video = null;
        await KeepSourceAudio(src, profile);

        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
        var prepared = await transcoder.PrepareFileTranscodeAsync(src, dst, profile);
        if (!prepared.CanTranscode && profile.Video is not null)
        {
            // "Auto" cannot always read the source size (e.g. some WMV files): spell it out.
            var explicitProfile = await ExplicitVideoProfile(src, to);
            if (explicitProfile is not null)
                prepared = await transcoder.PrepareFileTranscodeAsync(src, dst, explicitProfile);
        }
        if (!prepared.CanTranscode)
            throw new ConversionException(prepared.FailureReason switch
            {
                TranscodeFailureReason.CodecNotFound => Loc.Get("media.noCodec"),
                TranscodeFailureReason.InvalidProfile => Loc.Get("media.badProfile"),
                _ => Loc.Get("media.readFail"),
            });
        var p = new Progress<double>(v => progress?.Report(v / 100.0));
        try
        {
            await prepared.TranscodeAsync().AsTask(ct, p);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ConversionException(Loc.Get("media.convertFail"), ex);
        }
        return null;
    }

    static async Task<bool> HasSound(StorageFile src)
    {
        try { return (await MediaEncodingProfile.CreateFromFileAsync(src)).Audio is not null; }
        catch { return true; }   // unknown: let the converter try and report its own error
    }

    static async Task<MediaEncodingProfile?> ExplicitVideoProfile(StorageFile src, FileFormat to)
    {
        VideoEncodingProperties? v;
        try { v = (await MediaEncodingProfile.CreateFromFileAsync(src)).Video; }
        catch { return null; }
        if (v is null || v.Width == 0 || v.Height == 0) return null;
        var p = to.Id == "wmv"
            ? MediaEncodingProfile.CreateWmv(VideoEncodingQuality.HD1080p)
            : MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        p.Video.Width = v.Width & ~1u;
        p.Video.Height = v.Height & ~1u;
        double fps = 30;
        if (v.FrameRate.Numerator > 0 && v.FrameRate.Denominator > 0)
        {
            p.Video.FrameRate.Numerator = v.FrameRate.Numerator;
            p.Video.FrameRate.Denominator = v.FrameRate.Denominator;
            fps = (double)v.FrameRate.Numerator / v.FrameRate.Denominator;
        }
        p.Video.Bitrate = (uint)Math.Clamp(p.Video.Width * p.Video.Height * fps * 0.1, 500_000, 40_000_000);
        await KeepSourceAudio(src, p);
        return p;
    }

    /// <summary>Keep the source's channel count and sample rate where the target allows it.</summary>
    static async Task KeepSourceAudio(StorageFile src, MediaEncodingProfile profile)
    {
        if (profile.Audio is null) return;
        try
        {
            var props = await MediaEncodingProfile.CreateFromFileAsync(src);
            var a = props.Audio;
            if (a is null) return;
            if (a.ChannelCount is 1 or 2) profile.Audio.ChannelCount = a.ChannelCount;
            if (a.SampleRate is 44100 or 48000) profile.Audio.SampleRate = a.SampleRate;
            // Uncompressed audio: the bitrate is fixed by rate x channels x bits and must match.
            if (profile.Audio.Subtype is "PCM" or "Float" && profile.Audio.BitsPerSample > 0)
                profile.Audio.Bitrate = profile.Audio.SampleRate * profile.Audio.ChannelCount * profile.Audio.BitsPerSample;
        }
        catch { /* best effort: the profile defaults are fine */ }
    }

    public async Task VerifyAsync(string output, FileFormat to, CancellationToken ct)
    {
        TimeSpan length;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(output));
            var props = await MediaEncodingProfile.CreateFromFileAsync(file);
            bool ok = to.Category == Category.Video ? props.Video is not null : props.Audio is not null;
            if (!ok) throw new ConversionException(Loc.Get(to.Category == Category.Video ? "media.noVideoOut" : "media.noAudioOut"));
            length = to.Category == Category.Video
                ? (await file.Properties.GetVideoPropertiesAsync()).Duration
                : (await file.Properties.GetMusicPropertiesAsync()).Duration;
        }
        catch (ConversionException) { throw; }
        catch (Exception ex) { throw new ConversionException(Loc.Get("media.reopenFail"), ex); }
        if (length <= TimeSpan.Zero && new FileInfo(output).Length < 1024)
            throw new ConversionException(Loc.Get("media.zeroLength"));
    }
}

