using CoinCreatorsWebsite.Models;

namespace CoinCreatorsWebsite.Services.Payments;

/// <summary>One Esplora-compatible block explorer endpoint.</summary>
public sealed class ExplorerEndpoint
{
    /// <summary>Friendly name for logs (e.g. "mempool.space", "litecoinspace").</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Esplora REST base URL with no trailing slash (e.g. "https://mempool.space/api").</summary>
    public string BaseUrl { get; set; } = string.Empty;
}

/// <summary>Per-coin payment settings: its address pool file + the explorers that watch it.</summary>
public sealed class CoinPaymentOptions
{
    /// <summary>When false, this coin is not offered at checkout and its pool is not loaded.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Path (relative to the content root, or absolute) to a JSON file containing this coin's
    /// public receive addresses as a flat array of strings. Only PUBLIC addresses — never keys.
    /// </summary>
    public string AddressesFile { get; set; } = string.Empty;

    /// <summary>The Esplora-compatible explorers to round-robin across for this coin.</summary>
    public ExplorerEndpoint[] Explorers { get; set; } = [];
}

/// <summary>
/// Strongly-typed configuration for the internal, receive-only multi-coin payment pools.
/// Bound from the <c>Payments</c> section. Cross-cutting timings live at the top; each coin's
/// address file + explorers live under <see cref="Coins"/> keyed by <see cref="PaymentCoin"/>
/// name ("Bitcoin"/"Litecoin"). The app holds NO private keys; it only WATCHES these addresses.
/// </summary>
public sealed class PaymentsOptions
{
    public const string SectionName = "Payments";

    /// <summary>How long a customer has to deposit before the intent expires.</summary>
    public int PaymentWindowMinutes { get; set; } = 30;

    /// <summary>Confirmations required to credit a deposit. 0 = mempool/0-conf credit.</summary>
    public int MinConfirmations { get; set; }

    /// <summary>Seconds between explorer polls. Keep polite to free APIs.</summary>
    public int PollIntervalSeconds { get; set; } = 60;

    /// <summary>Clock-skew tolerance when deciding whether a tx is "fresh" for this intent.</summary>
    public int FreshTxGraceSeconds { get; set; } = 120;

    /// <summary>Per-coin settings keyed by coin name ("Bitcoin"/"Litecoin"), bound from config.</summary>
    public Dictionary<string, CoinPaymentOptions> Coins { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns the configured options for a coin, or null if absent/disabled.</summary>
    public CoinPaymentOptions? For(PaymentCoin coin)
        => Coins.TryGetValue(coin.ToString(), out var c) ? c : null;
}
