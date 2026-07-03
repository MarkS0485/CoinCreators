using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Build.Cloud;
using Foundry.Core.Services.Forge;
using Foundry.Core.Services.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// Admin management of build boxes (RemoteServers): the in-app library (Internal, capacity fixed 1,
/// non-deletable, label-only edit) and remote Forge agents (capacity sized by hardware). List + Create /
/// Edit / Delete / Enable-Disable. The website is the orchestrator; the BuildScheduler assigns work
/// across these boxes.
///
/// It also fronts the on-demand cloud build farm (Hyperstack): an operator can ORDER a box for a tier
/// (<see cref="ProvisionCloud()"/>) and CANCEL (terminate) a provisioned cloud box (<see cref="CancelCloud"/>).
/// The cloud work lives behind <c>FORGE_LIB</c> (the farm is only meaningful with the engine compiled in) AND
/// <c>Hyperstack:Enabled</c>; when either is off the UI degrades to a clear "cloud provisioning not available"
/// state and every action returns a friendly TempData message  -  no admin action ever 500s because the farm
/// is off or the provider errored.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class RemoteServersController(
    RemoteServerService servers,
    IForgeAgentRegistry forgeAgents,
    ICloudProvisioner cloudProvisioner,
    IBuildBoxProvisioner buildBoxProvisioner,
    IFlavorPriceBook priceBook,
    IOptionsMonitor<HyperstackOptions> hyperstackOptions,
#pragma warning disable CS9113 // secrets is only consumed under FORGE_LIB (cloud-farm config check).
    ISecretResolver secrets,
#pragma warning restore CS9113
    ILogger<RemoteServersController> logger) : Controller
{
    /// <summary>
    /// Whether the on-demand cloud build farm can actually do live work. Requires the Forge engine compiled in
    /// (<c>FORGE_LIB</c>)  -  the farm provisions Forge build boxes, so it is meaningless without it  -  AND the
    /// Hyperstack provider switched on. When false the UI shows a "not available / disabled" state and the
    /// provisioner/allocator stay inert (they throw before any HTTP).
    /// </summary>
    private bool CloudFarmEnabled =>
#if FORGE_LIB
        hyperstackOptions.CurrentValue.Enabled;
#else
        false;
#endif

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var all = await servers.ListAsync(ct);

        // The persisted RemoteServer.LastHeartbeatUtc is only stamped on connect (Hello) and disconnect:
        // a steady-state agent never re-writes it, so the stored value goes stale while the box is happily
        // connected. The live per-frame liveness lives in the agent registry's in-memory snapshot
        // (LastSeenUtc advances on EVERY verified frame). Overlay that live value so "last heartbeat"
        // reflects the most recent contact, not just when the box first dialled in.
        var liveSeen = forgeAgents.Snapshot()
            .Where(a => !string.IsNullOrWhiteSpace(a.AgentId))
            .GroupBy(a => a.AgentId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Max(a => a.LastSeenUtc), StringComparer.Ordinal);

        var rows = all
            .Select(s => new RemoteServerRow(
                Id: s.Id,
                Name: s.Name,
                Kind: s.Kind,
                AgentId: s.AgentId,
                Endpoint: s.Endpoint,
                Cores: s.Cores,
                RamGb: s.RamGb,
                Capacity: s.Capacity,
                InFlight: s.InFlight,
                FreeSlots: s.FreeSlots,
                Enabled: s.Enabled,
                Status: s.Status,
                LastHeartbeatUtc: MostRecentHeartbeat(s, liveSeen),
                AllowedVerbsCsv: s.AllowedVerbsCsv,
                AllowedBasesCsv: s.AllowedBasesCsv,
                CloudBoxId: s.CloudBoxId,
                Tier: s.Tier,
                Region: s.Region,
                CloudProvisionedUtc: s.CloudProvisionedUtc))
            .ToList();

        return View(new RemoteServersIndexViewModel(rows) { CloudAvailable = CloudFarmEnabled });
    }

    /// <summary>
    /// The freshest heartbeat for a row: the later of the persisted <see cref="RemoteServer.LastHeartbeatUtc"/>
    /// (written on connect/disconnect) and the live registry's per-frame <c>LastSeenUtc</c> (advances on every
    /// verified frame). Returns null only when neither source has ever seen the agent.
    /// </summary>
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

    [HttpGet]
    public IActionResult Create()
        => View("Edit", new RemoteServerEditViewModel { IsNew = true, Enabled = true, AllowedBasesCsv = "*" });

    [HttpGet]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var s = await servers.GetAsync(id, ct);
        if (s is null)
        {
            return NotFound();
        }
        return View(new RemoteServerEditViewModel
        {
            Id = s.Id,
            IsNew = false,
            IsInternal = s.Kind == RemoteServerKind.Internal,
            Name = s.Name,
            Endpoint = s.Endpoint,
            Cores = s.Cores,
            RamGb = s.RamGb,
            AllowedVerbsCsv = s.AllowedVerbsCsv,
            AllowedBasesCsv = s.AllowedBasesCsv,
            Enabled = s.Enabled,
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(RemoteServerEditViewModel form, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(form.Name))
        {
            ModelState.AddModelError(nameof(form.Name), "A server name is required.");
            return View("Edit", form);
        }

        if (form.IsNew)
        {
            try
            {
                await servers.CreateRemoteAsync(
                    form.Name, agentId: null, form.Endpoint, form.Cores, form.RamGb,
                    form.AllowedVerbsCsv, form.AllowedBasesCsv, form.Enabled, ct);
                TempData["Message"] = $"Build box '{form.Name}' created.";
            }
            catch (Exception ex)
            {
                // Most likely the unique-name constraint; surface a friendly message and redisplay.
                logger.LogWarning(ex, "Create build box failed");
                ModelState.AddModelError(string.Empty, "Could not create the server (is the name unique?).");
                return View("Edit", form);
            }
        }
        else
        {
            var ok = await servers.UpdateAsync(
                form.Id, form.Name, form.Endpoint, form.Cores, form.RamGb,
                form.AllowedVerbsCsv, form.AllowedBasesCsv, form.Enabled, ct);
            if (!ok)
            {
                return NotFound();
            }
            TempData["Message"] = $"Build box '{form.Name}' updated.";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetEnabled(int id, bool enabled, CancellationToken ct)
    {
        var ok = await servers.SetEnabledAsync(id, enabled, ct);
        if (!ok)
        {
            return NotFound();
        }
        TempData["Message"] = enabled ? "Server enabled." : "Server disabled (no new work will be assigned).";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var ok = await servers.DeleteAsync(id, ct);
        TempData[ok ? "Message" : "Error"] = ok
            ? "Build box deleted."
            : "The in-app library cannot be deleted.";
        return RedirectToAction(nameof(Index));
    }

    // ---- On-demand cloud build farm (Hyperstack): order + cancel a box ------------------------------------

    /// <summary>
    /// The "Order a cloud build server" picker: one card per configured tier (small/medium/large/cpu) with its
    /// capacity, primary candidate flavour + derived region, best-effort live availability and best-effort
    /// estimated $/hr. When the farm is not usable (not FORGE_LIB / Hyperstack disabled / API key or portal URLs
    /// unset) it renders a "not configured" panel listing exactly what is missing instead of the order form.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> ProvisionCloud(CancellationToken ct)
    {
        var missing = MissingCloudConfig();
        if (missing.Count > 0)
        {
            return View(new ProvisionCloudViewModel { Configured = false, MissingItems = missing });
        }

        var opts = hyperstackOptions.CurrentValue;
        var tiers = new List<ProvisionTierOption>();

        // Stable display order; only tiers that are actually configured are shown.
        foreach (var name in new[] { "small", "medium", "large", "cpu" })
        {
            var tier = opts.FindTier(name);
            var primary = tier?.EffectiveCandidates().FirstOrDefault();
            if (tier is null || primary is null)
            {
                continue;
            }

            // Availability + cost are BEST-EFFORT: a provider hiccup must never break the picker. Each is
            // independently guarded so one failing does not blank the other.
            var availability = "Unknown";
            try
            {
                var stock = await cloudProvisioner.GetFlavorAvailabilityAsync(primary.FlavorName, primary.Region, ct);
                availability = stock switch
                {
                    FlavorAvailability.InStock => "In stock",
                    FlavorAvailability.OutOfStock => "Out of stock",
                    _ => "Unknown",
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogInformation(ex, "Cloud picker: availability check failed for {Flavor} ({Region}).", primary.FlavorName, primary.Region);
            }

            decimal hourly = 0m;
            try
            {
                hourly = await priceBook.HourlyCostAsync(primary, ct); // never throws  -  falls back to config
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogInformation(ex, "Cloud picker: cost estimate failed for {Flavor}.", primary.FlavorName);
            }

            tiers.Add(new ProvisionTierOption(
                Name: name,
                Capacity: tier.Capacity,
                FlavorName: primary.FlavorName,
                Region: string.IsNullOrWhiteSpace(primary.Region) ? " - " : primary.Region,
                Gpu: string.IsNullOrWhiteSpace(primary.Gpu) ? null : primary.Gpu,
                CandidateCount: tier.EffectiveCandidates().Count,
                Availability: availability,
                HourlyCost: hourly));
        }

        return View(new ProvisionCloudViewModel { Configured = true, Tiers = tiers });
    }

    /// <summary>
    /// Order one on-demand cloud build box for the chosen tier as a PAID-class box (so it can serve customer
    /// builds  -  spot candidates are skipped). Routes through <see cref="IBuildBoxProvisioner"/> so the box becomes
    /// a usable build box (cloud-init + secret + cost ledger + RemoteServer row), not a bare VM. Resilient: a
    /// disabled farm yields a friendly message (the provisioner returns no-capacity, never throws), and any
    /// <see cref="CloudProvisioningException"/> is caught and surfaced as TempData rather than a 500.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ProvisionCloud(ProvisionCloudViewModel form, CancellationToken ct)
    {
        var missing = MissingCloudConfig();
        if (missing.Count > 0)
        {
            TempData["Error"] = "Cloud provisioning is not available: " + string.Join("; ", missing) + ".";
            return RedirectToAction(nameof(Index));
        }

        var tierName = form.Tier?.Trim();
        if (string.IsNullOrWhiteSpace(tierName) || hyperstackOptions.CurrentValue.FindTier(tierName) is null)
        {
            TempData["Error"] = $"Unknown tier '{form.Tier}'. Choose one of the configured tiers.";
            return RedirectToAction(nameof(ProvisionCloud));
        }

        try
        {
            var outcome = await buildBoxProvisioner.ProvisionForTierAsync(tierName, BuildJobClass.Paid, ct);
            if (outcome.Succeeded && outcome.Box is { } box)
            {
                TempData["Message"] =
                    $"Provisioned cloud build box {box.BoxId} (agent {outcome.AgentId}, tier {tierName}) at ${outcome.HourlyCost:0.###}/hr. " +
                    "It will appear Offline until it dials in.";
            }
            else
            {
                TempData["Error"] =
                    $"Could not provision a {tierName} box  -  no capacity. " + SummariseReasons(outcome.Reasons);
            }
        }
        catch (CloudProvisioningException ex)
        {
            logger.LogWarning(ex, "Cloud provision for tier {Tier} failed.", tierName);
            TempData["Error"] = "Cloud provisioning failed: " + ex.Message;
        }

        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Cancel (terminate) the cloud box behind a RemoteServer row: ask the provider to delete it, then close the
    /// cost line + disable/offline the row. Guards non-cloud rows (no CloudBoxId => nothing to cancel). On a
    /// still-provisioning box the provider returns NotYetDeletable  -  a transient warning, retry shortly. Resilient:
    /// a <see cref="CloudProvisioningException"/> is caught and surfaced as TempData rather than a 500.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelCloud(int id, CancellationToken ct)
    {
        var server = await servers.GetAsync(id, ct);
        if (server is null)
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(server.CloudBoxId))
        {
            TempData["Error"] = $"'{server.Name}' is not a cloud box  -  use Delete to remove its row.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var outcome = await cloudProvisioner.DeleteAsync(server.CloudBoxId, ct);
            switch (outcome)
            {
                case DeleteOutcome.Deleted:
                case DeleteOutcome.NotFound:
                    // Provider has it gone (or never knew it): finalise the row + close the cost line.
                    await servers.MarkCloudBoxTerminatedAsync(server.CloudBoxId, ct);
                    TempData["Message"] = outcome == DeleteOutcome.NotFound
                        ? $"Cloud box for '{server.Name}' was already gone; row finalised."
                        : $"Cloud box for '{server.Name}' is being torn down; row finalised.";
                    break;

                case DeleteOutcome.NotYetDeletable:
                    TempData["Error"] =
                        $"'{server.Name}' is still provisioning and cannot be cancelled yet  -  try again shortly.";
                    break;
            }
        }
        catch (CloudProvisioningException ex)
        {
            logger.LogWarning(ex, "Cancel cloud box {BoxId} failed.", server.CloudBoxId);
            TempData["Error"] = "Cloud cancel failed: " + ex.Message;
        }

        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// The list of what is missing before the cloud farm can do live work, in operator terms. Empty => ready.
    /// Reports: the engine/provider switch (FORGE_LIB + Hyperstack:Enabled), the API key env var, and the portal
    /// URLs a provisioned box needs to dial home and fetch its artifacts.
    /// </summary>
    private List<string> MissingCloudConfig()
    {
        var missing = new List<string>();

#if !FORGE_LIB
        missing.Add("the Forge build engine is not compiled in (FORGE_LIB)");
        return missing;
#else
        var opts = hyperstackOptions.CurrentValue;
        if (!opts.Enabled)
        {
            missing.Add("Hyperstack:Enabled is false");
        }
        if (secrets.Resolve("Hyperstack:ApiKey", opts.ApiKeyEnvVar) is null)
        {
            missing.Add($"the Hyperstack API key (DB key 'Hyperstack:ApiKey' / env var {opts.ApiKeyEnvVar}) is not set");
        }
        if (string.IsNullOrWhiteSpace(opts.PortalWssUrl))
        {
            missing.Add("Hyperstack:PortalWssUrl is not set");
        }
        if (string.IsNullOrWhiteSpace(opts.PortalPublicBaseUrl))
        {
            missing.Add("Hyperstack:PortalPublicBaseUrl is not set");
        }
        return missing;
#endif
    }

    /// <summary>A short, human-readable summary of the allocator's per-candidate skip/fail reasons.</summary>
    private static string SummariseReasons(IReadOnlyList<CandidateOutcome> reasons)
    {
        if (reasons is null || reasons.Count == 0)
        {
            return "The provider reported no available capacity (provider may be disabled or out of stock).";
        }
        var parts = reasons.Select(r =>
            $"{r.FlavorName} ({r.Region}): {AdminUi.HumanizeName(r.Reason.ToString())}" +
            (string.IsNullOrWhiteSpace(r.Detail) ? string.Empty : $"  -  {r.Detail}"));
        return "Reasons: " + string.Join("; ", parts) + ".";
    }
}
