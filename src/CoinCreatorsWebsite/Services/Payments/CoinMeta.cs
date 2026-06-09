using CoinCreatorsWebsite.Models;

namespace CoinCreatorsWebsite.Services.Payments;

/// <summary>
/// Static, per-coin presentation/validation facts shared across the payment stack. Both
/// supported coins use 1e8 smallest-units and native-segwit (bech32) receive addresses, so
/// the only per-coin differences are the human-readable part (HRP), display name, ticker and
/// the public block-explorer used for the "view transaction" link. Money is ALWAYS integer
/// smallest-units; nothing here does float arithmetic.
/// </summary>
public static class CoinMeta
{
    /// <summary>Smallest-units in one whole coin (1e8 for both BTC and LTC).</summary>
    public const long UnitsPerCoin = 100_000_000L;

    /// <summary>Display name, e.g. "Bitcoin" / "Litecoin".</summary>
    public static string Name(PaymentCoin coin) => coin switch
    {
        PaymentCoin.Litecoin => "Litecoin",
        _ => "Bitcoin",
    };

    /// <summary>Ticker, e.g. "BTC" / "LTC".</summary>
    public static string Ticker(PaymentCoin coin) => coin switch
    {
        PaymentCoin.Litecoin => "LTC",
        _ => "BTC",
    };

    /// <summary>Name of the smallest unit, e.g. "satoshis" / "litoshi".</summary>
    public static string SmallestUnitName(PaymentCoin coin) => coin switch
    {
        PaymentCoin.Litecoin => "litoshi",
        _ => "satoshis",
    };

    /// <summary>The bech32 human-readable part the coin's mainnet segwit addresses start with.</summary>
    public static string Hrp(PaymentCoin coin) => coin switch
    {
        PaymentCoin.Litecoin => "ltc1",
        _ => "bc1",
    };

    /// <summary>Lowercase flag token for the canonical Order flags string (<c>coin=bitcoin|litecoin</c>).</summary>
    public static string Flag(PaymentCoin coin) => coin switch
    {
        PaymentCoin.Litecoin => "litecoin",
        _ => "bitcoin",
    };

    /// <summary>
    /// A public web base for a transaction page; <c>{txid}</c> is appended. Used only for the
    /// customer-facing "view on explorer" link, not for polling (that uses the Esplora API).
    /// </summary>
    public static string TxExplorerBase(PaymentCoin coin) => coin switch
    {
        PaymentCoin.Litecoin => "https://litecoinspace.org/tx/",
        _ => "https://mempool.space/tx/",
    };

    /// <summary>Renders integer smallest-units as a whole-coin decimal string (8dp, trailing zeros trimmed).</summary>
    public static string ToCoinString(long smallestUnits)
        => (smallestUnits / (decimal)UnitsPerCoin).ToString("0.########");
}
