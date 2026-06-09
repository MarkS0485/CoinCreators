using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.WhiteLabel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Controllers.Api;

/// <summary>
/// <c>/api/v1</c> read-only catalogue + price book: the 62 seeded coin variants, and the token
/// tier table + compositional retail prices with the reseller's discount applied.
/// </summary>
[Route("api/v1")]
public sealed class CatalogApiController(
    AppDbContext db,
    IOptions<WhiteLabelOptions> wlOptions) : ApiControllerBase(db)
{
    private readonly WhiteLabelOptions _wl = wlOptions.Value;

    /// <summary>The 62 seeded coin variants (read-only catalogue use).</summary>
    [HttpGet("variants")]
    public async Task<IActionResult> Variants(CancellationToken ct)
    {
        var variants = await Db.CoinVariants
            .AsNoTracking()
            .Where(v => v.Active)
            .OrderBy(v => v.SortOrder).ThenBy(v => v.VariantNo)
            .ToListAsync(ct);

        return Ok(variants.Select(v => new
        {
            v.VariantNo,
            v.Base,
            family = v.Family.ToString(),
            v.Algorithm,
            v.BaseVersion,
            v.Name,
            v.Ticker,
            v.BinaryName,
            v.KnobBlocks,
            v.Description,
        }));
    }

    /// <summary>
    /// Token tier table + the compositional retail price book (core/modification tiers, maintenance,
    /// add-ons), with this reseller's discount surfaced and a discounted figure for each price.
    /// </summary>
    [HttpGet("pricing")]
    public async Task<IActionResult> Pricing(CancellationToken ct)
    {
        var r = await LoadResellerAsync(ct);
        var discount = r?.DiscountPercent ?? 0;
        decimal Discounted(decimal gbp) => decimal.Round(gbp * (100 - discount) / 100m, 2, MidpointRounding.AwayFromZero);

        return Ok(new
        {
            currency = "GBP",
            discountPercent = discount,
            tokenTiers = _wl.SortedTiers().Select(t => new { t.MinQty, unitPriceGbp = t.UnitPriceGbp }),
            retail = new
            {
                mirrorGbp = Models.Pricing.MirrorGbp,
                mirrorDiscountedGbp = Discounted(Models.Pricing.MirrorGbp),
                modificationTiers = Models.Pricing.ModificationTiers.Select(m => new
                {
                    m.Modifications,
                    gbp = m.Gbp,
                    discountedGbp = Discounted(m.Gbp),
                    m.Label,
                }),
                maintenance = Models.Pricing.MaintenanceTiers.Select(t => new
                {
                    t.Name,
                    gbp = t.Gbp,
                    discountedGbp = Discounted(t.Gbp),
                }),
                addons = Models.Pricing.AddonProducts.Select(a => new
                {
                    a.Name,
                    noUpdatesGbp = a.NoUpdatesGbp,
                    noUpdatesDiscountedGbp = Discounted(a.NoUpdatesGbp),
                    withUpdatesGbp = a.WithUpdatesGbp,
                    withUpdatesDiscountedGbp = Discounted(a.WithUpdatesGbp),
                }),
            },
        });
    }
}
