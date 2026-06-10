using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Services.Github;
using Foundry.Core.Services.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = "Admin")]
public class DashboardController(
    AppDbContext db,
    UserManager<IdentityUser> userManager,
    PaymentPoolProvider pools,
    IOptions<GitHubOptions> gitHubOptions,
    GitHubTokenValidator gitHubTokenValidator) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var ordersByStatus = await db.CoinRequests
            .GroupBy(r => r.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count);

        var ordersByTier = await db.CoinRequests
            .GroupBy(r => r.Tier)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count);

        var intentsByStatus = await db.PaymentIntents
            .GroupBy(i => i.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count);

        var revenue = await db.PaymentIntents
            .Where(i => i.Status == PaymentStatus.Paid)
            .SumAsync(i => (long?)i.ReceivedSatoshis) ?? 0L;

        // Wallet slots across ALL coin pools (BTC + LTC) vs. those locked by an active intent.
        var allPoolAddresses = Enum.GetValues<PaymentCoin>()
            .SelectMany(c => pools.Pool(c))
            .ToList();
        var now = DateTime.UtcNow;
        var lockedAddresses = await db.PaymentIntents
            .Where(i => i.Status == PaymentStatus.AwaitingDeposit && i.ExpiresUtc > now)
            .Select(i => i.Address)
            .Distinct()
            .ToListAsync();
        var lockedSet = new HashSet<string>(lockedAddresses, StringComparer.Ordinal);
        var inUse = allPoolAddresses.Count(a => lockedSet.Contains(a));

        var recentOrders = await db.CoinRequests
            .OrderByDescending(r => r.CreatedUtc)
            .Take(10)
            .Select(r => new { r.Id, r.Name, r.Ticker, r.Tier, r.Status, r.CreatedUtc, r.OwnerUserId })
            .ToListAsync();

        var emails = await ResolveEmailsAsync(recentOrders.Select(o => o.OwnerUserId));

        var recentOrderRows = recentOrders
            .Select(o => new RecentOrderRow(
                o.Id, o.Name, o.Ticker, o.Tier, o.Status, o.CreatedUtc,
                emails.GetValueOrDefault(o.OwnerUserId, "(unknown)")))
            .ToList();

        var recentPayments = await db.PaymentIntents
            .OrderByDescending(i => i.CreatedUtc)
            .Take(10)
            .Select(i => new RecentPaymentRow(
                i.Id, i.CoinRequestId ?? 0,
                i.CoinRequest != null ? i.CoinRequest.Ticker : "—",
                i.Address, i.ExpectedSatoshis, i.ReceivedSatoshis, i.Status, i.CreatedUtc))
            .ToListAsync();

        // GitHub PAT least-privilege status (read-only) — only when the GitHub feature is on. The token is
        // read from the env var inside the validator at call time and is never returned/displayed.
        GitHubTokenStatus? gitHubToken = null;
        var gh = gitHubOptions.Value;
        if (gh.Enabled)
        {
            var token = Environment.GetEnvironmentVariable(gh.TokenEnvVar);
            gitHubToken = await gitHubTokenValidator.ValidateAsync(token, gh.Private, ct);
        }

        var vm = new DashboardViewModel
        {
            TotalOrders = ordersByStatus.Values.Sum(),
            OrdersByStatus = ordersByStatus,
            OrdersByTier = ordersByTier,
            TotalIntents = intentsByStatus.Values.Sum(),
            IntentsByStatus = intentsByStatus,
            RevenueSatoshis = revenue,
            WalletSlotsTotal = allPoolAddresses.Count,
            WalletSlotsInUse = inUse,
            RecentOrders = recentOrderRows,
            RecentPayments = recentPayments,
            GitHubToken = gitHubToken,
        };

        return View(vm);
    }

    private async Task<Dictionary<string, string>> ResolveEmailsAsync(IEnumerable<string> userIds)
    {
        var ids = userIds.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<string, string>();
        }

        return await userManager.Users
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.Email })
            .ToDictionaryAsync(u => u.Id, u => u.Email ?? "(no email)");
    }
}
