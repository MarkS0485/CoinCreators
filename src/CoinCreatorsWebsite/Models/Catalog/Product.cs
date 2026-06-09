namespace CoinCreatorsWebsite.Models.Catalog;

/// <summary>
/// A single price-book / service product in the published catalogue. Rows are seeded from
/// <see cref="Pricing"/> (the canonical C# constants) by the catalogue seeder and kept in
/// sync on every boot, so the DB is a queryable, machine-readable source of record without
/// ever diverging from the live checkout/pricing flow. Matched/upserted on <see cref="Code"/>.
/// </summary>
public class Product
{
    public int Id { get; set; }

    /// <summary>
    /// Stable, unique business key, e.g. <c>wallet.demo</c>, <c>wallet.mirror</c>,
    /// <c>wallet.custom.1</c>..<c>wallet.custom.4</c>, <c>maint.monthly</c>/<c>maint.weekly</c>/<c>maint.daily</c>,
    /// <c>addon.webwallet</c>/<c>addon.webwallet.updates</c>, etc. Never re-used for a different product.
    /// </summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>Which catalogue group this product belongs to.</summary>
    public ProductCategory Category { get; set; }

    /// <summary>Display name, e.g. "Mirror native spec" or "Web Wallet System (with updates)".</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Marketing/explanatory description.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Headline price in GBP. Stored as TEXT to avoid binary-float representation, like <see cref="Order"/> money columns.</summary>
    public decimal PriceGbp { get; set; }

    /// <summary>True if the price recurs (see <see cref="BillingPeriod"/>).</summary>
    public bool Recurring { get; set; }

    /// <summary>The recurrence period when <see cref="Recurring"/> is true; otherwise <see cref="BillingPeriod.None"/>.</summary>
    public BillingPeriod BillingPeriod { get; set; }

    /// <summary>True for not-yet-released products (the coming-soon add-ons).</summary>
    public bool ComingSoon { get; set; }

    /// <summary>True if the product is currently offered.</summary>
    public bool Active { get; set; } = true;

    /// <summary>Display ordering within a category.</summary>
    public int SortOrder { get; set; }

    /// <summary>Optional JSON metadata, e.g. <c>{"modifications":2}</c> or <c>{"withUpdates":true}</c>.</summary>
    public string? MetadataJson { get; set; }
}
