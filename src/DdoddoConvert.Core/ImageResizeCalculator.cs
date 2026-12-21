namespace DdoddoConvert.Core;

/// <summary>Works out the size of a picture after "longest side at most N pixels": the shape is kept and nothing is enlarged.</summary>
public static class ImageResizeCalculator
{
    /// <summary>The sizes offered on screen (0 = keep the original size).</summary>
    public static readonly IReadOnlyList<int> Presets = [0, 3840, 2560, 1920, 1280, 800];

    /// <summary>True when a picture of this size has to be made smaller for the limit (<paramref name="maxSide"/> of 0 or less keeps everything).</summary>
    public static bool NeedsShrink(int width, int height, int maxSide) =>
        maxSide > 0 && Math.Max(width, height) > maxSide;

    /// <summary>
    /// The new width and height: the longest side becomes <paramref name="maxSide"/> and the other side follows
    /// in proportion (at least 1 pixel). A picture whose longest side is already within the limit is returned as it is.
    /// </summary>
    public static (int Width, int Height) Fit(int width, int height, int maxSide)
    {
        if (width <= 0 || height <= 0 || !NeedsShrink(width, height, maxSide)) return (width, height);
        double scale = (double)maxSide / Math.Max(width, height);
        int w = width >= height ? maxSide : Math.Max(1, (int)Math.Round(width * scale, MidpointRounding.AwayFromZero));
        int h = height > width ? maxSide : Math.Max(1, (int)Math.Round(height * scale, MidpointRounding.AwayFromZero));
        return (w, h);
    }
}
