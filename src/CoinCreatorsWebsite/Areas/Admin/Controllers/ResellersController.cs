using CoinCreatorsWebsite.Areas.Admin.Models;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models.WhiteLabel;
using CoinCreatorsWebsite.Services.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Areas.Admin.Controllers;

/// <summary>
/// Admin management of white-label resellers: list, mark/unmark a user Whitelabel (issues/rotates
/// the HMAC API key + secret shown ONCE), set the discount, adjust the token balance (ledgered),
/// and view a reseller's ledger + builds. Onboarding is admin-only (no self-serve).
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class ResellersController(
    AppDbContext db,
    UserManager<IdentityUser> userManager,
    ResellerService resellers,
    IOptions<WhiteLabelOptions> wlOptions,
    ILogger<ResellersController> logger) : Controller
{
    private readonly WhiteLabelOptions _wl = wlOptions.Value;

    public async Task<IActionResult> Index()
    {
        var allResellers = await db.Resellers.AsNoTracking().ToListAsync();
        var users = await userManager.Users.Select(u => new { u.Id, u.Email }).ToListAsync();
        var emailById = users.ToDictionary(u => u.Id, u => u.Email ?? "(no email)");

        var rows = allResellers
            .OrderByDescending(r => r.Active)
            .ThenBy(r => r.BusinessName, StringComparer.OrdinalIgnoreCase)
            .Select(r => new ResellerRow(
                UserId: r.OwnerUserId,
                Email: emailById.GetValueOrDefault(r.OwnerUserId, "(unknown)"),
                IsWhitelabel: r.Active,
                ResellerId: r.Id,
                BusinessName: r.BusinessName,
                ApiKeyId: r.ApiKeyId,
                DiscountPercent: r.DiscountPercent,
                TokenBalance: r.TokenBalance,
                LastSeenUtc: r.LastSeenUtc))
            .ToList();

        var flagged = allResellers.Where(r => r.Active).Select(r => r.OwnerUserId).ToHashSet(StringComparer.Ordinal);
        var candidates = users
            .Where(u => !flagged.Contains(u.Id))
            .Select(u => (u.Id, Email: u.Email ?? "(no email)"))
            .OrderBy(u => u.Email, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return View(new ResellersIndexViewModel { Resellers = rows, Candidates = candidates });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Mark(string userId, string? businessName)
    {
        var user = await userManager.FindByIdAsync(userId);
        if (user is null)
        {
            return NotFound();
        }

        var creds = await resellers.MarkWhitelabelAsync(user, businessName ?? user.Email ?? "Reseller", _wl.DefaultDiscountPercent);
        logger.LogInformation("Admin {Admin} marked {Email} Whitelabel", User.Identity?.Name, user.Email);

        // Surface the secret ONCE on the detail page.
        TempData["NewKeyId"] = creds.ApiKeyId;
        TempData["NewSecret"] = creds.ApiSecret;
        TempData["Message"] = $"{user.Email} is now a Whitelabel reseller. The API secret is shown below — copy it now, it will not be shown again.";

        var reseller = await resellers.GetByUserAsync(user.Id);
        return RedirectToAction(nameof(Detail), new { id = reseller!.Id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Unmark(int id)
    {
        var reseller = await db.Resellers.FirstOrDefaultAsync(r => r.Id == id);
        if (reseller is null)
        {
            return NotFound();
        }
        var user = await userManager.FindByIdAsync(reseller.OwnerUserId);
        if (user is not null)
        {
            await resellers.UnmarkWhitelabelAsync(user);
            TempData["Message"] = $"{user.Email} is no longer a Whitelabel reseller (API key disabled).";
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RotateKey(int id)
    {
        var reseller = await db.Resellers.FirstOrDefaultAsync(r => r.Id == id);
        if (reseller is null)
        {
            return NotFound();
        }
        var creds = await resellers.RotateKeyAsync(reseller);
        TempData["NewKeyId"] = creds.ApiKeyId;
        TempData["NewSecret"] = creds.ApiSecret;
        TempData["Message"] = "A new API secret has been issued — copy it now, it will not be shown again.";
        return RedirectToAction(nameof(Detail), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetDiscount(int id, int discountPercent)
    {
        var reseller = await db.Resellers.FirstOrDefaultAsync(r => r.Id == id);
        if (reseller is null)
        {
            return NotFound();
        }
        reseller.DiscountPercent = Math.Clamp(discountPercent, 0, 100);
        await db.SaveChangesAsync();
        TempData["Message"] = $"Discount set to {reseller.DiscountPercent}%.";
        return RedirectToAction(nameof(Detail), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AdjustTokens(int id, int delta, string? notes)
    {
        var reseller = await db.Resellers.FirstOrDefaultAsync(r => r.Id == id);
        if (reseller is null)
        {
            return NotFound();
        }
        if (delta == 0)
        {
            TempData["Error"] = "Enter a non-zero adjustment.";
            return RedirectToAction(nameof(Detail), new { id });
        }
        try
        {
            var balance = await resellers.AdjustTokensAsync(reseller, delta, CreditLedgerKind.AdminAdjust,
                string.IsNullOrWhiteSpace(notes) ? $"Admin adjustment by {User.Identity?.Name}" : notes);
            TempData["Message"] = $"Token balance adjusted by {delta:+#;-#;0} → {balance}.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }
        return RedirectToAction(nameof(Detail), new { id });
    }

    public async Task<IActionResult> Detail(int id)
    {
        var reseller = await db.Resellers.FirstOrDefaultAsync(r => r.Id == id);
        if (reseller is null)
        {
            return NotFound();
        }
        var email = (await userManager.FindByIdAsync(reseller.OwnerUserId))?.Email ?? "(unknown)";
        var ledger = await db.CreditLedgerEntries
            .Where(l => l.ResellerId == id)
            .OrderByDescending(l => l.CreatedUtc)
            .Take(200)
            .ToListAsync();
        var buildCount = await db.CoinRequests.CountAsync(r => r.OwnerUserId == reseller.OwnerUserId);

        return View(new ResellerDetailViewModel
        {
            Reseller = reseller,
            Email = email,
            Ledger = ledger,
            BuildCount = buildCount,
            NewKeyId = TempData["NewKeyId"] as string,
            NewSecret = TempData["NewSecret"] as string,
        });
    }
}
