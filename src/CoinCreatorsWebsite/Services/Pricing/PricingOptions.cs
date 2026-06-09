namespace CoinCreatorsWebsite.Services.Pricing;

/// <summary>
/// Configuration for the live GBP/crypto rate service, bound from the <c>Pricing</c> section.
/// </summary>
public sealed class PricingOptions
{
    public const string SectionName = "Pricing";

    /// <summary>How often the background refresher fetches fresh rates. Default 5 minutes.</summary>
    public int RateRefreshMinutes { get; set; } = 5;

    /// <summary>
    /// Last-ditch static GBP/LTC rate used only if every LTC source fails AND a live LTC rate was
    /// never fetched. Keeps the order flow alive without crashing. Default £60/LTC.
    /// </summary>
    public decimal LitecoinFallbackGbp { get; set; } = 60m;

    /// <summary>
    /// The keyless public price endpoints, tried in order until one succeeds. Each has a provider
    /// kind so the service knows how to parse the JSON, and a coins list it yields. A single
    /// CoinGecko call returns BOTH bitcoin and litecoin in GBP; the Coinbase/Blockchain.info
    /// sources are BTC-only fallbacks. Sensible defaults are baked in and can be overridden in config.
    /// </summary>
    public RateSource[] Sources { get; set; } =
    [
        new RateSource { Name = "CoinGecko", Kind = "coingecko", Url = "https://api.coingecko.com/api/v3/simple/price?ids=bitcoin,litecoin&vs_currencies=gbp" },
        new RateSource { Name = "Coinbase", Kind = "coinbase", Url = "https://api.coinbase.com/v2/exchange-rates?currency=BTC" },
        new RateSource { Name = "Blockchain.info", Kind = "blockchain", Url = "https://blockchain.info/ticker" },
        new RateSource { Name = "Coinbase-LTC", Kind = "coinbase-ltc", Url = "https://api.coinbase.com/v2/exchange-rates?currency=LTC" },
    ];
}

/// <summary>One keyless price endpoint and how to parse it.</summary>
public sealed class RateSource
{
    /// <summary>Friendly name for logs.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Parser selector: <c>coingecko</c> | <c>coinbase</c> | <c>blockchain</c> | <c>coinbase-ltc</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The full request URL.</summary>
    public string Url { get; set; } = string.Empty;
}
