using System.ComponentModel.DataAnnotations;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Controllers;

/// <summary>
/// Public newsletter sign-up, posted from the site footer. Anonymous: anyone may subscribe.
/// Idempotent  -  re-submitting an address that already exists is treated as success, never an
/// error, so a visitor never sees a failure for "already subscribed".
/// </summary>
public class NewsletterController(AppDbContext db, ILogger<NewsletterController> logger) : Controller
{
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("contact")]
    public async Task<IActionResult> Subscribe(string? email, string? returnUrl, CancellationToken ct)
    {
        var normalised = (email ?? string.Empty).Trim().ToLowerInvariant();

        if (normalised.Length == 0 || !new EmailAddressAttribute().IsValid(normalised))
        {
            TempData["Error"] = "Please enter a valid email address to subscribe.";
            return RedirectBack(returnUrl);
        }

        try
        {
            var already = await db.NewsletterSubscribers
                .AnyAsync(s => s.Email == normalised, ct);

            if (!already)
            {
                db.NewsletterSubscribers.Add(new NewsletterSubscriber
                {
                    Email = normalised,
                    SourcePage = LocalReturnUrl(returnUrl),
                    CreatedUtc = DateTime.UtcNow,
                    IsActive = true,
                });
                await db.SaveChangesAsync(ct);
            }
        }
        catch (DbUpdateException ex)
        {
            // A concurrent insert can trip the unique index  -  that's still "subscribed". Don't error.
            logger.LogInformation(ex, "Newsletter subscribe hit a duplicate for an existing address.");
        }

        TempData["Message"] = "Thanks for subscribing  -  we'll keep you in the loop.";
        return RedirectBack(returnUrl);
    }

    /// <summary>Redirect back to the page the visitor came from when it's a safe local URL, else Home.</summary>
    private IActionResult RedirectBack(string? returnUrl)
    {
        var local = LocalReturnUrl(returnUrl);
        return local is not null ? Redirect(local) : RedirectToAction("Index", "Home");
    }

    private string? LocalReturnUrl(string? returnUrl)
        => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : null;
}
