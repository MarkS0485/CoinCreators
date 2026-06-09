using System.Globalization;

namespace CoinCreatorsWebsite.Areas.Admin.Models;

/// <summary>
/// Money is always integer satoshis internally; this formats it for display.
/// 1 BTC = 100,000,000 satoshis.
/// </summary>
public static class Sats
{
    public const long PerBtc = 100_000_000L;

    /// <summary>Formats a satoshi amount as a BTC string with 8 decimal places.</summary>
    public static string ToBtc(long satoshis)
        => ((decimal)satoshis / PerBtc).ToString("0.00000000", CultureInfo.InvariantCulture);

    /// <summary>Formats a satoshi amount with thousands separators, e.g. "1,234,567".</summary>
    public static string Format(long satoshis)
        => satoshis.ToString("N0", CultureInfo.InvariantCulture);
}
