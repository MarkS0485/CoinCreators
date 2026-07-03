using System.Text;
using Foundry.Core.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Foundry.Core.Controllers;

/// <summary>
/// Serves <c>/sitemap.xml</c> for search engines. Lists the PUBLIC, indexable routes only  -
/// authenticated/admin areas are excluded here and in <c>wwwroot/robots.txt</c>. URLs are built
/// off <see cref="SiteInfo.SiteUrl"/> (the public base), so they stay correct if the domain moves.
/// Keep <see cref="PublicPaths"/> in sync with the public nav/footer.
/// </summary>
[AllowAnonymous]
public sealed class SitemapController : Controller
{
    private static readonly string[] PublicPaths =
    {
        "/",
        "/Home/Features", "/Home/Pricing", "/Home/About", "/Home/Security", "/Home/Faq",
        "/Home/Updates", "/Home/GitWorkflow", "/Home/Software", "/Home/Changelog",
        "/Home/Roadmap", "/Home/Contact", "/Home/Privacy", "/Home/Terms",
        "/Technology", "/Matrix",
        "/docs", "/docs/getting-started", "/docs/building-a-coin", "/docs/coin-bases",
        "/docs/policy-matrix", "/docs/pricing-billing", "/docs/maintenance-updates",
        "/docs/payments", "/docs/white-label", "/docs/security", "/docs/faq",
        "/docs/downloads", "/docs/discord", "/docs/api-guide", "/docs/support",
    };

    [HttpGet("/sitemap.xml")]
    public IActionResult Index()
    {
        var baseUrl = SiteInfo.SiteUrl.TrimEnd('/');
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.Append("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">");
        foreach (var path in PublicPaths)
        {
            var loc = System.Security.SecurityElement.Escape(baseUrl + path);
            sb.Append("<url><loc>").Append(loc).Append("</loc>")
              .Append("<changefreq>weekly</changefreq>")
              .Append("<priority>").Append(path == "/" ? "1.0" : "0.7").Append("</priority>")
              .Append("</url>");
        }
        sb.Append("</urlset>");
        return Content(sb.ToString(), "application/xml", Encoding.UTF8);
    }
}
