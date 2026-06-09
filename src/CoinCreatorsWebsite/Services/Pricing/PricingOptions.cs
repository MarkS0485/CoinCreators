namespace CoinCreatorsWebsite.Services.Pricing;

/// <summary>
/// Configuration for the live BTC/GBP rate service, bound from the <c>Pricing</c> section.
/// </summary>
public sealed class PricingOptions
{
    public const string SectionName = "Pricing";

    /// <summary>How often the background refresher fetches a fresh rate. Default 5 minutes.</summary>
    public int RateRefreshMinutes { get; set; } = 5;

    /// <summary>
    /// The keyless public price endpoints, tried in order until one succeeds. Each has a
    /// provider kind so the service knows how to parse the JSON. Sensible defaults are baked
    /// in (CoinGecko, Coinbase, Blockchain.info) and can be overridden in configuration.
    /// </summary>
    public RateSource[] Sources { get; set; } =
    [
        new RateSource { Name = "CoinGecko", Kind = "coingecko", Url = "https://api.coingecko.com/api/v3/simple/price?ids=bitcoin&vs_currencies=gbp" },
        new RateSource { Name = "Coinbase", Kind = "coinbase", Url = "https://api.coinbase.com/v2/exchange-rates?currency=BTC" },
        new RateSource { Name = "Blockchain.info", Kind = "blockchain", Url = "https://blockchain.info/ticker" },
    ];
}

/// <summary>One keyless price endpoint and how to parse it.</summary>
public sealed class RateSource
{
    /// <summary>Friendly name for logs.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Parser selector: <c>coingecko</c> | <c>coinbase</c> | <c>blockchain</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The full request URL.</summary>
    public string Url { get; set; } = string.Empty;
}
