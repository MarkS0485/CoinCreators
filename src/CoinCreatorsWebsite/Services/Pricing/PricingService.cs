using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.WhiteLabel;

namespace CoinCreatorsWebsite.Services.Pricing;

/// <summary>
/// Computes an order's itemised lines and totals from (product, modification count,
/// maintenance plan). The ONLY source of GBP prices is <see cref="Models.Pricing"/> — no price
/// is hardcoded here. Add-ons are "coming soon": they are surfaced in the UI as not-yet-orderable
/// and never added to a total.
/// </summary>
public sealed class PricingService
{
    /// <summary>The computed result of pricing an order.</summary>
    public sealed record Quote(IReadOnlyList<OrderLine> Lines, decimal SubtotalGbp, decimal TotalGbp);

    /// <summary>
    /// Resolves the GBP price of the core wallet line for a product. Custom is priced by the
    /// matching modification tier (1/2/3/4+); counts are clamped to at least 1.
    /// </summary>
    public decimal CoreWalletGbp(ProductCode product, int modificationCount)
        => product switch
        {
            ProductCode.Demo => 0m,
            ProductCode.Mirror => Models.Pricing.MirrorGbp,
            ProductCode.Custom => ModificationTierFor(modificationCount).Gbp,
            ProductCode.CustomWallet => Models.Pricing.CustomWalletGbp,
            ProductCode.CustomFullSuite => Models.Pricing.CustomFullSuiteGbp,
            _ => 0m,
        };

    /// <summary>The GBP/year price of a maintenance plan (Monthly is included/£0).</summary>
    public decimal MaintenanceGbp(MaintenancePlan plan)
        => plan switch
        {
            MaintenancePlan.Weekly => MaintenanceTierByName("Weekly").Gbp,
            MaintenancePlan.Daily => MaintenanceTierByName("Daily").Gbp,
            _ => 0m, // None and Monthly (included) are free.
        };

    /// <summary>Selects the modification tier for a count (4+ maps to the "4 or more" tier).</summary>
    public static ModificationTier ModificationTierFor(int modificationCount)
    {
        var count = Math.Max(1, modificationCount);
        var tiers = Models.Pricing.ModificationTiers;
        // Exact tier for 1..3; the last tier ("4 or more") covers 4+.
        var exact = tiers.FirstOrDefault(t => t.Modifications == count);
        return exact ?? tiers[^1];
    }

    private static MaintenanceTier MaintenanceTierByName(string keyword)
        => Models.Pricing.MaintenanceTiers.First(t => t.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Builds the itemised lines + totals for an order. The core line is always present (even at
    /// £0 for a demo); a maintenance line is added only when it carries a charge. When
    /// <paramref name="discountPercent"/> &gt; 0 (a white-label account) a negative discount line is
    /// appended so the total reflects the discount at checkout for EVERY order they place.
    /// </summary>
    public Quote BuildQuote(ProductCode product, int modificationCount, MaintenancePlan plan, int discountPercent = 0)
    {
        var lines = new List<OrderLine>();

        var coreGbp = CoreWalletGbp(product, modificationCount);
        var coreDesc = product switch
        {
            ProductCode.Demo => "Demo coin build (free, 90-day evaluation)",
            ProductCode.Mirror => "Mirror build — faithful clone of an existing coin's native spec",
            ProductCode.Custom => $"Custom coin build — {ModificationTierFor(modificationCount).Label}",
            _ => "Coin build",
        };
        lines.Add(new OrderLine { Description = coreDesc, UnitGbp = coreGbp, Qty = 1, LineGbp = coreGbp });

        var maintenanceGbp = MaintenanceGbp(plan);
        if (plan == MaintenancePlan.Monthly)
        {
            // Included — show it for transparency but at £0.
            lines.Add(new OrderLine { Description = "Maintenance — Monthly updates (included)", UnitGbp = 0m, Qty = 1, LineGbp = 0m });
        }
        else if (maintenanceGbp > 0m)
        {
            var name = plan == MaintenancePlan.Weekly ? "Weekly" : "Daily";
            lines.Add(new OrderLine
            {
                Description = $"Maintenance — {name} updates (per year)",
                UnitGbp = maintenanceGbp,
                Qty = 1,
                LineGbp = maintenanceGbp,
            });
        }

        var subtotal = lines.Sum(l => l.LineGbp);
        var total = ApplyDiscount(lines, subtotal, discountPercent);
        return new Quote(lines, subtotal, total);
    }

    /// <summary>The result of quoting a token purchase order: the clamped quantity, its unit price, and the quote.</summary>
    public sealed record TokenOrderQuote(int Quantity, decimal UnitPriceGbp, Quote Quote);

    /// <summary>
    /// Quotes a white-label token purchase from the <paramref name="options"/> tier table: clamps the
    /// requested <paramref name="requestedQuantity"/> into the Min..Max-per-order range, resolves the
    /// volume unit price for that quantity, and builds the credit-pack quote. The token line itself is
    /// NOT discounted — the white-label discount applies to NON-token products — so this passes no
    /// discount through to <see cref="BuildTokenQuote"/>.
    /// </summary>
    public TokenOrderQuote QuoteTokenOrder(WhiteLabelOptions options, int requestedQuantity)
    {
        var qty = options.ClampQuantity(requestedQuantity);
        var unit = options.UnitPriceFor(qty);
        var quote = BuildTokenQuote(qty, unit);
        return new TokenOrderQuote(qty, unit, quote);
    }

    /// <summary>
    /// Builds the itemised lines + totals for a white-label CREDIT-PACK order: a single line for
    /// <paramref name="tokenQuantity"/> build tokens priced at the tier's unit price. Tokens are sold
    /// at the tier price; the white-label discount applies to non-token products, so callers normally
    /// pass <paramref name="discountPercent"/> = 0 here.
    /// </summary>
    public Quote BuildTokenQuote(int tokenQuantity, decimal unitPriceGbp, int discountPercent = 0)
    {
        var qty = Math.Max(1, tokenQuantity);
        var lineTotal = decimal.Round(unitPriceGbp * qty, 2, MidpointRounding.AwayFromZero);
        var lines = new List<OrderLine>
        {
            new()
            {
                Description = $"Build-token pack — {qty} build token{(qty == 1 ? "" : "s")} (1 token = 1 build)",
                UnitGbp = unitPriceGbp,
                Qty = qty,
                LineGbp = lineTotal,
            },
        };

        var subtotal = lines.Sum(l => l.LineGbp);
        var total = ApplyDiscount(lines, subtotal, discountPercent);
        return new Quote(lines, subtotal, total);
    }

    /// <summary>
    /// Appends a negative "Whitelabel discount" line for a positive <paramref name="discountPercent"/>
    /// and returns the discounted total. With no discount, returns the subtotal unchanged.
    /// </summary>
    private static decimal ApplyDiscount(List<OrderLine> lines, decimal subtotal, int discountPercent)
    {
        if (discountPercent <= 0 || subtotal <= 0m)
        {
            return subtotal;
        }

        var pct = Math.Min(100, discountPercent);
        var discount = decimal.Round(subtotal * pct / 100m, 2, MidpointRounding.AwayFromZero);
        lines.Add(new OrderLine
        {
            Description = $"Whitelabel discount ({pct}% off)",
            UnitGbp = -discount,
            Qty = 1,
            LineGbp = -discount,
        });
        return subtotal - discount;
    }
}
