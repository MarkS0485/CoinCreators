namespace Foundry.Core.Models.WhiteLabel;

/// <summary>
/// Configuration for the white-label reseller programme, bound from the <c>WhiteLabel</c> section.
/// Token pricing is a volume tier table: <strong>GBP20 is the entry/low-end unit price, cheaper with
/// volume</strong>. The unit price for a requested quantity is the highest tier whose
/// <see cref="TokenTier.MinQty"/> is &lt;= qty. Purchase orders are clamped to
/// <see cref="MinTokens"/>..<see cref="MaxTokens"/> tokens. The discount (default 30%) is applied at
/// checkout to non-token products and seeded onto a newly-flagged account.
/// </summary>
public sealed class WhiteLabelOptions
{
    public const string SectionName = "WhiteLabel";

    /// <summary>Default checkout discount (%) seeded onto a newly-flagged Whitelabel account (30%).</summary>
    public int DefaultDiscountPercent { get; set; } = 30;

    /// <summary>Minimum tokens per purchase order (10).</summary>
    public int MinTokens { get; set; } = 10;

    /// <summary>Maximum tokens per purchase order (120). No standing balance cap  -  only a per-order cap.</summary>
    public int MaxTokens { get; set; } = 120;

    /// <summary>Maximum API builds a reseller may submit per rolling window (see <see cref="BuildWindowHours"/>).</summary>
    public int MaxBuildsPerWindow { get; set; } = 3;

    /// <summary>The rolling window (hours) the <see cref="MaxBuildsPerWindow"/> build cap is measured over (12h).</summary>
    public int BuildWindowHours { get; set; } = 12;

    /// <summary>
    /// Quantity-break token tiers (ascending <see cref="TokenTier.MinQty"/>). GBP20 at the entry tier,
    /// cheaper with volume. The unit price for a quantity is the highest tier whose
    /// <see cref="TokenTier.MinQty"/> is &lt;= qty.
    /// </summary>
    public List<TokenTier> TokenTiers { get; set; } =
    [
        new() { MinQty = 10, UnitPriceGbp = 20m },
        new() { MinQty = 20, UnitPriceGbp = 18m },
        new() { MinQty = 50, UnitPriceGbp = 16m },
        new() { MinQty = 100, UnitPriceGbp = 14m },
    ];

    /// <summary>HMAC tuning (skew / nonce TTL)  -  bound from <c>WhiteLabel:Hmac</c>.</summary>
    public HmacTuning Hmac { get; set; } = new();

    /// <summary>The tiers sorted ascending by <see cref="TokenTier.MinQty"/> (defensive copy).</summary>
    public IReadOnlyList<TokenTier> SortedTiers()
        => TokenTiers.OrderBy(t => t.MinQty).ToList();

    /// <summary>Clamps a requested quantity into the <see cref="MinTokens"/>..<see cref="MaxTokens"/> order range.</summary>
    public int ClampQuantity(int quantity) => Math.Clamp(quantity, MinTokens, MaxTokens);

    /// <summary>The unit price (GBP/token) for a requested <paramref name="quantity"/> at the best applicable tier.</summary>
    public decimal UnitPriceFor(int quantity)
    {
        var qty = Math.Max(1, quantity);
        var tiers = SortedTiers();
        var applicable = tiers.Where(t => t.MinQty <= qty).ToList();
        // Below the entry tier (shouldn't happen once clamped): use the lowest (most expensive) tier.
        return applicable.Count > 0 ? applicable[^1].UnitPriceGbp : tiers[0].UnitPriceGbp;
    }

    /// <summary>The GBP total for buying <paramref name="quantity"/> tokens (unit price x qty).</summary>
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
