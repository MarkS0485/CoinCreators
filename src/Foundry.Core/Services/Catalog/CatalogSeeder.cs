using System.Text.Json;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Catalog;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.EntityFrameworkCore;
using PriceBook = global::Foundry.Core.Models.Pricing;

namespace Foundry.Core.Services.Catalog;

/// <summary>
/// Startup seeder that publishes the two product catalogues into the database so they are
/// queryable and machine-readable: (1) the price-book / service <see cref="Product"/> rows,
/// sourced directly from the canonical <see cref="PriceBook"/> constants so they can never
/// diverge from the live checkout flow, and (2) the 62 <see cref="CoinVariant"/> rows, loaded
/// from the committed <c>Data/Catalog/coin-variants.json</c> snapshot (so there is no runtime
/// dependency on the sibling Forge repo).
/// Idempotent: rows are matched on their stable key (<see cref="Product.Code"/> /
/// <see cref="CoinVariant.VariantNo"/>); missing rows are inserted, changed fields updated, and
/// nothing is duplicated. Follows the <c>AdminSeeder</c> pattern: scoped, runs once at boot, and
/// never throws out of the host — catalogue-seeding failures must not take the site down.
/// </summary>
public sealed class CatalogSeeder(
    IServiceScopeFactory scopeFactory,
    IWebHostEnvironment env,
    NotificationDispatcher notifications,
    ILogger<CatalogSeeder> logger) : IHostedService
{
    private const string VariantsRelativePath = "Data/Catalog/coin-variants.json";

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var (pSeeded, pUpdated) = await SeedProductsAsync(db, cancellationToken);
            var variantCount = await SeedVariantsAsync(db, cancellationToken);

            logger.LogInformation(
                "Catalogue seeded — products: {Seeded} seeded/{Updated} updated; variants: {Variants}.",
                pSeeded, pUpdated, variantCount);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Catalogue seeding failed; the site will start without a refreshed catalogue.");
            notifications.OpsError(SlackChannelKind.Stack, "Catalogue seeding failed", ex);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // ---- Price-book products (from PriceBook.cs constants) --------------------

    private async Task<(int seeded, int updated)> SeedProductsAsync(AppDbContext db, CancellationToken ct)
    {
        var desired = BuildDesiredProducts();
        var existing = await db.Products.ToDictionaryAsync(p => p.Code, ct);

        var seeded = 0;
        var updated = 0;

        foreach (var want in desired)
        {
            if (existing.TryGetValue(want.Code, out var have))
            {
                if (ApplyProductChanges(have, want))
                {
                    updated++;
                }
            }
            else
            {
                db.Products.Add(want);
                seeded++;
            }
        }

        if (seeded > 0 || updated > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return (seeded, updated);
    }

    /// <summary>Returns true if any persisted field changed (and applies it).</summary>
    private static bool ApplyProductChanges(Product have, Product want)
    {
        var changed = false;
        if (have.Category != want.Category) { have.Category = want.Category; changed = true; }
        if (have.Name != want.Name) { have.Name = want.Name; changed = true; }
        if (have.Description != want.Description) { have.Description = want.Description; changed = true; }
        if (have.PriceGbp != want.PriceGbp) { have.PriceGbp = want.PriceGbp; changed = true; }
        if (have.Recurring != want.Recurring) { have.Recurring = want.Recurring; changed = true; }
        if (have.BillingPeriod != want.BillingPeriod) { have.BillingPeriod = want.BillingPeriod; changed = true; }
        if (have.ComingSoon != want.ComingSoon) { have.ComingSoon = want.ComingSoon; changed = true; }
        if (have.Active != want.Active) { have.Active = want.Active; changed = true; }
        if (have.SortOrder != want.SortOrder) { have.SortOrder = want.SortOrder; changed = true; }
        if (have.MetadataJson != want.MetadataJson) { have.MetadataJson = want.MetadataJson; changed = true; }
        return changed;
    }

    /// <summary>Materialises the full price-book from the canonical <see cref="PriceBook"/> constants.</summary>
    private static List<Product> BuildDesiredProducts()
    {
        var list = new List<Product>();
        var sort = 0;

        // ---- Core wallet products ----
        list.Add(new Product
        {
            Code = "wallet.demo",
            Category = ProductCategory.Wallet,
            Name = "Demo coin",
            Description = $"Free demo coin: almost-full source, self-terminates after {PriceBook.DemoExpiryDays} days. " +
                          $"Limited to {PriceBook.DemoLimitPerYear} per user per rolling year.",
            PriceGbp = 0m,
            Recurring = false,
            BillingPeriod = BillingPeriod.None,
            ComingSoon = false,
            Active = true,
            SortOrder = sort++,
            MetadataJson = """{"tier":"demo"}""",
        });

        list.Add(new Product
        {
            Code = PriceBook.WalletMirrorCode,
            Category = ProductCategory.Wallet,
            Name = "Wallet mirror (mandatory)",
            Description = "Faithful clone of an existing coin's native spec. Mandatory on every coin build — " +
                          "paid or unpaid — at a fixed £25; never free and never waived.",
            PriceGbp = PriceBook.WalletMirrorGbp,
            Recurring = false,
            BillingPeriod = BillingPeriod.None,
            ComingSoon = false,
            Active = true,
            SortOrder = sort++,
            MetadataJson = """{"tier":"mirror","mandatory":true}""",
        });

        foreach (var tier in PriceBook.ModificationTiers)
        {
            list.Add(new Product
            {
                Code = $"wallet.custom.{tier.Modifications}",
                Category = ProductCategory.Wallet,
                Name = $"Custom build — {tier.Label}",
                Description = $"Custom coin built to spec with {tier.Label} from a native spec.",
                PriceGbp = tier.Gbp,
                Recurring = false,
                BillingPeriod = BillingPeriod.None,
                ComingSoon = false,
                Active = true,
                SortOrder = sort++,
                MetadataJson = $$"""{"modifications":{{tier.Modifications}}}""",
            });
        }

        // ---- Custom (bespoke, dev-fulfilled) coin SKUs ----
        list.Add(new Product
        {
            Code = "wallet.custom.full",
            Category = ProductCategory.Wallet,
            Name = "Custom Wallet",
            Description = $"Bespoke coin built to spec with {PriceBook.CustomSupportDays} days of updates " +
                          $"({PriceBook.CustomWalletUpdateSessions} monthly update sessions). {PriceBook.UpdateSessionNote}",
            PriceGbp = PriceBook.CustomWalletGbp,
            Recurring = false,
            BillingPeriod = BillingPeriod.None,
            ComingSoon = false,
            Active = true,
            SortOrder = sort++,
            MetadataJson = $$"""{"flavour":"walletOnly","updateSessions":{{PriceBook.CustomWalletUpdateSessions}},"supportDays":{{PriceBook.CustomSupportDays}}}""",
        });

        list.Add(new Product
        {
            Code = "wallet.custom.suite",
            Category = ProductCategory.Wallet,
            Name = "Custom Full Suite",
            Description = $"Bespoke coin with {PriceBook.CustomSupportDays} days of wallet updates plus annual " +
                          $"software updates for your chosen code packs. {PriceBook.UpdateSessionNote}",
            PriceGbp = PriceBook.CustomFullSuiteGbp,
            Recurring = false,
            BillingPeriod = BillingPeriod.None,
            ComingSoon = false,
            Active = true,
            SortOrder = sort++,
            MetadataJson = $$"""{"flavour":"fullSuite","updateSessions":{{PriceBook.CustomWalletUpdateSessions}},"supportDays":{{PriceBook.CustomSupportDays}},"annualSoftwareUpdates":true}""",
        });

        // ---- Maintenance plans ----
        foreach (var plan in PriceBook.MaintenanceTiers)
        {
            list.Add(new Product
            {
                Code = MaintenanceCode(plan.Name),
                Category = ProductCategory.Maintenance,
                Name = plan.Name,
                Description = plan.Detail,
                PriceGbp = plan.Gbp,
                Recurring = plan.Gbp > 0m,
                BillingPeriod = plan.Gbp > 0m ? BillingPeriod.Year : BillingPeriod.None,
                ComingSoon = false,
                Active = true,
                SortOrder = sort++,
                MetadataJson = plan.IsIncluded ? """{"included":true}""" : null,
            });
        }

        // ---- Add-ons (coming soon) ----
        // Setup-model products get two rows (no-updates / with-updates); per-unit products
        // (UnitNote set, e.g. masternode hosting/shares) get a single "from {price} {UnitNote}" row.
        foreach (var addon in PriceBook.AddonProducts)
        {
            var slug = AddonSlug(addon.Name);

            if (addon.IsPerUnit)
            {
                list.Add(new Product
                {
                    Code = $"addon.{slug}",
                    Category = ProductCategory.Addon,
                    Name = $"{addon.Name} (from {PriceBook.Gbp(addon.NoUpdatesGbp)} {addon.UnitNote})",
                    Description = $"{addon.Name} — priced from {PriceBook.Gbp(addon.NoUpdatesGbp)} {addon.UnitNote}.",
                    PriceGbp = addon.NoUpdatesGbp,
                    Recurring = false,
                    BillingPeriod = BillingPeriod.None,
                    ComingSoon = true,
                    Active = true,
                    SortOrder = sort++,
                    MetadataJson = """{"perUnit":true}""",
                });
                continue;
            }

            list.Add(new Product
            {
                Code = $"addon.{slug}",
                Category = ProductCategory.Addon,
                Name = $"{addon.Name} (no updates)",
                Description = $"{addon.Name} — without feature updates (security patches still applied).",
                PriceGbp = addon.NoUpdatesGbp,
                Recurring = false,
                BillingPeriod = BillingPeriod.None,
                ComingSoon = true,
                Active = true,
                SortOrder = sort++,
                MetadataJson = """{"withUpdates":false}""",
            });

            list.Add(new Product
            {
                Code = $"addon.{slug}.updates",
                Category = ProductCategory.Addon,
                Name = $"{addon.Name} (with updates)",
                Description = $"{addon.Name} — with the regular two-weekly feature-update patch set.",
                PriceGbp = addon.WithUpdatesGbp,
                Recurring = false,
                BillingPeriod = BillingPeriod.None,
                ComingSoon = true,
                Active = true,
                SortOrder = sort++,
                MetadataJson = """{"withUpdates":true}""",
            });
        }

        return list;
    }

    private static string MaintenanceCode(string planName) =>
        planName.StartsWith("Weekly", StringComparison.OrdinalIgnoreCase) ? "maint.weekly"
        : planName.StartsWith("Daily", StringComparison.OrdinalIgnoreCase) ? "maint.daily"
        : "maint.monthly";

    private static string AddonSlug(string name) => name switch
    {
        "JACK.WebWallet" => "webwallet",
        "JACK.MasternodeHost" => "masternodehost",
        "JACK.MasternodeShares" => "masternodeshares",
        "JACK.Exchange" => "exchange",
        "JACK.PolyMarket" => "polymarket",
        _ => new string(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()),
    };

    // ---- Coin variants (from committed coin-variants.json) ------------------

    private async Task<int> SeedVariantsAsync(AppDbContext db, CancellationToken ct)
    {
        var path = Path.Combine(env.ContentRootPath, VariantsRelativePath);
        if (!File.Exists(path))
        {
            logger.LogWarning("Coin-variants catalogue file not found at {Path}; 0 variants seeded.", path);
            return await db.CoinVariants.CountAsync(ct);
        }

        List<VariantDto>? dtos;
        try
        {
            await using var stream = File.OpenRead(path);
            dtos = await JsonSerializer.DeserializeAsync<List<VariantDto>>(stream, JsonOpts, ct);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            logger.LogError(ex, "Failed to read/parse coin-variants catalogue at {Path}; variants left unchanged.", path);
            notifications.OpsError(SlackChannelKind.Stack, $"Failed to read/parse coin-variants catalogue at {path}", ex);
            return await db.CoinVariants.CountAsync(ct);
        }

        if (dtos is null || dtos.Count == 0)
        {
            logger.LogWarning("Coin-variants catalogue at {Path} was empty; 0 variants seeded.", path);
            return await db.CoinVariants.CountAsync(ct);
        }

        var existing = await db.CoinVariants.ToDictionaryAsync(v => v.VariantNo, ct);

        foreach (var dto in dtos)
        {
            if (!Enum.TryParse<CoinFamily>(dto.Family, ignoreCase: true, out var family))
            {
                logger.LogWarning("Variant #{No} has unknown family '{Family}'; skipped.", dto.VariantNo, dto.Family);
                continue;
            }

            var knobs = string.Join(",", dto.KnobBlocks ?? []);

            if (existing.TryGetValue(dto.VariantNo, out var have))
            {
                ApplyVariantChanges(have, dto, family, knobs);
            }
            else
            {
                db.CoinVariants.Add(new CoinVariant
                {
                    VariantNo = dto.VariantNo,
                    Base = dto.Base,
                    Family = family,
                    Algorithm = dto.Algorithm,
                    BaseVersion = dto.BaseVersion,
                    Name = dto.Name,
                    Ticker = dto.Ticker,
                    BinaryName = dto.BinaryName,
                    KnobBlocks = knobs,
                    RecipeFile = dto.RecipeFile,
                    Description = dto.Description,
                    Active = true,
                    SortOrder = dto.VariantNo,
                });
            }
        }

        await db.SaveChangesAsync(ct);
        return await db.CoinVariants.CountAsync(ct);
    }

    private static void ApplyVariantChanges(CoinVariant have, VariantDto dto, CoinFamily family, string knobs)
    {
        have.Base = dto.Base;
        have.Family = family;
        have.Algorithm = dto.Algorithm;
        have.BaseVersion = dto.BaseVersion;
        have.Name = dto.Name;
        have.Ticker = dto.Ticker;
        have.BinaryName = dto.BinaryName;
        have.KnobBlocks = knobs;
        have.RecipeFile = dto.RecipeFile;
        have.Description = dto.Description;
        have.SortOrder = dto.VariantNo;
    }

    private sealed record VariantDto(
        int VariantNo,
        string Base,
        string Family,
        string Algorithm,
        string BaseVersion,
        string Name,
        string Ticker,
        string BinaryName,
        string[]? KnobBlocks,
        string RecipeFile,
        string? Description);
}
