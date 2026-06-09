namespace CoinCreatorsWebsite.Models.WhiteLabel;

/// <summary>
/// Configuration for the white-label reseller programme, bound from the <c>WhiteLabel</c> section.
/// Token pricing is a configurable tier table supporting all three pricing models at once: flat
/// per-token (the qty=1 tier), volume packs (decreasing unit price by quantity), and wholesale
/// (tiers set below the £25 retail). The discount is the default applied when an admin marks a new
/// account Whitelabel.
/// </summary>
public sealed class WhiteLabelOptions
{
    public const string SectionName = "WhiteLabel";

    /// <summary>Default checkout discount (%) seeded onto a newly-flagged Whitelabel account.</summary>
    public int DefaultDiscountPercent { get; set; } = 25;

    /// <summary>
    /// Quantity-break token tiers (ascending <see cref="TokenTier.MinQty"/>). The unit price for a
    /// requested quantity is the highest tier whose <see cref="TokenTier.MinQty"/> is &lt;= qty.
    /// </summary>
    public List<TokenTier> TokenTiers { get; set; } =
    [
        new() { MinQty = 1, UnitPriceGbp = 15m },
        new() { MinQty = 10, UnitPriceGbp = 13m },
        new() { MinQty = 50, UnitPriceGbp = 11m },
        new() { MinQty = 100, UnitPriceGbp = 9m },
    ];

    /// <summary>HMAC tuning (skew / nonce TTL) — bound from <c>WhiteLabel:Hmac</c>.</summary>
    public HmacTuning Hmac { get; set; } = new();

    /// <summary>The tiers sorted ascending by <see cref="TokenTier.MinQty"/> (defensive copy).</summary>
    public IReadOnlyList<TokenTier> SortedTiers()
        => TokenTiers.OrderBy(t => t.MinQty).ToList();

    /// <summary>The unit price (£/token) for a requested <paramref name="quantity"/> at the best applicable tier.</summary>
    public decimal UnitPriceFor(int quantity)
    {
        var qty = Math.Max(1, quantity);
        var applicable = SortedTiers().Where(t => t.MinQty <= qty).ToList();
        // Fall back to the lowest tier if none qualify (shouldn't happen with a MinQty=1 tier).
        return applicable.Count > 0 ? applicable[^1].UnitPriceGbp : SortedTiers()[0].UnitPriceGbp;
    }

    /// <summary>The GBP total for buying <paramref name="quantity"/> tokens (unit price × qty).</summary>
    public decimal TotalFor(int quantity)
    {
        var qty = Math.Max(1, quantity);
        return decimal.Round(UnitPriceFor(qty) * qty, 2, MidpointRounding.AwayFromZero);
    }
}

/// <summary>One quantity-break tier: from <see cref="MinQty"/> tokens, each token costs <see cref="UnitPriceGbp"/>.</summary>
public sealed class TokenTier
{
    public int MinQty { get; set; }
    public decimal UnitPriceGbp { get; set; }
}

/// <summary>HMAC tuning bound from <c>WhiteLabel:Hmac</c> (mirrors <c>Services/Api/Hmac/HmacOptions</c>).</summary>
public sealed class HmacTuning
{
    public int SkewSeconds { get; set; } = 90;
    public int NonceTtlSeconds { get; set; } = 180;
}
