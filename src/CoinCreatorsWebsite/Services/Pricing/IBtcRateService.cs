namespace CoinCreatorsWebsite.Services.Pricing;

/// <summary>
/// The live GBP/BTC exchange rate, refreshed on a background timer from public, keyless
/// price APIs. All GBP-&gt;satoshi conversions for real order amounts go through this so the
/// charged BTC tracks the market, while the static <see cref="Models.Pricing.GbpPerBtc"/>
/// (£40,000) remains the last-ditch fallback if a rate was never fetched.
/// </summary>
public interface IBtcRateService
{
    /// <summary>The current cached GBP price of one bitcoin (e.g. 52,134.00).</summary>
    decimal GbpPerBtc { get; }

    /// <summary>True once at least one live rate has been fetched (otherwise the fallback is in use).</summary>
    bool HasLiveRate { get; }

    /// <summary>When the cached rate was last successfully refreshed (UTC), or null if never.</summary>
    DateTime? LastUpdatedUtc { get; }

    /// <summary>
    /// Converts a GBP amount to integer satoshis at the live rate:
    /// <c>sats = round(gbp / GbpPerBtc * 100,000,000)</c>. Never throws; never returns negative.
    /// </summary>
    long GbpToSatoshis(decimal gbp);

    /// <summary>Converts a GBP amount to its BTC value at the live rate (decimal, never float).</summary>
    decimal GbpToBtc(decimal gbp);
}
