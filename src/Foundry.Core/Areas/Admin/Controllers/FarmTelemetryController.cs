using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Build.Cloud;
using Foundry.Core.Services.Forge;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// LIVE farm-telemetry board: every build box (the in-app Internal library, static Forge boxes, and on-demand
/// cloud boxes) with its live heartbeat, hardware, current load (InFlight), and  -  for cloud boxes  -  the captured
/// hourly rate and accrued lifetime spend from the COGS ledger. Plus the rolled-up fleet $/hr and a 30-day spend
/// figure. This intentionally overlaps the RemoteServers management page: that one is CRUD, this one is live cost
/// telemetry.
///
/// The Terminate action for a cloud box reuses the EXISTING teardown path: it forwards to
/// <see cref="RemoteServersController.CancelCloud"/>, which performs the provider delete then
/// <c>RemoteServerService.MarkCloudBoxTerminatedAsync</c> (closing the cost line)  -  no teardown logic is
/// duplicated here.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class FarmTelemetryController(
    RemoteServerService servers,
    IForgeAgentRegistry forgeAgents,
    ICloudProvisioner cloudProvisioner,
    AppDbContext db,
    ILogger<FarmTelemetryController> logger) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var all = await servers.ListAsync(ct);

        // Overlay the live per-frame heartbeat (the persisted RemoteServer.LastHeartbeatUtc only updates on
        // connect/disconnect  -  a steady-state agent's stored value goes stale). Mirrors RemoteServersController.
        var liveSeen = forgeAgents.Snapshot()
            .Where(a => !string.IsNullOrWhiteSpace(a.AgentId))
            .GroupBy(a => a.AgentId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Max(a => a.LastSeenUtc), StringComparer.Ordinal);

        // Per-box accrued spend from the COGS ledger, keyed by CloudBoxId. A closed line contributes its
        // ComputedCost; a still-open line accrues HourlyRate x hours(Started -> now). One box can have multiple
        // historical lines (re-provisioned under the same id is rare, but sum to be safe).
        var now = DateTime.UtcNow;
        var costRows = await db.BoxCostEntries.AsNoTracking().ToListAsync(ct);
        var spendByBox = costRows
            .GroupBy(c => c.CloudBoxId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.Sum(c => c.ComputedCost
                                ?? c.HourlyRate * (decimal)Math.Max(0, (now - c.StartedUtc).TotalHours)),
                StringComparer.Ordinal);
        var rateByBox = costRows
            .Where(c => c.EndedUtc == null)
            .GroupBy(c => c.CloudBoxId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(c => c.HourlyRate), StringComparer.Ordinal);

        var rows = all.Select(s =>
        {
            var kind = s.Kind == RemoteServerKind.Internal
                ? BoxKind.Internal
                : (string.IsNullOrWhiteSpace(s.CloudBoxId) ? BoxKind.Forge : BoxKind.Cloud);

            var hourly = s.CloudBoxId is { } id && rateByBox.TryGetValue(id, out var r) ? r : 0m;
            var spend = s.CloudBoxId is { } id2 && spendByBox.TryGetValue(id2, out var sp) ? sp : 0m;

            return new FarmBoxRow(
                Id: s.Id,
                Name: s.Name,
                Kind: kind,
                Enabled: s.Enabled,
                Status: s.Status,
                LastHeartbeatUtc: MostRecentHeartbeat(s, liveSeen),
                Cores: s.Cores,
                RamGb: s.RamGb,
                Capacity: s.Capacity,
                InFlight: s.InFlight,
                Endpoint: s.Endpoint,
                Region: s.Region,
                CloudBoxId: s.CloudBoxId,
                Tier: s.Tier,
                HourlyRate: hourly,
                LifetimeSpend: decimal.Round(spend, 4));
        }).ToList();

        // Fleet rollups: the live $/hr is the sum of OPEN cloud lines' captured rate; the window spend is the
        // sum of every box's accrued cost (closed + open-to-now) over the last 30 days of started lines.
        var windowStart = now.AddDays(-30);
        var liveHourly = costRows.Where(c => c.EndedUtc == null).Sum(c => c.HourlyRate);
        var windowSpend = costRows
            .Where(c => (c.EndedUtc ?? now) >= windowStart)
            .Sum(c => c.ComputedCost ?? c.HourlyRate * (decimal)Math.Max(0, (now - c.StartedUtc).TotalHours));
        var openBoxes = costRows.Count(c => c.EndedUtc == null);

        return View(new FarmTelemetryViewModel(
            rows, decimal.Round(liveHourly, 4), decimal.Round(windowSpend, 2), openBoxes));
    }

    /// <summary>
    /// Terminate a cloud box: ask the provider to delete it, then finalise the row + close the cost line via the
    /// EXISTING <c>RemoteServerService.MarkCloudBoxTerminatedAsync</c> (the same choke point CancelCloud / the
    /// FleetReaper use  -  no teardown logic is reinvented here). Guards non-cloud rows and is resilient: a still-
    /// provisioning box returns a transient warning, and a provisioning error surfaces as TempData, never a 500.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Terminate(int id, CancellationToken ct)
    {
        var server = await servers.GetAsync(id, ct);
        if (server is null)
        {
            return NotFound();
        }
        if (string.IsNullOrWhiteSpace(server.CloudBoxId))
        {
            TempData["Error"] = $"'{server.Name}' is not a cloud box  -  only on-demand cloud boxes can be terminated.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var outcome = await cloudProvisioner.DeleteAsync(server.CloudBoxId, ct);
            switch (outcome)
            {
                case DeleteOutcome.Deleted:
                case DeleteOutcome.NotFound:
                    await servers.MarkCloudBoxTerminatedAsync(server.CloudBoxId, ct);
                    TempData["Message"] = outcome == DeleteOutcome.NotFound
                        ? $"Cloud box for '{server.Name}' was already gone; row finalised."
                        : $"Cloud box for '{server.Name}' is being torn down; row finalised.";
                    break;

                case DeleteOutcome.NotYetDeletable:
                    TempData["Error"] =
                        $"'{server.Name}' is still provisioning and cannot be terminated yet  -  try again shortly.";
                    break;
            }
        }
        catch (CloudProvisioningException ex)
        {
            logger.LogWarning(ex, "Farm telemetry terminate of box {BoxId} failed.", server.CloudBoxId);
            TempData["Error"] = "Cloud terminate failed: " + ex.Message;
        }

        return RedirectToAction(nameof(Index));
    }

    /// <summary>The freshest heartbeat: the later of the persisted value and the live registry's per-frame value.</summary>
    private static DateTime? MostRecentHeartbeat(
        RemoteServer s, IReadOnlyDictionary<string, DateTime> liveSeen)
    {
        var persisted = s.LastHeartbeatUtc;
        if (string.IsNullOrWhiteSpace(s.AgentId) || !liveSeen.TryGetValue(s.AgentId, out var live))
        {
            return persisted;
        }
        return persisted is { } p && p > live ? p : live;
    }
}
