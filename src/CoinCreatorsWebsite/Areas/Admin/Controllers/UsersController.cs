using System.Security.Claims;
using CoinCreatorsWebsite.Areas.Admin.Models;
using CoinCreatorsWebsite.Areas.Admin.Services;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CoinCreatorsWebsite.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = "Admin")]
public class UsersController(
    AppDbContext db,
    UserManager<IdentityUser> userManager,
    ILogger<UsersController> logger) : Controller
{
    private string CurrentUserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index()
    {
        var users = await userManager.Users
            .Select(u => new { u.Id, u.Email, u.EmailConfirmed })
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
}
