using Foundry.Core.Services.Build;
using Foundry.Core.Services.Build.Cloud;
using Foundry.Core.Services.Forge;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// Operator-only LIVE trigger for the on-demand cloud build farm: provision ONE box for a tier+job class,
/// and terminate a box. Same admin gate as the rest of the area (<c>[Area("Admin")] + [Authorize(Roles =
/// "Admin")]</c>). JSON in/out (these are operator API actions, not pages).
///
/// Provisioning is GUARDED behind <c>Hyperstack:Enabled</c>: with the provider disabled the provision action
/// returns 409 with a clear message and NEVER reaches the provisioner  -  so a box can never be launched by
/// accident. Terminate is always allowed (idempotent: deleting an already-gone box succeeds) so an operator
/// can always tear a box down.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
[Route("admin/buildfarm")]
public sealed class BuildFarmController(
    IBuildBoxProvisioner provisioner,
    ICloudProvisioner cloudProvisioner,
    ICloudAgentSecretStore secretStore,
    RemoteServerService servers,
    IBackfillQueue backfillQueue,
    ICostLedger costLedger,
    IOptionsMonitor<HyperstackOptions> options,
    ILogger<BuildFarmController> logger) : Controller
{
    /// <summary>The body of a provision request: which tier + job class to launch one box for.</summary>
    public sealed record ProvisionRequest(string? Tier, string? JobClass);

    /// <summary>
    /// <c>POST /admin/buildfarm/provision</c>  -  provision ONE box for the given tier + job class. Returns the
    /// outcome (boxId / agentId / hourly cost, or no-capacity with the per-candidate reasons). 409 when the
    /// provider is disabled; 400 on a bad tier / job class.
    /// </summary>
    [HttpPost("provision")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Provision([FromBody] ProvisionRequest request, CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Tier))
        {
            return BadRequest(new { error = "A tier is required (e.g. \"small\", \"medium\", \"large\", \"cpu\")." });
        }

        // Guard: never reach the provisioner while the provider is off  -  no accidental launch.
        if (!options.CurrentValue.Enabled)
        {
            return Conflict(new
            {
                error = "The cloud build farm is disabled (Hyperstack:Enabled=false). Enable it before provisioning a box.",
            });
        }

        if (options.CurrentValue.FindTier(request.Tier) is null)
        {
            return BadRequest(new { error = $"Unknown tier '{request.Tier}'." });
        }

        if (!TryParseJobClass(request.JobClass, out var jobClass))
        {
            return BadRequest(new { error = "JobClass must be 'Paid' or 'Testing'." });
        }

        var outcome = await provisioner.ProvisionForTierAsync(request.Tier.Trim(), jobClass, ct);

        if (!outcome.Succeeded)
        {
            logger.LogInformation(
                "Operator provision: tier '{Tier}' {JobClass} found no capacity.", request.Tier, jobClass);
            return Ok(new
            {
                result = "NoCapacity",
                reasons = outcome.Reasons.Select(r => new
                {
                    flavor = r.FlavorName,
                    region = r.Region,
                    hourlyCost = r.HourlyCost,
                    reason = r.Reason.ToString(),
                }),
            });
        }

        logger.LogInformation(
            "Operator provision: box {BoxId} for tier '{Tier}' {JobClass} at ${Cost}/hr (agent {Agent}).",
            outcome.Box!.BoxId, request.Tier, jobClass, outcome.HourlyCost, outcome.AgentId);

        return Ok(new
        {
            result = "Provisioned",
            boxId = outcome.Box!.BoxId,
            agentId = outcome.AgentId,
            ip = outcome.Box.Ip,
            status = outcome.Box.Status.ToString(),
            hourlyCost = outcome.HourlyCost,
        });
    }

    /// <summary>
    /// <c>POST /admin/buildfarm/terminate/{boxId}</c>  -  tear down a box: delete it at the provider, invalidate
    /// its per-box secret, and mark its <c>RemoteServer</c> row terminated. Idempotent. NOT gated on
    /// <c>Hyperstack:Enabled</c> for the row/secret cleanup; the provider delete is best-effort and surfaced.
    /// </summary>
    [HttpPost("terminate/{boxId}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Terminate(string boxId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(boxId))
        {
            return BadRequest(new { error = "A box id is required." });
        }
        boxId = boxId.Trim();

        var row = await servers.GetByCloudBoxIdAsync(boxId, ct);

        // 1. Delete at the provider. Best-effort: a disabled provider throws  -  surface it but still clean up the
        //    local row/secret so the operator is not left with a stuck row. NotYetDeletable (the box is still in
        //    BUILD) is a distinct, NON-fatal case: leave the box AND its DB row alone so it can be retried once
        //    the box reaches ACTIVE  -  do NOT invalidate the secret or mark it terminated.
        string? providerError = null;
        DeleteOutcome? outcome = null;
        try
        {
            outcome = await cloudProvisioner.DeleteAsync(boxId, ct);
        }
        catch (CloudProvisioningException ex)
        {
            providerError = ex.Message;
            logger.LogWarning(ex, "Operator terminate: provider delete failed for box {BoxId}.", boxId);
        }

        if (outcome == DeleteOutcome.NotYetDeletable)
        {
            logger.LogInformation(
                "Operator terminate: box {BoxId} (agent {Agent}) is still being created and cannot be deleted "
                + "yet; leaving it for a later attempt (row not marked terminated).", boxId, row?.AgentId ?? "?");
            return Ok(new
            {
                result = "NotYetDeletable",
                boxId,
                agentId = row?.AgentId,
                message = "The box is still being created and cannot be deleted yet; retry once it is ACTIVE.",
            });
        }

        // 2. Invalidate the per-box secret (so a torn-down box's Hello can no longer authenticate).
        if (!string.IsNullOrWhiteSpace(row?.AgentId))
        {
            await secretStore.InvalidateAsync(row.AgentId, ct);
        }

        // 3. Mark the RemoteServer row terminated (disabled + offline).
        var marked = await servers.MarkCloudBoxTerminatedAsync(boxId, ct);

        // 4. Release any opportunistic BACKFILL tasks this box held so they are not stranded (resumable on
        //    another box). No-op when the backfill feature is off / the queue is empty.
        if (!string.IsNullOrWhiteSpace(row?.AgentId))
        {
            await backfillQueue.RequeueLeasedForAsync(row.AgentId, ct);
        }

        logger.LogInformation(
            "Operator terminate: box {BoxId} (agent {Agent})  -  provider delete {Delete}, row {Row}.",
            boxId, row?.AgentId ?? "?", providerError is null ? "ok" : "failed", marked ? "marked" : "not found");

        return Ok(new
        {
            result = "Terminated",
            boxId,
            agentId = row?.AgentId,
            rowMarked = marked,
            providerDeleteError = providerError,
        });
    }

    /// <summary>
    /// <c>GET /admin/buildfarm/costs?from=&amp;to=</c>  -  the COGS rollup over a window (default: the last 30
    /// days). Read-only JSON: grand total, per-day, per-job-class and per-tier+region breakdowns. Closed boxes
    /// contribute their computed cost; still-open boxes accrue to now. Always available (cost is computed, not
    /// billed)  -  independent of <c>Hyperstack:Enabled</c>.
    /// </summary>
    [HttpGet("costs")]
    public async Task<IActionResult> Costs(DateTime? from, DateTime? to, CancellationToken ct)
    {
        var toUtc = (to ?? DateTime.UtcNow).ToUniversalTime();
        var fromUtc = (from ?? toUtc.AddDays(-30)).ToUniversalTime();

        var summary = await costLedger.SummariseAsync(fromUtc, toUtc, ct);

        return Ok(new
        {
            fromUtc = summary.FromUtc,
            toUtc = summary.ToUtc,
            grandTotal = summary.GrandTotal,
            openBoxCount = summary.OpenBoxCount,
            byDay = summary.ByDay.Select(d => new { day = d.Day.ToString("yyyy-MM-dd"), cost = d.Cost }),
            byJobClass = summary.ByJobClass.Select(j => new { jobClass = j.JobClass.ToString(), cost = j.Cost, boxCount = j.BoxCount }),
            byTierRegion = summary.ByTierRegion.Select(t => new { tier = t.Tier, region = t.Region, cost = t.Cost, boxCount = t.BoxCount }),
        });
    }

    private static bool TryParseJobClass(string? value, out BuildJobClass jobClass)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            jobClass = BuildJobClass.Testing; // default: the lower-cap "everything else" class
            return true;
        }
        return Enum.TryParse(value.Trim(), ignoreCase: true, out jobClass);
    }
}
