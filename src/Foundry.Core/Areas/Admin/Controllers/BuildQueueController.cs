using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// The LIVE build-queue board: a focused, auto-refreshing operator view of queued / building / recently
/// finished jobs (status, coin, attempt, timings, last error) with an expandable per-row log panel that
/// tails each job's persisted build log via <see cref="Log"/>. Inline Requeue / Cancel reuse the EXISTING
/// <see cref="BuildsController.Requeue"/> action (same DB transition, same compensation accounting)  -  this
/// controller never duplicates that logic; its forms POST to <c>Builds/Requeue</c>.
///
/// The per-job log here is the <see cref="CoinRequest.BuildLog"/> the BuildWorker persists at each terminal
/// state (and on the source-zip checkpoint), so it is the same log the Builds detail page shows  -  no separate
/// persistence is invented.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class BuildQueueController(AppDbContext db) : Controller
{
    private static readonly CoinRequestStatus[] ActiveStates =
        [CoinRequestStatus.Queued, CoinRequestStatus.Building];

    private static readonly CoinRequestStatus[] FinishedStates =
        [CoinRequestStatus.Ready, CoinRequestStatus.Failed];

    public async Task<IActionResult> Index()
    {
        var active = await db.CoinRequests
            .AsNoTracking()
            .Where(r => ActiveStates.Contains(r.Status))
            .OrderBy(r => r.CreatedUtc)
            .Select(Row())
            .ToListAsync();

        var recent = await db.CoinRequests
            .AsNoTracking()
            .Where(r => FinishedStates.Contains(r.Status))
            .OrderByDescending(r => r.BuildFinishedUtc ?? r.CreatedUtc)
            .Take(25)
            .Select(Row())
            .ToListAsync();

        return View(new BuildQueueViewModel(active, recent));
    }

    /// <summary>
    /// The latest persisted build log for one job, for live tailing in the expandable per-row panel. Returns
    /// the log text + last error as JSON; 404 when the request is unknown. Read-only.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Log(int id)
    {
        var row = await db.CoinRequests
            .AsNoTracking()
            .Where(r => r.Id == id)
            .Select(r => new { r.Id, r.Status, r.BuildLog, r.LastBuildError })
            .FirstOrDefaultAsync();

        if (row is null)
        {
            return NotFound();
        }

        return Json(new
        {
            id = row.Id,
            status = row.Status.ToString(),
            error = row.LastBuildError,
            log = row.BuildLog ?? string.Empty,
        });
    }

    /// <summary>Project a coin request onto the lean queue row (the heavy BuildLog stays out of the grid query).</summary>
    private static System.Linq.Expressions.Expression<Func<CoinRequest, BuildQueueRow>> Row() =>
        r => new BuildQueueRow(
            r.Id,
            r.Name,
            r.Ticker,
            r.Tier,
            r.Status,
            r.BuildAttempts,
            r.CreatedUtc,
            r.BuildStartedUtc,
            r.BuildFinishedUtc,
            r.LastBuildError,
            r.BuildLog != null && r.BuildLog != "");
}
