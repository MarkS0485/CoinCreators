using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Foundry.Core.Controllers;

/// <summary>
/// Public, anonymous documentation hub at <c>/docs</c>. Each topic is its own action/view rendered
/// against the site <c>_Layout</c> (same hero/section/card patterns as the marketing pages). The
/// API guide links out to the interactive Swagger UI at <c>/docs/api</c> (served by Swashbuckle,
/// not by this controller). Brand/contact/version come from <see cref="Foundry.Core.Models.SiteInfo"/>.
/// </summary>
[AllowAnonymous]
[Route("docs")]
public class DocsController : Controller
{
    /// <summary>Docs landing — what the foundry is + a topic index / getting-started path.</summary>
    [HttpGet("")]
    public IActionResult Index() => View();

    /// <summary>Getting started: sign up and build your first coin (the free demo path).</summary>
    [HttpGet("getting-started")]
    public IActionResult GettingStarted() => View();

    /// <summary>Building a coin: the submit wizard, the bases, and what is editable.</summary>
    [HttpGet("building-a-coin")]
    public IActionResult BuildingACoin() => View();

    /// <summary>Coin families &amp; bases: the 4 consensus families and the 22 build-proven bases.</summary>
    [HttpGet("coin-bases")]
    public IActionResult CoinBases() => View();

    /// <summary>Policy matrix guide: editable / locked / coming-soon / forbidden and safe ranges.</summary>
    [HttpGet("policy-matrix")]
    public IActionResult PolicyMatrix() => View();

    /// <summary>Pricing &amp; billing: demo/mirror/custom/bespoke SKUs, maintenance, discounts, crypto checkout.</summary>
    [HttpGet("pricing-billing")]
    public IActionResult PricingBilling() => View();

    /// <summary>Pre-orders &amp; the JACK suite: the platforms, the 1 Oct 2026 ETA, the 10% deposit model.</summary>
    [HttpGet("preorders-jack")]
    public IActionResult PreordersJack() => View();

    /// <summary>Maintenance &amp; updates: Monthly/Weekly/Daily cadences and the source-tree patching model.</summary>
    [HttpGet("maintenance-updates")]
    public IActionResult MaintenanceUpdates() => View();

    /// <summary>Payments &amp; crypto: BTC/LTC receive-only pools, the payment window and confirmations.</summary>
    [HttpGet("payments")]
    public IActionResult Payments() => View();

    /// <summary>White-label / reseller: build tokens, volume tiers, the 30% discount and HMAC signing.</summary>
    [HttpGet("white-label")]
    public IActionResult WhiteLabel() => View();

    /// <summary>Security: no self-termination, private repo delivery, receive-only (no private keys held).</summary>
    [HttpGet("security")]
    public IActionResult Security() => View();

    /// <summary>Troubleshooting / FAQ: common issues — delivery time, demo expiry, payments, repo access.</summary>
    [HttpGet("faq")]
    public IActionResult Faq() => View();

    /// <summary>Downloads &amp; updates: the artifacts you receive and how rebuilds/updates work.</summary>
    [HttpGet("downloads")]
    public IActionResult Downloads() => View();

    /// <summary>Discord: linking your account, the per-order channel, and where updates appear.</summary>
    [HttpGet("discord")]
    public IActionResult Discord() => View();

    /// <summary>
    /// API guide: programmatic build API overview + HMAC signing walk-through + a prominent link
    /// to the interactive Swagger UI. Served at <c>/docs/api-guide</c> so it does not collide with
    /// the Swagger UI route <c>/docs/api</c> (which Swashbuckle owns).
    /// </summary>
    [HttpGet("api-guide")]
    public IActionResult Api() => View();

    /// <summary>Support &amp; FAQ pointer: where to get help (support tickets, contact, Discord).</summary>
    [HttpGet("support")]
    public IActionResult Support() => View();
}
