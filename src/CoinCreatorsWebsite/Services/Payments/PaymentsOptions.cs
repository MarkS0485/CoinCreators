namespace CoinCreatorsWebsite.Services.Payments;

/// <summary>One Esplora-compatible block explorer endpoint.</summary>
public sealed class ExplorerEndpoint
{
    /// <summary>Friendly name for logs (e.g. "mempool.space").</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Esplora REST base URL with no trailing slash (e.g. "https://mempool.space/api").</summary>
    public string BaseUrl { get; set; } = string.Empty;
}

/// <summary>
/// Strongly-typed configuration for the internal, receive-only Bitcoin payment pool.
/// Bound from the <c>Payments</c> section of configuration.
/// </summary>
public sealed class PaymentsOptions
{
    public const string SectionName = "Payments";

    /// <summary>Master switch. When false, paid orders show "payments not configured".</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Price of a paid coin, in integer satoshis. Default 50000 = 0.0005 BTC.</summary>
    public long PriceSatoshis { get; set; } = 50_000;

    /// <summary>How long a customer has to deposit before the intent expires.</summary>
    public int PaymentWindowMinutes { get; set; } = 30;

    /// <summary>Confirmations required to credit a deposit. 0 = mempool/0-conf credit.</summary>
    public int MinConfirmations { get; set; }

    /// <summary>Seconds between explorer polls. Keep polite to free APIs.</summary>
    public int PollIntervalSeconds { get; set; } = 60;

    /// <summary>Clock-skew tolerance when deciding whether a tx is "fresh" for this intent.</summary>
    public int FreshTxGraceSeconds { get; set; } = 120;

    /// <summary>
    /// The receive pool. Operator pastes ~48 real BTC addresses here. Ships with obvious
    /// placeholders (REPLACE_WITH_*) which are ignored until replaced.
    /// </summary>
    public string[] Addresses { get; set; } = [];

    /// <summary>The Esplora-compatible explorers to round-robin across.</summary>
    public ExplorerEndpoint[] Explorers { get; set; } = [];
}
