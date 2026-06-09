using CoinCreatorsWebsite.Areas.Admin.Models;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CoinCreatorsWebsite.Areas.Admin.Controllers;

/// <summary>
/// Read-only admin views over the published catalogue: the price-book <c>Products</c> (grouped
/// by category) and the 62 <c>CoinVariants</c> (filterable by base/family). Both tables are
/// seeded/maintained by <c>CatalogSeeder</c>; this controller never mutates them.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class CatalogController(AppDbContext db) : Controller
{
    public IActionResult Index() => RedirectToAction(nameof(Products));

    public async Task<IActionResult> Products()
    {
        var products = await db.Products
            .AsNoTracking()
            .OrderBy(p => p.Category)
            .ThenBy(p => p.SortOrder)
            .ToListAsync();

        var groups = products
            .GroupBy(p => p.Category)
            .OrderBy(g => g.Key)
            .Select(g => new ProductGroup(g.Key, g.OrderBy(p => p.SortOrder).ToList()))
            .ToList();

        return View(new CatalogProductsViewModel { Groups = groups, TotalCount = products.Count });
    }

    public async Task<IActionResult> Variants(string? @base, CoinFamily? family)
    {
        var total = await db.CoinVariants.CountAsync();

        var bases = await db.CoinVariants
            .AsNoTracking()
            .Select(v => v.Base)
            .Distinct()
            .OrderBy(b => b)
            .ToListAsync();

        var query = db.CoinVariants.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(@base))
        {
            query = query.Where(v => v.Base == @base);
        }

        if (family is { } f)
        {
            query = query.Where(v => v.Family == f);
        }

        var variants = await query
            .OrderBy(v => v.SortOrder)
            .ThenBy(v => v.VariantNo)
            .ToListAsync();

        return View(new CatalogVariantsViewModel
        {
            Variants = variants,
            Bases = bases,
            Base = @base,
            Family = family,
            TotalCount = total,
        });
    }
}
