using System.Globalization;

namespace Foundry.Core.Infrastructure;

/// <summary>
/// Short-scale (UK/US) abbreviation of large integers into words for tight UI cells  -
/// e.g. <c>2_100_000_000_000_000</c> -> <c>"2.1 quadrillion"</c>, <c>100_000_000</c> ->
/// <c>"100 million"</c>. Values below 1,000 are returned plain. Pure, allocation-light, and
/// culture-invariant so the rendered text is stable. Scales up to quintillion, which covers the
/// full <see cref="long"/> range (max ~= 9.2 quintillion). The exact figure should still be shown
/// in a tooltip where precision matters (this is a display abbreviation, not a lossless format).
/// </summary>
public static class NumberWords
{
    // Index 0 is the units scale (no suffix); each step divides by 1,000.
    private static readonly string[] Scales =
    {
        "", " thousand", " million", " billion", " trillion", " quadrillion", " quintillion",
    };

    /// <summary>
    /// Abbreviate <paramref name="value"/> to a short-scale word form with up to
    /// <paramref name="maxDecimals"/> decimal places (trailing zeros trimmed). Numbers with
    /// magnitude below 1,000 are returned as their plain integer string.
    /// </summary>
    public static string Abbreviate(long value, int maxDecimals = 1)
    {
        if (maxDecimals < 0)
        {
            maxDecimals = 0;
        }

        // Cast before Abs so long.MinValue does not overflow.
        double abs = Math.Abs((double)value);
        if (abs < 1000d)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        int scale = 0;
        while (abs >= 1000d && scale < Scales.Length - 1)
        {
            abs /= 1000d;
            scale++;
        }

        double rounded = Math.Round(abs, maxDecimals, MidpointRounding.AwayFromZero);
        // A round-up can tip the value to the next scale (e.g. 999,999,999 -> "1 billion").
        if (rounded >= 1000d && scale < Scales.Length - 1)
        {
            rounded /= 1000d;
            scale++;
        }

        var format = "0." + new string('#', maxDecimals);
        var sign = value < 0 ? "-" : string.Empty;
        return sign + rounded.ToString(format, CultureInfo.InvariantCulture) + Scales[scale];
    }
}
