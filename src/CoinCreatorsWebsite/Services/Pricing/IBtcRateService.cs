using CoinCreatorsWebsite.Models;

namespace CoinCreatorsWebsite.Services.Pricing;

/// <summary>
/// The live GBP/crypto exchange rates, refreshed on a background timer from public, keyless
/// price APIs. All GBP-&gt;smallest-unit conversions for real order amounts go through this so the
/// charged crypto tracks the market. Both supported coins use 1e8 smallest-units (satoshi/litoshi).
/// Never throws; on a total fetch failure the last good value (or a sane static fallback) is used.
/// </summary>
public interface ICryptoRateService
{
    /// <summary>The current cached GBP price of one whole coin (e.g. 52,134.00 for BTC, 60.00 for LTC).</summary>
    decimal GbpPer(PaymentCoin coin);

    /// <summary>True once a live rate has been fetched for this coin (else a fallback is in use).</summary>
    bool IsLive(PaymentCoin coin);

    /// <summary>When this coin's cached rate was last successfully refreshed (UTC), or null if never.</summary>
    DateTime? UpdatedUtc(PaymentCoin coin);

    /// <summary>
    /// Converts a GBP amount to integer smallest-units at the coin's live rate:
    /// <c>units = round(gbp / GbpPer(coin) * 100,000,000)</c>. Never throws; never returns negative.
    /// </summary>
    long ToSmallestUnit(PaymentCoin coin, decimal gbp);

    /// <summary>Converts a GBP amount to its whole-coin value at the coin's live rate (decimal, never float).</summary>
    decimal GbpToCoin(PaymentCoin coin, decimal gbp);
}

/// <summary>
/// Backwards-compatible BTC-only facade over <see cref="ICryptoRateService"/>. Existing callers
/// (checkout BTC preview, admin rate banner) keep working unchanged; all values are the Bitcoin
/// figures from the unified service.
/// </summary>
public interface IBtcRateService
{
    /// <summary>The current cached GBP price of one bitcoin (e.g. 52,134.00).</summary>
    decimal GbpPerBtc { get; }

    /// <summary>True once at least one live BTC rate has been fetched (otherwise the fallback is in use).</summary>
    bool HasLiveRate { get; }

    /// <summary>When the cached BTC rate was last successfully refreshed (UTC), or null if never.</summary>
    DateTime? LastUpdatedUtc { get; }

    /// <summary>Converts a GBP amount to integer satoshis at the live BTC rate. Never throws; never negative.</summary>
    long GbpToSatoshis(decimal gbp);

    /// <summary>Converts a GBP amount to its BTC value at the live rate (decimal, never float).</summary>
    decimal GbpToBtc(decimal gbp);
}
