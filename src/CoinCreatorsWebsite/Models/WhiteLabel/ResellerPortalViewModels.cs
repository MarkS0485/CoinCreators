using CoinCreatorsWebsite.Models;

namespace CoinCreatorsWebsite.Models.WhiteLabel;

/// <summary>The reseller portal dashboard: balance, recent ledger + builds, API key id.</summary>
public sealed class ResellerDashboardViewModel
{
    public required Reseller Reseller { get; init; }
    public IReadOnlyList<CreditLedgerEntry> RecentLedger { get; init; } = [];
    public IReadOnlyList<CoinRequest> RecentBuilds { get; init; } = [];
}

/// <summary>The Buy Credits page: tier table + the chosen quantity/coin and its live quote.</summary>
public sealed class BuyCreditsViewModel
{
    public int Quantity { get; set; } = 10;
    public PaymentCoin Coin { get; set; } = PaymentCoin.Bitcoin;

    public IReadOnlyList<TokenTier> Tiers { get; set; } = [];
    public IReadOnlyList<PaymentCoin> AvailableCoins { get; set; } = [];

    /// <summary>Minimum tokens per purchase order (enforced by the form + server).</summary>
    public int MinTokens { get; set; } = 10;

    /// <summary>Maximum tokens per purchase order (enforced by the form + server).</summary>
    public int MaxTokens { get; set; } = 120;

    public int DiscountPercent { get; set; }
    public decimal UnitPriceGbp { get; set; }
    public decimal SubtotalGbp { get; set; }
    public decimal TotalGbp { get; set; }
    public decimal TotalCoin { get; set; }
    public decimal RateGbpPerCoin { get; set; }
}

/// <summary>The Pay page for a credit-pack order (mirrors the coin Pay page, order-keyed).</summary>
public sealed class CreditPayViewModel
{
    public required Order Order { get; init; }
    public PaymentIntent? Intent { get; init; }
    public PaymentCoin Coin { get; init; }
    public long ExpectedSatoshis { get; init; }
    public bool Paid { get; init; }
    public bool Configured { get; init; }
}
