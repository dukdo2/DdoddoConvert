using DdoddoConvert.Core.Engines;
using ImageMagick;

namespace DdoddoConvert.Tests;

/// <summary>1.6.1: safely unload the background-removal model after it is idle.</summary>
public sealed class Release161MemoryTests
{
    [Fact]
    public void Unload_is_idempotent_when_no_session_is_loaded()
    {
        BackgroundRemover.UnloadSession();
        BackgroundRemover.UnloadSession();

        Assert.False(BackgroundRemover.IsSessionLoaded);
    }

    [Fact]
    public void Loaded_model_can_be_unloaded_and_used_again_when_available()
    {
        if (!OnnxMaskProvider.IsModelReady) return;

        var provider = new OnnxMaskProvider();
        using var image = new MagickImage(MagickColors.White, 8, 8);
        var oldTimeout = BackgroundRemover.SessionIdleTimeout;
        BackgroundRemover.SessionIdleTimeout = Timeout.InfiniteTimeSpan;
        try
        {
            BackgroundRemover.UnloadSession();
            provider.CreateMask(image, CancellationToken.None);
            Assert.True(BackgroundRemover.IsSessionLoaded);

            BackgroundRemover.UnloadSession();
            Assert.False(BackgroundRemover.IsSessionLoaded);

            provider.CreateMask(image, CancellationToken.None);
            Assert.True(BackgroundRemover.IsSessionLoaded);
        }
        finally
        {
            BackgroundRemover.UnloadSession();
            BackgroundRemover.SessionIdleTimeout = oldTimeout;
        }
    }
}
