using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Build;

namespace Foundry.Core.Controllers;

/// <summary>
/// Public, anonymous "system status" feed for the floating status drawer. Returns aggregate-only
/// numbers (no secrets, no per-customer detail) as a cheap show-of-force of live capacity + activity:
/// a few COUNT queries plus one sum over enabled remote build boxes. The internal library is always
/// credited as a node (4 cores / 8 GB) so the figures never read as "empty" with zero remotes.
/// </summary>
[AllowAnonymous]
[Route("stats")]
[EnableRateLimiting("public")]
public class StatsController(AppDbContext db) : Controller
{
    // The internal in-process build library is always credited, even with no remote agents online.
    private const int InternalCores = 4;
    private const int InternalRamGb = 8;

    [HttpGet("")]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        // ---- Coin-request lifecycle counts (cheap COUNTs) ----
        var queuedCoins = await db.CoinRequests
            .CountAsync(c => c.Status == CoinRequestStatus.Queued, ct);

        var building = await db.CoinRequests
            .CountAsync(c => c.Status == CoinRequestStatus.Building, ct);

        // In-flight = not yet delivered: Submitted, AwaitingPayment, Queued, Building.
        var outstandingOrders = await db.CoinRequests
            .CountAsync(c =>
                c.Status == CoinRequestStatus.Submitted ||
                c.Status == CoinRequestStatus.AwaitingPayment ||
                c.Status == CoinRequestStatus.Queued ||
                c.Status == CoinRequestStatus.Building, ct);

        var delivered = await db.CoinRequests
            .CountAsync(c => c.Status == CoinRequestStatus.Ready, ct);

        // ---- Capacity over ENABLED remote boxes, plus the always-credited internal library ----
        var remote = await db.RemoteServers
            .Where(s => s.Enabled && s.Kind == RemoteServerKind.Remote)
            .Select(s => new { s.Cores, s.RamGb, s.Status })
            .ToListAsync(ct);

        var totalCores = InternalCores + remote.Sum(s => s.Cores);
        var totalRamGb = InternalRamGb + remote.Sum(s => s.RamGb);
        var nodesOnline = 1 + remote.Count(s => s.Status == RemoteServerStatus.Online);

        // ---- Current build: coarse stage progress derived from artifact count ----
        object? currentBuild = null;
        var buildingCoin = await db.CoinRequests
            .Where(c => c.Status == CoinRequestStatus.Building)
            .Select(c => new
            {
                c.Name,
                c.Ticker,
                ArtifactCount = c.Artifacts.Count(),
            })
            .FirstOrDefaultAsync(ct);

        if (buildingCoin is not null)
        {
            // Pipeline writes: (0) generating/genesis -> (1) source zip -> (2) +linux wallet -> (3) +windows wallet.
            var progressPercent = buildingCoin.ArtifactCount switch
            {
                <= 0 => 15,
                1 => 50,
                2 => 75,
                _ => 95,
            };

            currentBuild = new
            {
                name = buildingCoin.Name,
                ticker = buildingCoin.Ticker,
                progressPercent,
            };
        }

        // ---- Overall queue drain: percent of the active set that reached a terminal state ----
        var queued = queuedCoins;
        var ready = delivered;
        var failed = await db.CoinRequests
            .CountAsync(c => c.Status == CoinRequestStatus.Failed, ct);

        var activeSet = queued + building + ready + failed;
        var queueProgressPercent = (int)Math.Round(100.0 * (ready + failed) / Math.Max(1, activeSet));

        return Json(new
        {
            queuedCoins,
            building,
            outstandingOrders,
            delivered,
            totalCores,
            totalRamGb,
            nodesOnline,
            currentBuild,
            queueProgressPercent,
        });
    }
}
