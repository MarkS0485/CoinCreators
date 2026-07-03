using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build.Cloud;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Services.Build;

/// <summary>
/// CRUD + agent-upsert helpers for the <see cref="RemoteServer"/> (build box) table. The Internal row
/// (the in-app library) is non-deletable and capacity-locked at 1; every helper enforces that. Forge
/// agent connect/disconnect flows through <see cref="UpsertFromAgentAsync"/> / <see cref="MarkOfflineAsync"/>.
///
/// All <see cref="RemoteServer.InFlight"/> mutations go through the guarded compare-and-set helpers
/// (<see cref="TryIncrementInFlightAsync"/> / <see cref="DecrementInFlightAsync"/>) so two scheduler
/// cycles can never oversubscribe a box; this service never does a read-modify-write of InFlight.
/// </summary>
public sealed class RemoteServerService(
    AppDbContext db,
    ICostLedger costLedger,
    TimeProvider clock,
    NotificationDispatcher notifications,
    ILogger<RemoteServerService> logger)
{
    /// <summary>The stable name of the seeded Internal row (the in-app library).</summary>
    public const string InternalServerName = "in-app library";

    // ---- Reads ----

    public Task<List<RemoteServer>> ListAsync(CancellationToken ct = default)
        => db.RemoteServers
            .OrderByDescending(s => s.Kind == RemoteServerKind.Internal)
            .ThenBy(s => s.Name)
            .ToListAsync(ct);

    public Task<RemoteServer?> GetAsync(int id, CancellationToken ct = default)
        => db.RemoteServers.FirstOrDefaultAsync(s => s.Id == id, ct);

    public Task<RemoteServer?> GetInternalAsync(CancellationToken ct = default)
        => db.RemoteServers.FirstOrDefaultAsync(s => s.Kind == RemoteServerKind.Internal, ct);

    // ---- CRUD ----

    /// <summary>Create a new Remote build box. (Internal rows are only ever created by the seeder.)</summary>
    public async Task<RemoteServer> CreateRemoteAsync(
        string name, string? agentId, string? endpoint, int cores, int ramGb,
        string allowedVerbsCsv, string allowedBasesCsv, bool enabled, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var server = new RemoteServer
        {
            Name = name.Trim(),
            Kind = RemoteServerKind.Remote,
            AgentId = string.IsNullOrWhiteSpace(agentId) ? null : agentId.Trim(),
            Endpoint = string.IsNullOrWhiteSpace(endpoint) ? null : endpoint.Trim(),
            Cores = Math.Max(0, cores),
            RamGb = Math.Max(0, ramGb),
            AllowedVerbsCsv = (allowedVerbsCsv ?? string.Empty).Trim(),
            AllowedBasesCsv = (allowedBasesCsv ?? string.Empty).Trim(),
            Enabled = enabled,
            Status = RemoteServerStatus.Offline,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        db.RemoteServers.Add(server);
        await db.SaveChangesAsync(ct);
        return server;
    }

    /// <summary>
    /// Edit an existing server. The Internal row only accepts a label (Name) change + Enabled; its
    /// kind/capacity/agent fields are left untouched so capacity stays locked at 1.
    /// </summary>
    public async Task<bool> UpdateAsync(
        int id, string name, string? endpoint, int cores, int ramGb,
        string allowedVerbsCsv, string allowedBasesCsv, bool enabled, CancellationToken ct = default)
    {
        var server = await db.RemoteServers.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (server is null)
        {
            return false;
        }

        server.Name = name.Trim();
        server.Enabled = enabled;

        if (server.Kind != RemoteServerKind.Internal)
        {
            server.Endpoint = string.IsNullOrWhiteSpace(endpoint) ? null : endpoint.Trim();
            server.Cores = Math.Max(0, cores);
            server.RamGb = Math.Max(0, ramGb);
            server.AllowedVerbsCsv = (allowedVerbsCsv ?? string.Empty).Trim();
            server.AllowedBasesCsv = (allowedBasesCsv ?? string.Empty).Trim();
        }

        server.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Enable/disable a server (a disabled box is never assigned new work).</summary>
    public async Task<bool> SetEnabledAsync(int id, bool enabled, CancellationToken ct = default)
    {
        var server = await db.RemoteServers.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (server is null)
        {
            return false;
        }
        server.Enabled = enabled;
        server.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Delete a Remote server. The Internal row can never be deleted (returns false).</summary>
    public async Task<bool> DeleteAsync(int id, CancellationToken ct = default)
    {
        var server = await db.RemoteServers.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (server is null || server.Kind == RemoteServerKind.Internal)
        {
            return false;
        }
        db.RemoteServers.Remove(server);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // ---- Cloud build-farm upsert (called by the orchestrator when it provisions an on-demand box) ----

    /// <summary>
    /// Create or update the <see cref="RemoteServer"/> row for an on-demand cloud build box the orchestrator
    /// just provisioned. Keyed by <paramref name="agentId"/> (the same id the box presents on its Forge
    /// Hello), so a later Hello upsert reconciles onto this same row. Records the cloud fields
    /// (<see cref="RemoteServer.CloudBoxId"/> / <see cref="RemoteServer.Tier"/> /
    /// <see cref="RemoteServer.FlavorName"/> / <see cref="RemoteServer.Region"/> /
    /// <see cref="RemoteServer.CloudProvisionedUtc"/>) and the candidate's hardware; the row starts Offline
    /// (the box has not yet dialled in) and Enabled so it is usable the moment its Hello lands.
    ///
    /// COST CHOKE POINT: this is where EVERY provisioned box becomes a tracked operating cost  -  it OPENS a
    /// <see cref="ICostLedger"/> line for the box (idempotent on the box id). The ledger call is BEST-EFFORT:
    /// a failure is logged and swallowed so it can never break provisioning. <paramref name="flavorName"/> /
    /// <paramref name="region"/> / <paramref name="jobClass"/> / <paramref name="hourlyRate"/> /
    /// <paramref name="isCpuOnly"/> are threaded through from the allocator's chosen candidate; pass the
    /// defaults (null / Testing / 0) for a non-cloud or unknown-cost upsert and the line still opens at $0.
    /// </summary>
    public async Task<RemoteServer> UpsertCloudBoxAsync(
        string agentId, string cloudBoxId, string tier, int cores, int ramGb,
        DateTime provisionedUtc, CancellationToken ct = default,
        string? flavorName = null, string? region = null,
        BuildJobClass jobClass = BuildJobClass.Testing, decimal hourlyRate = 0m, bool isCpuOnly = false,
        bool isSpot = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);

        var now = DateTime.UtcNow;
        var server = await db.RemoteServers.FirstOrDefaultAsync(s => s.AgentId == agentId, ct);
        var isNewBox = server is null;
        if (server is null)
        {
            server = new RemoteServer
            {
                Name = agentId.Trim(),
                Kind = RemoteServerKind.Remote,
                AgentId = agentId.Trim(),
                Enabled = true,
                Status = RemoteServerStatus.Offline,
                CreatedUtc = now,
            };
            db.RemoteServers.Add(server);
        }

        server.Cores = Math.Max(0, cores);
        server.RamGb = Math.Max(0, ramGb);
        server.CloudBoxId = string.IsNullOrWhiteSpace(cloudBoxId) ? null : cloudBoxId.Trim();
        server.Tier = string.IsNullOrWhiteSpace(tier) ? null : tier.Trim();
        server.FlavorName = string.IsNullOrWhiteSpace(flavorName) ? null : flavorName.Trim();
        server.Region = string.IsNullOrWhiteSpace(region) ? null : region.Trim();
        server.IsSpot = isSpot;
        server.CloudProvisionedUtc = provisionedUtc;
        server.UpdatedUtc = now;

        await db.SaveChangesAsync(ct);

        if (isNewBox)
            notifications.EnqueueSlack(SlackChannelKind.Systems,
                $":rocket: Build box provisioned: `{server.Name}` (tier={server.Tier ?? "?"}, {server.Cores} cores/{server.RamGb}GB" +
                $"{(string.IsNullOrWhiteSpace(server.Region) ? "" : $", {server.Region}")}).");

        // COST LEDGER (best-effort): open a line for this box so it is tracked as an operating cost. A ledger
        // failure must NEVER break provisioning, so it is guarded and swallowed.
        if (!string.IsNullOrWhiteSpace(server.CloudBoxId))
        {
            try
            {
                await costLedger.OpenAsync(
                    server.CloudBoxId, server.AgentId, server.Tier, server.FlavorName, server.Region,
                    jobClass, hourlyRate, isCpuOnly, provisionedUtc, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Cost ledger open failed for box {BoxId}; provisioning continues.", server.CloudBoxId);
            }
        }

        return server;
    }

    /// <summary>Find the on-demand cloud box row by the provider box id, or null. Read-only.</summary>
    public Task<RemoteServer?> GetByCloudBoxIdAsync(string cloudBoxId, CancellationToken ct = default)
        => string.IsNullOrWhiteSpace(cloudBoxId)
            ? Task.FromResult<RemoteServer?>(null)
            : db.RemoteServers.FirstOrDefaultAsync(s => s.CloudBoxId == cloudBoxId.Trim(), ct);

    /// <summary>
    /// Mark an on-demand cloud box's row terminated: disable it (so the scheduler assigns no new work) and
    /// flip it Offline. Called by the operator terminate action AFTER the provider delete + secret invalidate,
    /// by the FleetReaper, and by the scaler  -  i.e. EVERY teardown path. Returns false when no row carries
    /// <paramref name="cloudBoxId"/>.
    ///
    /// COST CHOKE POINT: this is where a box stops billing  -  it CLOSES the box's <see cref="ICostLedger"/> line
    /// (computing rate x hours). The ledger close is BEST-EFFORT (guarded + swallowed) and IDEMPOTENT, and runs
    /// even when no row matched (the reaper can close a leaked box that never got a row), so a torn-down box's
    /// cost is always finalised regardless of which path tore it down.
    /// </summary>
    public async Task<bool> MarkCloudBoxTerminatedAsync(string cloudBoxId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cloudBoxId))
        {
            return false;
        }
        cloudBoxId = cloudBoxId.Trim();

        var now = clock.GetUtcNow().UtcDateTime;
        var affected = await db.RemoteServers
            .Where(s => s.CloudBoxId == cloudBoxId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Enabled, false)
                .SetProperty(x => x.Status, RemoteServerStatus.Offline)
                .SetProperty(x => x.UpdatedUtc, now), ct);

        // COST LEDGER (best-effort + idempotent): close the box's open cost line. Runs regardless of whether a
        // row matched, so a leaked/orphan box the reaper kills is still finalised. A failure never blocks teardown.
        try
        {
            await costLedger.CloseAsync(cloudBoxId, now, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cost ledger close failed for box {BoxId}; teardown continues.", cloudBoxId);
        }

        if (affected > 0)
            notifications.EnqueueSlack(SlackChannelKind.Systems, $":wastebasket: Build box torn down: `{cloudBoxId}`.");

        return affected > 0;
    }

    // ---- Forge agent upsert (called from the Hello handler, fully under #if FORGE_LIB) ----

    /// <summary>
    /// Create or update the <see cref="RemoteServer"/> row for a connected Forge agent. Verbs/bases are
    /// taken from the agent's declaration; <paramref name="cores"/>/<paramref name="ramGb"/> are optional
    /// (forward-compatible)  -  when absent the admin-entered hardware values are kept. Marks the row Online
    /// and stamps the heartbeat. New agent rows are created Enabled so a freshly connected, configured
    /// agent is usable without a manual step.
    /// </summary>
    public async Task UpsertFromAgentAsync(
        string agentId, IEnumerable<string> verbs, IEnumerable<string> bases,
        int? cores, int? ramGb, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return;
        }

        var now = DateTime.UtcNow;
        var verbsCsv = string.Join(",", verbs?.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()) ?? []);
        var basesCsv = string.Join(",", bases?.Where(b => !string.IsNullOrWhiteSpace(b)).Select(b => b.Trim()) ?? []);

        var server = await db.RemoteServers.FirstOrDefaultAsync(s => s.AgentId == agentId, ct);
        if (server is null)
        {
            server = new RemoteServer
            {
                Name = agentId.Trim(),
                Kind = RemoteServerKind.Remote,
                AgentId = agentId.Trim(),
                Enabled = true,
                CreatedUtc = now,
            };
            db.RemoteServers.Add(server);
        }

        server.AllowedVerbsCsv = verbsCsv;
        server.AllowedBasesCsv = basesCsv;
        if (cores is { } c)
        {
            server.Cores = Math.Max(0, c);
        }
        if (ramGb is { } r)
        {
            server.RamGb = Math.Max(0, r);
        }

        // Capture the link transition BEFORE flipping Online so we Slack a genuine (re)connect once,
        // not on every heartbeat re-upsert. A brand-new row (default status) is treated as not-online.
        var wasOnline = server.Status == RemoteServerStatus.Online;

        server.Status = RemoteServerStatus.Online;
        server.LastHeartbeatUtc = now;
        server.UpdatedUtc = now;

        await db.SaveChangesAsync(ct);

        // Surface the link to ops (mirrors the cloud-box "provisioned" signal above). Only on a real
        // Offline->Online transition so steady-state heartbeats don't spam #systems-monitor.
        if (!wasOnline)
            notifications.EnqueueSlack(SlackChannelKind.Systems,
                $":satellite: Build server linked: `{server.Name}` (online, {server.Cores} cores/{server.RamGb}GB).");
    }

    /// <summary>Mark a connected agent's row Offline on disconnect (stamps the last heartbeat).</summary>
    public async Task MarkOfflineAsync(string agentId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return;
        }
        var now = DateTime.UtcNow;

        // Was it Online before this disconnect? (read first so we only Slack a real Online->Offline flip).
        var wasOnline = await db.RemoteServers
            .Where(s => s.AgentId == agentId && s.Status == RemoteServerStatus.Online)
            .AnyAsync(ct);

        var affected = await db.RemoteServers
            .Where(s => s.AgentId == agentId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, RemoteServerStatus.Offline)
                .SetProperty(x => x.LastHeartbeatUtc, now)
                .SetProperty(x => x.UpdatedUtc, now), ct);

        if (wasOnline && affected > 0)
            notifications.EnqueueSlack(SlackChannelKind.Systems,
                $":electric_plug: Build server unlinked: `{agentId}` (offline).");
    }

    // ---- Guarded InFlight compare-and-set (no oversubscription) ----

    /// <summary>
    /// Atomically claim one slot on a server: increments <see cref="RemoteServer.InFlight"/> ONLY while
    /// it is below <paramref name="capacity"/> (the concrete capacity the caller computed in C#, since the
    /// computed property can't be translated to SQL). Returns true iff a slot was claimed. Two concurrent
    /// callers can never push InFlight past capacity because the guard is in the UPDATE's WHERE clause.
    /// </summary>
    public async Task<bool> TryIncrementInFlightAsync(int serverId, int capacity, CancellationToken ct = default)
    {
        if (capacity <= 0)
        {
            return false;
        }
        var affected = await db.RemoteServers
            .Where(s => s.Id == serverId && s.InFlight < capacity)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.InFlight, x => x.InFlight + 1), ct);
        return affected > 0;
    }

    /// <summary>
    /// Atomically release one slot on a server: decrements <see cref="RemoteServer.InFlight"/> only while
    /// it is &gt; 0 (so it can never go negative under double-decrement / drift).
    /// </summary>
    public async Task DecrementInFlightAsync(int serverId, CancellationToken ct = default)
    {
        await db.RemoteServers
            .Where(s => s.Id == serverId && s.InFlight > 0)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.InFlight, x => x.InFlight - 1), ct);
    }

    /// <summary>Set a server's InFlight to an exact reconciled value (healing drift after a crash).</summary>
    public async Task SetInFlightAsync(int serverId, int value, CancellationToken ct = default)
    {
        var v = Math.Max(0, value);
        await db.RemoteServers
            .Where(s => s.Id == serverId && s.InFlight != v)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.InFlight, v), ct);
    }
}
