using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Areas.Admin.Services;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Services.Email;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = "Admin")]
public class UsersController(
    AppDbContext db,
    UserManager<IdentityUser> userManager,
    IEmailService email,
    Microsoft.Extensions.Options.IOptions<Foundry.Core.Models.Business.BusinessOptions> businessOptions,
    ILogger<UsersController> logger) : Controller
{
    private string CurrentUserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    // A ban is modelled as Identity lockout pushed to the far future. We treat any
    // lockout end strictly in the future as "banned" so a manual far-future end reads correctly.
    private static bool IsBanned(IdentityUser u)
        => u.LockoutEnd is { } end && end > DateTimeOffset.UtcNow;

    public async Task<IActionResult> Index()
    {
        var users = await userManager.Users
            .Select(u => new { u.Id, u.Email, u.EmailConfirmed, u.LockoutEnd })
            .ToListAsync();

        // Order rollups per owner, in one grouped pass over CoinRequests.
        var orderStats = await db.CoinRequests
            .GroupBy(r => r.OwnerUserId)
            .Select(g => new
            {
                OwnerUserId = g.Key,
                OrderCount = g.Count(),
            })
            .ToDictionaryAsync(x => x.OwnerUserId, x => x.OrderCount);

        // Paid-order count + spend per owner, from Paid intents.
        var paidStats = await db.PaymentIntents
            .Where(i => i.Status == PaymentStatus.Paid)
            .GroupBy(i => i.OwnerUserId)
            .Select(g => new
            {
                OwnerUserId = g.Key,
                PaidCount = g.Select(i => i.CoinRequestId).Distinct().Count(),
                Spent = g.Sum(i => (long?)i.ReceivedSatoshis) ?? 0L,
            })
            .ToDictionaryAsync(x => x.OwnerUserId, x => x);

        var adminIds = (await userManager.GetUsersInRoleAsync(AdminOptions.RoleName))
            .Select(u => u.Id)
            .ToHashSet(StringComparer.Ordinal);

        var rows = users
            .Select(u =>
            {
                paidStats.TryGetValue(u.Id, out var paid);
                return new UserRow(
                    Id: u.Id,
                    Email: u.Email ?? "(no email)",
                    EmailConfirmed: u.EmailConfirmed,
                    IsAdmin: adminIds.Contains(u.Id),
                    IsBanned: u.LockoutEnd is { } end && end > DateTimeOffset.UtcNow,
                    OrderCount: orderStats.GetValueOrDefault(u.Id, 0),
                    PaidOrderCount: paid?.PaidCount ?? 0,
                    TotalSpentSatoshis: paid?.Spent ?? 0L,
                    IsSelf: string.Equals(u.Id, CurrentUserId, StringComparison.Ordinal));
            })
            .OrderByDescending(r => r.IsAdmin)
            .ThenBy(r => r.Email, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return View(new UsersViewModel { Users = rows });
    }

    public async Task<IActionResult> Details(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return NotFound();
        }

        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFound();
        }

        var isAdmin = await userManager.IsInRoleAsync(user, AdminOptions.RoleName);

        // This user's coin-request orders (newest first).
        var orders = await db.CoinRequests
            .Where(r => r.OwnerUserId == id)
            .OrderByDescending(r => r.CreatedUtc)
            .Select(r => new UserOrderRow(r.Id, r.Name, r.Ticker, r.Status.ToString(), r.CreatedUtc))
            .ToListAsync();

        // Paid-order count + spend, mirroring the Index rollup but for this one owner.
        var paid = await db.PaymentIntents
            .Where(i => i.OwnerUserId == id && i.Status == PaymentStatus.Paid)
            .ToListAsync();
        var paidCount = paid.Select(i => i.CoinRequestId).Distinct().Count();
        var spent = paid.Sum(i => i.ReceivedSatoshis);

        var ticketCount = await db.Tickets.CountAsync(t => t.OwnerUserId == id);

        var vm = new UserDetailsViewModel
        {
            Id = user.Id,
            Email = user.Email ?? "(no email)",
            EmailConfirmed = user.EmailConfirmed,
            IsAdmin = isAdmin,
            IsBanned = IsBanned(user),
            IsSelf = string.Equals(user.Id, CurrentUserId, StringComparison.Ordinal),
            LockoutEnabled = user.LockoutEnabled,
            LockoutEnd = user.LockoutEnd,
            AccessFailedCount = user.AccessFailedCount,
            OrderCount = orders.Count,
            PaidOrderCount = paidCount,
            TotalSpentSatoshis = spent,
            TicketCount = ticketCount,
            Orders = orders,
        };

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleAdmin(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return NotFound();
        }

        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFound();
        }

        var isAdmin = await userManager.IsInRoleAsync(user, AdminOptions.RoleName);

        if (isAdmin)
        {
            // Guard against lockout: an admin can never remove their own Admin role.
            if (string.Equals(user.Id, CurrentUserId, StringComparison.Ordinal))
            {
                TempData["Error"] = "You cannot remove your own Admin role.";
                return RedirectToAction(nameof(Index));
            }

            var removed = await userManager.RemoveFromRoleAsync(user, AdminOptions.RoleName);
            if (removed.Succeeded)
            {
                logger.LogInformation("Admin {Admin} removed Admin role from {Email}",
                    User.Identity?.Name, user.Email);
                TempData["Message"] = $"Removed Admin from {user.Email}.";
            }
            else
            {
                TempData["Error"] = $"Could not remove Admin: {string.Join("; ", removed.Errors.Select(e => e.Description))}";
            }
        }
        else
        {
            var added = await userManager.AddToRoleAsync(user, AdminOptions.RoleName);
            if (added.Succeeded)
            {
                logger.LogInformation("Admin {Admin} granted Admin role to {Email}",
                    User.Identity?.Name, user.Email);
                TempData["Message"] = $"Granted Admin to {user.Email}.";
            }
            else
            {
                TempData["Error"] = $"Could not grant Admin: {string.Join("; ", added.Errors.Select(e => e.Description))}";
            }
        }

        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Generate a password-reset token and email the user a themed reset link. The link
    /// targets the Identity <c>/Account/ResetPassword</c> page with a base64url-encoded
    /// <c>code</c>  -  exactly the shape that page (and the public ForgotPassword flow) expects.
    /// In LogOnly email mode the send is logged, not transmitted, so this never breaks.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return NotFound();
        }

        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(user.Email))
        {
            TempData["Error"] = "This user has no email address, so a reset link cannot be sent.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        var callbackUrl = Url.Page(
            "/Account/ResetPassword",
            pageHandler: null,
            values: new { area = "Identity", code },
            protocol: Request.Scheme);

        var link = callbackUrl ?? string.Empty;
        var rendered = EmailTemplate.Render(new EmailContent
        {
            Title = "Reset your password",
            Heading = "Reset your password",
            Paragraphs =
            [
                "An administrator has initiated a password reset for your account. " +
                "Use the button below to choose a new password.",
            ],
            Cta = string.IsNullOrEmpty(link) ? null : new EmailCta("Reset your password", link),
            Outro =
            [
                new EmailParagraph("If the button doesn't work, copy and paste this link into your browser:", link, link),
                "If you did not expect this, you can safely ignore this email.",
            ],
        }, businessOptions.Value);

        await email.SendAsync(user.Email!, "Reset your password", rendered.Html, rendered.Text);

        logger.LogInformation("Admin {Admin} initiated a password reset for {Email}",
            User.Identity?.Name, user.Email);
        TempData["Message"] = $"Password-reset link sent to {user.Email}.";
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>
    /// Ban a user by enabling Identity lockout and setting the lockout end to the far future.
    /// An admin cannot ban themselves (mirrors the self-admin guard).
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Ban(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return NotFound();
        }

        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFound();
        }

        if (string.Equals(user.Id, CurrentUserId, StringComparison.Ordinal))
        {
            TempData["Error"] = "You cannot ban your own account.";
            return RedirectToAction(nameof(Details), new { id });
        }

        await userManager.SetLockoutEnabledAsync(user, true);
        var result = await userManager.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
        if (result.Succeeded)
        {
            logger.LogInformation("Admin {Admin} banned {Email}", User.Identity?.Name, user.Email);
            TempData["Message"] = $"Banned {user.Email}.";
        }
        else
        {
            TempData["Error"] = $"Could not ban user: {string.Join("; ", result.Errors.Select(e => e.Description))}";
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>Lift a ban by clearing the lockout end date.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Unban(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return NotFound();
        }

        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFound();
        }

        var result = await userManager.SetLockoutEndDateAsync(user, null);
        if (result.Succeeded)
        {
            // Also clear any accrued failed-access count so the unban is a clean slate.
            await userManager.ResetAccessFailedCountAsync(user);
            logger.LogInformation("Admin {Admin} unbanned {Email}", User.Identity?.Name, user.Email);
            TempData["Message"] = $"Unbanned {user.Email}.";
        }
        else
        {
            TempData["Error"] = $"Could not unban user: {string.Join("; ", result.Errors.Select(e => e.Description))}";
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>
    /// Flip the user's email-confirmed flag. Useful to unstick a user whose confirmation
    /// email never arrived, or to revoke a wrongly-confirmed address.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleEmailConfirmed(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return NotFound();
        }

        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFound();
        }

        user.EmailConfirmed = !user.EmailConfirmed;
        var result = await userManager.UpdateAsync(user);
        if (result.Succeeded)
        {
            logger.LogInformation("Admin {Admin} set EmailConfirmed={Confirmed} for {Email}",
                User.Identity?.Name, user.EmailConfirmed, user.Email);
            TempData["Message"] = user.EmailConfirmed
                ? $"Marked {user.Email} as confirmed."
                : $"Marked {user.Email} as unconfirmed.";
        }
        else
        {
            TempData["Error"] = $"Could not update email-confirmed state: {string.Join("; ", result.Errors.Select(e => e.Description))}";
        }

        return RedirectToAction(nameof(Details), new { id });
    }
}
