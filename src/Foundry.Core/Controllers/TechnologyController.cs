using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Foundry.Core.Models.Tech;

namespace Foundry.Core.Controllers;

/// <summary>
/// Public Technology section: a data-driven hub over <see cref="TechCatalog"/> plus a single
/// detail template per package. Anonymous  -  this is marketing content.
/// </summary>
[AllowAnonymous]
public class TechnologyController : Controller
{
    // Hub: all packages, grouped by Group, rendered as cards.
    public IActionResult Index()
    {
        return View(TechCatalog.All);
    }

    // Detail: one package by slug, or 404. The view template is shared across all items.
    public IActionResult Detail(string id)
    {
        var item = TechCatalog.Find(id);
        if (item is null)
        {
            return NotFound();
        }

        return View(item);
    }
}
