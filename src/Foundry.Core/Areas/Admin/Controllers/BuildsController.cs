using System.Text;
using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Services.Build;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// Operator view of the in-app build engine. Shows the live queue and recently finished jobs
/// (with attempts, timings, artifact links and the per-job build log), plus a per-base
/// source-tree status panel. Guarded POST actions can re-queue a Failed/stuck job and prefetch
/// (clone) a base tree.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class BuildsController(
    AppDbContext db,
    IGenerationRunner runner,
    BaseTreeProvider baseTrees,
    IOptionsMonitor<BuildEngineOptions> engineOptions,
    IOptionsMonitor<Foundry.Core.Services.Update.CoinUpdateOptions> updateOptions,
    Foundry.Core.Services.Forge.IForgeAgentRegistry forgeAgents,
    Foundry.Core.Services.Forge.IForgeDispatcher forgeDispatcher,
    ILogger<BuildsController> logger) : Controller
{
    private static readonly CoinRequestStatus[] ActiveStates =
        [CoinRequestStatus.Queued, CoinRequestStatus.Building];

    private static readonly CoinRequestStatus[] FinishedStates =
        [CoinRequestStatus.Ready, CoinRequestStatus.Failed];

    /// <summary>
    /// Operator detail for one build: the latest-run snapshot, its full per-attempt history (newest
    /// first), and the latest artifact. Admins see the full, unsanitised logs.
    /// </summary>
    public async Task<IActionResult> Details(int id)
    {
        var row = await db.CoinRequests
            .AsNoTracking()
            .Where(r => r.Id == id)
            .Select(r => new
            {
                r.Id, r.Name, r.Ticker, r.Tier, r.Status, r.CreatedUtc,
                r.BuildAttempts, r.BuildStartedUtc, r.BuildFinishedUtc,
                r.BuildLog, r.LastBuildError,
                Runs = r.Runs
                    .OrderByDescending(b => b.Attempt)
                    .ThenByDescending(b => b.Id)
                    .Select(b => new Foundry.Core.Areas.Admin.Models.BuildAttemptRow(
                        b.Id, b.Attempt, b.Outcome, b.StartedUtc, b.FinishedUtc,
                        b.AssignedServerId, b.ServerName, b.Log, b.Error))
                    .ToList(),
                Artifact = r.Artifacts
                    .OrderByDescending(a => a.CreatedUtc)
                    .Select(a => new { a.Id, a.FileName, a.SizeBytes })
                    .FirstOrDefault(),
            })
            .FirstOrDefaultAsync();

        if (row is null)
        {
            return NotFound();
        }

        var vm = new Foundry.Core.Areas.Admin.Models.BuildDetailViewModel(
            row.Id, row.Name, row.Ticker, row.Tier, row.Status, row.CreatedUtc,
            row.BuildAttempts, row.BuildStartedUtc, row.BuildFinishedUtc,
            row.BuildLog, row.LastBuildError, row.Runs,
            row.Artifact?.Id, row.Artifact?.FileName, row.Artifact?.SizeBytes);

        return View(vm);
    }

    public async Task<IActionResult> Index()
    {
        var active = await Project(db.CoinRequests
            .AsNoTracking()
            .Where(r => ActiveStates.Contains(r.Status))
            .OrderBy(r => r.CreatedUtc));

        var recent = await Project(db.CoinRequests
            .AsNoTracking()
            .Where(r => FinishedStates.Contains(r.Status))
            .OrderByDescending(r => r.BuildFinishedUtc ?? r.CreatedUtc)
            .Take(40));

        var engine = engineOptions.CurrentValue;
        var baseStatuses = engine.BaseTrees
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new BaseTreeStatus(
                kv.Key,
                kv.Value.Path,
                !string.IsNullOrWhiteSpace(kv.Value.Path)
                    && Directory.Exists(kv.Value.Path)
                    && Directory.EnumerateFileSystemEntries(kv.Value.Path!).Any(),
                kv.Value.Repo,
                kv.Value.Tag))
            .ToList();

        var forgeRows = forgeAgents.Snapshot()
            .Select(s => new ForgeAgentRow(s.AgentId, s.Verbs, s.ConnectedUtc, s.LastSeenUtc, s.Connected))
            .ToList();

        // Scheduled continuous updates: paid orders on a maintenance plan, soonest-due first.
        var updateRows = await db.Orders
            .AsNoTracking()
            .Where(o => o.Status == OrderStatus.Paid && o.MaintenancePlan != MaintenancePlan.None)
            .OrderBy(o => o.NextUpdateDueUtc ?? DateTime.MaxValue)
            .Take(60)
            .Select(o => new UpdateRow(
                o.Id,
                o.OrderNumber,
                o.CoinRequest!.Name,
                o.CoinRequest!.Ticker,
                o.MaintenancePlan,
                o.NextUpdateDueUtc,
                o.LastUpdateUtc,
                o.LastUpdateStatus,
                o.UpdateClaimedUtc != null))
            .ToListAsync();

        var updateOpts = updateOptions.CurrentValue;

        var vm = new BuildsViewModel
        {
            EngineAvailable = runner.EngineAvailable,
            Active = active,
            Recent = recent,
            BaseTrees = baseStatuses,
            WorkDir = engine.WorkDir,
            AutoClone = engine.AutoClone,
            MaxConcurrent = engine.MaxConcurrent,
            PollIntervalSeconds = engine.PollIntervalSeconds,
            ForgeChannelEnabled = forgeDispatcher.ChannelEnabled,
            ForgeAgents = forgeRows,
            UpdateSchedulerEnabled = updateOpts.Enabled,
            UpdateScanIntervalSeconds = updateOpts.ScanIntervalSeconds,
            Updates = updateRows,
        };

        return View(vm);
    }

    /// <summary>Re-queue a Failed or stuck job so the worker picks it up again.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Requeue(int id)
    {
        var request = await db.CoinRequests.FirstOrDefaultAsync(r => r.Id == id);
        if (request is null)
        {
            return NotFound();
        }

        if (request.Status is not (CoinRequestStatus.Failed or CoinRequestStatus.Building))
        {
            TempData["Error"] = $"Request {id} is {request.Status}; only Failed or stuck Building jobs can be re-queued.";
            return RedirectToAction(nameof(Index));
        }

        request.Status = CoinRequestStatus.Queued;
        request.LastBuildError = null;
        request.BuildStartedUtc = null;
        request.BuildFinishedUtc = null;
        // Re-enter as a fresh, unassigned job so the scheduler re-places it cleanly and the
        // slot accounting can't carry stale assignment state from the previous (failed) run.
        request.AssignedServerId = null;
        request.AssignmentKind = null;
        await db.SaveChangesAsync();

        logger.LogInformation("Admin re-queued request {RequestId}", id);
        TempData["Message"] = $"Request {id} re-queued; the build worker will pick it up shortly.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Trigger a clone of a configured base source tree (so first builds are not blocked on it).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Prefetch(string baseName, CancellationToken ct)
    {
        var log = new StringBuilder();
        var path = await baseTrees.EnsureBaseTreeAsync(baseName, log, ct);
        if (path is null)
        {
            TempData["Error"] = $"Could not provide base tree '{baseName}'. " + log;
        }
        else
        {
            TempData["Message"] = $"Base tree '{baseName}' ready at {path}.";
        }

        return RedirectToAction(nameof(Index));
    }

    private static async Task<List<BuildRow>> Project(IQueryable<CoinRequest> q)
    {
        var rows = await q
            .Select(r => new
            {
                r.Id, r.Name, r.Ticker, r.Tier, r.Status, r.CreatedUtc,
                r.BuildAttempts, r.BuildStartedUtc, r.BuildFinishedUtc,
                r.LastBuildError, r.BuildLog,
                Artifact = r.Artifacts
                    .OrderByDescending(a => a.CreatedUtc)
                    .Select(a => new { a.Id, a.FileName, a.SizeBytes })
                    .FirstOrDefault(),
            })
            .ToListAsync();

        return rows.Select(r => new BuildRow(
            r.Id, r.Name, r.Ticker, r.Tier, r.Status, r.CreatedUtc,
            r.BuildAttempts, r.BuildStartedUtc, r.BuildFinishedUtc,
            r.Artifact?.Id, r.Artifact?.FileName, r.Artifact?.SizeBytes,
            r.LastBuildError, r.BuildLog)).ToList();
    }
}
