using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.Catalog;

namespace CoinCreatorsWebsite.Areas.Admin.Models;

/// <summary>The price-book products, grouped by <see cref="ProductCategory"/>.</summary>
public sealed class CatalogProductsViewModel
{
    public IReadOnlyList<ProductGroup> Groups { get; set; } = [];
    public int TotalCount { get; set; }
}

/// <summary>One category section of the product catalogue.</summary>
public sealed record ProductGroup(ProductCategory Category, IReadOnlyList<Product> Products);

/// <summary>The 62 coin variants with Base/Family filters.</summary>
public sealed class CatalogVariantsViewModel
{
    public IReadOnlyList<CoinVariant> Variants { get; set; } = [];

    /// <summary>Distinct base chains for the filter dropdown.</summary>
    public IReadOnlyList<string> Bases { get; set; } = [];

    /// <summary>The selected base filter, if any.</summary>
    public string? Base { get; set; }

    /// <summary>The selected family filter, if any.</summary>
    public CoinFamily? Family { get; set; }

    /// <summary>Total variants in the catalogue (before filtering).</summary>
    public int TotalCount { get; set; }
}
