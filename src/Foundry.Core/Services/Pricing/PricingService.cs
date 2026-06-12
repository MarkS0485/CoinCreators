using Foundry.Core.Models;
using Foundry.Core.Models.WhiteLabel;

namespace Foundry.Core.Services.Pricing;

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
    /// <para><paramref name="unsafeValueCount"/> is the number of "unsafe" knob values (capable numeric
    /// knobs set outside their policy safe range); each adds <see cref="Models.Pricing.UnsafeOverrideGbp"/>
    /// (£10) on PAID tiers only (never on the free Demo tier). Stage 4 supplies the authoritative count
    /// from the server-side PolicyValidator; until then it defaults to 0.</para>
    /// </summary>
    public Quote BuildQuote(ProductCode product, int modificationCount, MaintenancePlan plan, int discountPercent = 0, int unsafeValueCount = 0)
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

        // Unsafe value override: £10 per out-of-safe-range knob, PAID tiers only (Demo is free).
        if (product != ProductCode.Demo && unsafeValueCount > 0)
        {
            var unsafeLine = Models.Pricing.UnsafeOverrideGbp * unsafeValueCount;
            lines.Add(new OrderLine
            {
                Description = "Unsafe value override (£10 each)",
                UnitGbp = Models.Pricing.UnsafeOverrideGbp,
                Qty = unsafeValueCount,
                LineGbp = unsafeLine,
            });
        }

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
        // Mandatory, never-waived wallet.mirror line — added AFTER discount so it is never reduced.
        // For a Mirror order the core line already carries this £25, so it is not added twice.
        var mirror = AddMandatoryWalletMirror(lines, alreadyIncluded: product == ProductCode.Mirror);
        return new Quote(lines, subtotal + mirror, total + mirror);
    }

    /// <summary>
    /// The fixed GBP price of the mandatory <c>wallet.mirror</c> product (single-sourced from
    /// <see cref="Models.Pricing.WalletMirrorGbp"/> = £25). It is added to EVERY coin-build order —
    /// paid or unpaid — and is never free and never waived.
    /// </summary>
    public const decimal MandatoryWalletMirrorGbp = Models.Pricing.WalletMirrorGbp;

    /// <summary>
    /// Appends the mandatory, non-removable <c>wallet.mirror</c> £25 line to a build quote and returns
    /// the GBP amount added (£25, or £0 when already included). The £25 is added unconditionally and is
    /// NOT subject to the white-label discount, so callers add the return value to BOTH the subtotal and
    /// the total. When <paramref name="alreadyIncluded"/> is true (a <see cref="ProductCode.Mirror"/>
    /// order, whose core line already IS the £25 mirror) the line is not added a second time, so the
    /// customer is never charged £25 twice. The price is single-sourced from <see cref="MandatoryWalletMirrorGbp"/>.
    /// </summary>
    private static decimal AddMandatoryWalletMirror(List<OrderLine> lines, bool alreadyIncluded)
    {
        if (alreadyIncluded)
        {
            return 0m;
        }

        lines.Add(new OrderLine
        {
            Description = Models.Pricing.WalletMirrorLineDescription,
            UnitGbp = MandatoryWalletMirrorGbp,
            Qty = 1,
            LineGbp = MandatoryWalletMirrorGbp,
        });
        return MandatoryWalletMirrorGbp;
    }

    /// <summary>The custom-build flavour's base GBP price (Wallet £1,000 / Full Suite £2,000).</summary>
    public decimal CustomFlavourGbp(CustomFlavour flavour) => flavour switch
    {
        CustomFlavour.FullSuite => Models.Pricing.CustomFullSuiteGbp,
        _ => Models.Pricing.CustomWalletGbp, // WalletOnly (and any default) is the £1,000 wallet.
    };

    /// <summary>The <see cref="ProductCode"/> a custom flavour maps to.</summary>
    public static ProductCode CustomProductCode(CustomFlavour flavour) => flavour switch
    {
        CustomFlavour.FullSuite => ProductCode.CustomFullSuite,
        _ => ProductCode.CustomWallet,
    };

    /// <summary>
    /// Builds the itemised lines + totals for a bespoke custom-coin order (WS4): the flavour base
    /// (Custom Wallet £1,000 / Full Suite £2,000) plus the selected code-pack add-ons at their
    /// "no updates" price. When <paramref name="discountPercent"/> &gt; 0 (a white-label account) the
    /// usual negative discount line is appended. <paramref name="addonNames"/> are matched against
    /// <see cref="Models.Pricing.AddonProducts"/> (unknown names are ignored).
    /// </summary>
    public Quote BuildCustomQuote(CustomFlavour flavour, IEnumerable<string>? addonNames, int discountPercent = 0)
    {
        var lines = new List<OrderLine>();

        var baseGbp = CustomFlavourGbp(flavour);
        var baseDesc = flavour == CustomFlavour.FullSuite
            ? "Custom Full Suite — bespoke coin + 90 days wallet updates + annual software updates"
            : "Custom Wallet — bespoke coin + 90 days of updates (3 monthly update sessions)";
        lines.Add(new OrderLine { Description = baseDesc, UnitGbp = baseGbp, Qty = 1, LineGbp = baseGbp });

        foreach (var addon in ResolveAddons(addonNames))
        {
            lines.Add(new OrderLine
            {
                Description = $"Code pack — {addon.Name}",
                UnitGbp = addon.NoUpdatesGbp,
                Qty = 1,
                LineGbp = addon.NoUpdatesGbp,
            });
        }

        var subtotal = lines.Sum(l => l.LineGbp);
        var total = ApplyDiscount(lines, subtotal, discountPercent);
        // Bespoke custom builds are full coin builds, so they carry the mandatory wallet.mirror £25 too
        // (a bespoke order is never a Mirror SKU, so it is always added). Added after discount.
        var mirror = AddMandatoryWalletMirror(lines, alreadyIncluded: false);
        return new Quote(lines, subtotal + mirror, total + mirror);
    }

    /// <summary>The <see cref="ProductCode"/> for a JACK pre-order: the bundled Suite or an individual platform order.</summary>
    public static ProductCode JackProductCode(bool suite) => suite ? ProductCode.JackSuite : ProductCode.JackPlatform;

    /// <summary>
    /// Builds the itemised lines + totals for a JACK pre-order (software only — a coin, if ordered
    /// alongside, is a separate linked order). When <paramref name="suite"/> is true the whole suite is
    /// quoted as a single bundled line (<see cref="Models.Pricing.JackSuiteNoUpdatesGbp"/> /
    /// <see cref="Models.Pricing.JackSuiteWithUpdatesGbp"/>); otherwise one line per selected platform from
    /// <paramref name="platformNames"/>. <paramref name="withUpdates"/> picks the with-updates price tier.
    /// A white-label <paramref name="discountPercent"/> appends the usual negative discount line. No
    /// mandatory wallet.mirror line is added — a JACK pre-order is not a coin build.
    /// </summary>
    public Quote BuildJackPreOrderQuote(bool suite, IEnumerable<string>? platformNames, bool withUpdates, int discountPercent = 0)
    {
        var lines = new List<OrderLine>();
        var tier = withUpdates ? "with updates" : "no updates";

        if (suite)
        {
            var gbp = withUpdates ? Models.Pricing.JackSuiteWithUpdatesGbp : Models.Pricing.JackSuiteNoUpdatesGbp;
            lines.Add(new OrderLine
            {
                Description = $"JACK Suite — every platform ({tier}); pre-order",
                UnitGbp = gbp,
                Qty = 1,
                LineGbp = gbp,
            });
        }
        else
        {
            foreach (var platform in ResolveAddons(platformNames))
            {
                var gbp = withUpdates ? platform.WithUpdatesGbp : platform.NoUpdatesGbp;
                lines.Add(new OrderLine
                {
                    Description = $"{platform.Name} ({tier}); pre-order",
                    UnitGbp = gbp,
                    Qty = 1,
                    LineGbp = gbp,
                });
            }
        }

        var subtotal = lines.Sum(l => l.LineGbp);
        var total = ApplyDiscount(lines, subtotal, discountPercent);
        return new Quote(lines, subtotal, total);
    }

    /// <summary>Resolves add-on display names to the matching <see cref="AddonProduct"/> entries (order preserved, unknowns dropped).</summary>
    public static IReadOnlyList<AddonProduct> ResolveAddons(IEnumerable<string>? addonNames)
    {
        if (addonNames is null)
        {
            return [];
        }
        var wanted = new HashSet<string>(addonNames, StringComparer.OrdinalIgnoreCase);
        return Models.Pricing.AddonProducts.Where(a => wanted.Contains(a.Name)).ToList();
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

    /// <summary>The discounted GBP cost of a non-token product and its whole-token cost for a white-label buyer.</summary>
    /// <param name="DiscountedGbp">The GBP reference after the white-label discount (e.g. £700 from £1,000 at 30%).</param>
    /// <param name="Tokens">The whole tokens to bill (<c>£×(1-disc) / 20</c>, floored unless the fraction ≥ .85).</param>
    /// <param name="RawTokens">The unrounded token figure (for "rounded from N.NN" UI copy).</param>
    public readonly record struct TokenCost(decimal DiscountedGbp, int Tokens, decimal RawTokens);

    /// <summary>The £ value of a single build token used for white-label token-billing of non-token products.</summary>
    public const decimal TokenValueGbp = 20m;

    /// <summary>
    /// Converts a NON-TOKEN product's GBP price to the WHOLE build-token cost a white-label account is
    /// billed (WS5). Applies the account's <paramref name="discountPercent"/> (default 30%) first, then
    /// divides by the £20 token value: <c>tokens = (gbp × (1 − disc/100)) / 20</c>. The result is
    /// <strong>rounded DOWN, EXCEPT a fractional part of .85 or more rounds UP</strong> (so 34.85 → 35
    /// but 34.84 → 34). Always at least 1 token for any positive price. State this rounding in the UI.
    /// </summary>
    /// <example>
    /// £1,000 @ 30% off → £700 / 20 = 35.00 → 35 tokens.
    /// £2,000 @ 30% off → £1,400 / 20 = 70.00 → 70 tokens.
    /// £25 (Mirror) @ 30% off → £17.50 / 20 = 0.875 → rounds UP (≥ .85) → 1 token.
    /// £50 @ 30% off → £35 / 20 = 1.75 → floor → 1 token.
    /// £500 @ 30% off → £350 / 20 = 17.50 → floor → 17 tokens.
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
