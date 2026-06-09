using CoinCreatorsWebsite.Models;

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
    /// £0 for a demo); a maintenance line is added only when it carries a charge.
    /// </summary>
    public Quote BuildQuote(ProductCode product, int modificationCount, MaintenancePlan plan)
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
        // No discounts/tax modelled yet; total == subtotal. Kept distinct for future use.
        var total = subtotal;
        return new Quote(lines, subtotal, total);
    }
}
