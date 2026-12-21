using System.Globalization;

namespace DdoddoConvert.Core;

/// <summary>The total file size before and after a conversion, as in "12.4 MB → 3.1 MB (-75%)".</summary>
public static class SizeSummaryFormatter
{
    static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>A file size with one decimal from KB up ("512 B", "3.1 MB"). The decimal mark follows the language in use.</summary>
    public static string FormatBytes(long bytes) => FormatBytes(bytes, Loc.Culture);

    public static string FormatBytes(long bytes, CultureInfo culture)
    {
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1024 && unit < Units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{(long)value} {Units[0]}" : string.Format(culture, "{0:0.0} {1}", value, Units[unit]);
    }

    /// <summary>
    /// The change in percent, rounded to a whole number: "-75%", "+12%" or "0%". Null when there was nothing to compare with
    /// (the original total is not above zero).
    /// </summary>
    public static string? FormatChange(long original, long converted)
    {
        if (original <= 0) return null;
        int percent = (int)Math.Round((converted - original) * 100.0 / original, MidpointRounding.AwayFromZero);
        return percent > 0 ? $"+{percent}%" : $"{percent}%";
    }

    /// <summary>"12.4 MB → 3.1 MB (-75%)"; without the brackets when the original total is zero.</summary>
    public static string Format(long original, long converted) => Format(original, converted, Loc.Culture);

    public static string Format(long original, long converted, CultureInfo culture)
    {
        var text = $"{FormatBytes(original, culture)} → {FormatBytes(converted, culture)}";
        var change = FormatChange(original, converted);
        return change is null ? text : $"{text} ({change})";
    }
}
