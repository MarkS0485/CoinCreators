using Foundry.Core.Models;
using Foundry.Core.Models.WhiteLabel;

namespace Foundry.Core.Services.Pricing;

/// <summary>
/// Computes an order's itemised lines and totals from (product, modification count,
/// maintenance plan). The ONLY source of GBP prices is <see cref="Models.Pricing"/>  -  no price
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
            ProductCode.Demo => 0m, // Demo is a free, fixed clone  -  no charge.
            // Base coin: the GBP25 clone + GBP5 per modification group (linear).
            ProductCode.Mirror => Models.Pricing.BaseCoinGbp(modificationCount),
            ProductCode.Custom => Models.Pricing.BaseCoinGbp(modificationCount),
            ProductCode.CustomWallet => Models.Pricing.CustomWalletGbp,
            ProductCode.CustomFullSuite => Models.Pricing.CustomFullSuiteGbp,
            _ => 0m,
        };

    /// <summary>The GBP/year price of a maintenance plan (Monthly is included/GBP0).</summary>
    public decimal MaintenanceGbp(MaintenancePlan plan)
        => plan switch
        {
            MaintenancePlan.Weekly => MaintenanceTierByName("Weekly").Gbp,
            MaintenancePlan.Daily => MaintenanceTierByName("Daily").Gbp,
            _ => 0m, // None and Monthly (included) are free.
        };

    /// <summary>The modification-group line for a count: GBP5 x groups, linear and unbounded.</summary>
    public static ModificationTier ModificationTierFor(int modificationCount)
    {
        var count = Math.Max(1, modificationCount);
        return new ModificationTier(
            count,
            Models.Pricing.ModificationGroupGbp * count,
            $"{count} modification group{(count == 1 ? "" : "s")}");
    }

    private static MaintenanceTier MaintenanceTierByName(string keyword)
        => Models.Pricing.MaintenanceTiers.First(t => t.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Builds the itemised lines + totals for an order. The core line is always present (even at
    /// GBP0 for a demo); a maintenance line is added only when it carries a charge. When
    /// <paramref name="discountPercent"/> &gt; 0 (a white-label account) a negative discount line is
    /// appended so the total reflects the discount at checkout for EVERY order they place.
    /// <para><paramref name="unsafeValueCount"/> is the number of "unsafe" knob values (capable numeric
    /// knobs set outside their policy safe range); each adds <see cref="Models.Pricing.UnsafeOverrideGbp"/>
    /// (GBP10) on PAID tiers only (never on the free Demo tier). Stage 4 supplies the authoritative count
    /// from the server-side PolicyValidator; until then it defaults to 0.</para>
    /// </summary>
    public Quote BuildQuote(ProductCode product, int modificationCount, MaintenancePlan plan, int discountPercent = 0, int unsafeValueCount = 0)
    {
        var lines = new List<OrderLine>();

        if (product == ProductCode.Demo)
        {
            // Demo is a free, fixed straight clone  -  no configuration, no charge.
            lines.Add(new OrderLine { Description = "Demo coin  -  free straight clone (no configuration)", UnitGbp = 0m, Qty = 1, LineGbp = 0m });
        }
        else if (product is ProductCode.Mirror or ProductCode.Custom)
        {
            // Base coin: the GBP25 clone of an existing coin's native spec, plus GBP5 per modification group.
            lines.Add(new OrderLine
            {
                Description = "Base coin  -  clone of an existing coin's native spec",
                UnitGbp = Models.Pricing.MirrorGbp,
                Qty = 1,
                LineGbp = Models.Pricing.MirrorGbp,
            });
            var groups = Math.Max(0, modificationCount);
            if (groups > 0)
            {
                var modGbp = Models.Pricing.ModificationGroupGbp * groups;
                lines.Add(new OrderLine
                {
                    Description = $"Modifications  -  {groups} group{(groups == 1 ? "" : "s")} @ {Models.Pricing.Gbp(Models.Pricing.ModificationGroupGbp)} each",
                    UnitGbp = Models.Pricing.ModificationGroupGbp,
                    Qty = groups,
                    LineGbp = modGbp,
                });
            }
        }
        else
        {
            // Bespoke wallets normally price via BuildCustomQuote; price the core defensively if routed here.
            var coreGbp = CoreWalletGbp(product, modificationCount);
            lines.Add(new OrderLine { Description = "Coin build", UnitGbp = coreGbp, Qty = 1, LineGbp = coreGbp });
        }

        // Unsafe value override: GBP10 per out-of-safe-range knob, PAID tiers only (Demo is free).
        if (product != ProductCode.Demo && unsafeValueCount > 0)
        {
            var unsafeLine = Models.Pricing.UnsafeOverrideGbp * unsafeValueCount;
            lines.Add(new OrderLine
            {
                Description = "Unsafe value override (GBP10 each)",
                UnitGbp = Models.Pricing.UnsafeOverrideGbp,
                Qty = unsafeValueCount,
                LineGbp = unsafeLine,
            });
        }

        var maintenanceGbp = MaintenanceGbp(plan);
        if (plan == MaintenancePlan.Monthly)
        {
            // Included  -  show it for transparency but at GBP0.
            lines.Add(new OrderLine { Description = "Maintenance  -  Monthly updates (included)", UnitGbp = 0m, Qty = 1, LineGbp = 0m });
        }
        else if (maintenanceGbp > 0m)
        {
            var name = plan == MaintenancePlan.Weekly ? "Weekly" : "Daily";
            lines.Add(new OrderLine
            {
                Description = $"Maintenance  -  {name} updates (per year)",
                UnitGbp = maintenanceGbp,
                Qty = 1,
                LineGbp = maintenanceGbp,
            });
        }

        var subtotal = lines.Sum(l => l.LineGbp);
        var total = ApplyDiscount(lines, subtotal, discountPercent);
        return new Quote(lines, subtotal, total);
    }

    /// <summary>The custom-build flavour's base GBP price (Wallet GBP1,000 / Full Suite GBP2,000).</summary>
    public decimal CustomFlavourGbp(CustomFlavour flavour) => flavour switch
    {
        CustomFlavour.FullSuite => Models.Pricing.CustomFullSuiteGbp,
        _ => Models.Pricing.CustomWalletGbp, // WalletOnly (and any default) is the GBP1,000 wallet.
    };

    /// <summary>The <see cref="ProductCode"/> a custom flavour maps to.</summary>
    public static ProductCode CustomProductCode(CustomFlavour flavour) => flavour switch
    {
        CustomFlavour.FullSuite => ProductCode.CustomFullSuite,
        _ => ProductCode.CustomWallet,
    };

    /// <summary>
    /// Builds the itemised lines + totals for a bespoke custom-coin order (WS4): the flavour base
    /// (Custom Wallet GBP1,000 / Full Suite GBP2,000). When <paramref name="discountPercent"/> &gt; 0
    /// (a white-label account) the usual negative discount line is appended.
    /// </summary>
    public Quote BuildCustomQuote(CustomFlavour flavour, int discountPercent = 0)
    {
        var lines = new List<OrderLine>();

        var baseGbp = CustomFlavourGbp(flavour);
        var baseDesc = flavour == CustomFlavour.FullSuite
            ? "Custom Full Suite  -  bespoke coin (new algorithm / custom consensus) + 90 days wallet updates + annual software updates"
            : "Custom Wallet  -  bespoke coin (new algorithm / custom consensus) + 90 days of updates (3 monthly update sessions)";
        lines.Add(new OrderLine { Description = baseDesc, UnitGbp = baseGbp, Qty = 1, LineGbp = baseGbp });

        var subtotal = lines.Sum(l => l.LineGbp);
        var total = ApplyDiscount(lines, subtotal, discountPercent);
        // A bespoke coin is NOT a clone, so no wallet-mirror line  -  the GBP1,000 / GBP2,000 is the price.
        return new Quote(lines, subtotal, total);
    }

    /// <summary>The result of quoting a token purchase order: the clamped quantity, its unit price, and the quote.</summary>
    public sealed record TokenOrderQuote(int Quantity, decimal UnitPriceGbp, Quote Quote);

    /// <summary>
    /// Quotes a white-label token purchase from the <paramref name="options"/> tier table: clamps the
    /// requested <paramref name="requestedQuantity"/> into the Min..Max-per-order range, resolves the
    /// volume unit price for that quantity, and builds the credit-pack quote. The token line itself is
    /// NOT discounted  -  the white-label discount applies to NON-token products  -  so this passes no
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
                Description = $"Build-token pack  -  {qty} build token{(qty == 1 ? "" : "s")} (1 token = 1 build)",
                UnitGbp = unitPriceGbp,
                Qty = qty,
                LineGbp = lineTotal,
            },
        };

        var subtotal = lines.Sum(l => l.LineGbp);
        var total = ApplyDiscount(lines, subtotal, discountPercent);
        return new Quote(lines, subtotal, total);
    }

    /// <summary>The discounted GBP cost of a non-token product and its whole-token cost for a white-label buyer.</summary>
    /// <param name="DiscountedGbp">The GBP reference after the white-label discount (e.g. GBP700 from GBP1,000 at 30%).</param>
    /// <param name="Tokens">The whole tokens to bill (<c>GBPx(1-disc) / 20</c>, floored unless the fraction >= .85).</param>
    /// <param name="RawTokens">The unrounded token figure (for "rounded from N.NN" UI copy).</param>
    public readonly record struct TokenCost(decimal DiscountedGbp, int Tokens, decimal RawTokens);

    /// <summary>The GBP value of a single build token used for white-label token-billing of non-token products.</summary>
    public const decimal TokenValueGbp = 20m;

    /// <summary>
    /// Converts a NON-TOKEN product's GBP price to the WHOLE build-token cost a white-label account is
    /// billed (WS5). Applies the account's <paramref name="discountPercent"/> (default 30%) first, then
    /// divides by the GBP20 token value: <c>tokens = (gbp x (1 - disc/100)) / 20</c>. The result is
    /// <strong>rounded DOWN, EXCEPT a fractional part of .85 or more rounds UP</strong> (so 34.85 -> 35
    /// but 34.84 -> 34). Always at least 1 token for any positive price. State this rounding in the UI.
    /// </summary>
    /// <example>
    /// GBP1,000 @ 30% off -> GBP700 / 20 = 35.00 -> 35 tokens.
    /// GBP2,000 @ 30% off -> GBP1,400 / 20 = 70.00 -> 70 tokens.
    /// GBP25 (Mirror) @ 30% off -> GBP17.50 / 20 = 0.875 -> rounds UP (>= .85) -> 1 token.
    /// GBP50 @ 30% off -> GBP35 / 20 = 1.75 -> floor -> 1 token.
    /// GBP500 @ 30% off -> GBP350 / 20 = 17.50 -> floor -> 17 tokens.
    /// </example>
    public TokenCost ToWholeTokens(decimal gbp, int discountPercent)
    {
        if (gbp <= 0m)
        {
            return new TokenCost(0m, 0, 0m);
        }

        var pct = Math.Clamp(discountPercent, 0, 100);
        var discounted = decimal.Round(gbp * (100 - pct) / 100m, 2, MidpointRounding.AwayFromZero);
        var raw = discounted / TokenValueGbp;

        var floor = decimal.Floor(raw);
        var fraction = raw - floor;
        // Round DOWN, except a fraction of .85 or more rounds UP.
        var tokens = (int)(fraction >= 0.85m ? floor + 1m : floor);
        // Any positive price costs at least one whole token.
        if (tokens < 1)
        {
            tokens = 1;
        }
        return new TokenCost(discounted, tokens, raw);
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
