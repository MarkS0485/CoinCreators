using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Foundry.Core.Models.Build;

/// <summary>
/// The kind of build box a <see cref="RemoteServer"/> row represents.
/// </summary>
public enum RemoteServerKind
{
    /// <summary>
    /// The in-app library that runs builds IN-PROCESS via the <c>BuildWorker</c>. Exactly one such row
    /// exists (seeded at startup), it is non-deletable, and its capacity is fixed at 1.
    /// </summary>
    Internal,

    /// <summary>
    /// A remote Forge build agent the portal dispatches jobs to over the command channel
    /// (only meaningful under <c>FORGE_LIB</c>). Its capacity is sized from its hardware.
    /// </summary>
    Remote,
}

/// <summary>
/// Liveness of a build box. Drives the admin colour (Online=green, Offline=gray, Draining=yellow).
/// </summary>
public enum RemoteServerStatus
{
    /// <summary>Not currently connected / available.</summary>
    Offline,

    /// <summary>Connected and accepting work.</summary>
    Online,

    /// <summary>Connected but winding down  -  no NEW assignments, existing in-flight work finishes.</summary>
    Draining,
}

/// <summary>
/// A build box the <c>BuildScheduler</c> can assign coin builds to: the in-app library
/// (<see cref="RemoteServerKind.Internal"/>, capacity fixed 1) or a remote Forge agent
/// (<see cref="RemoteServerKind.Remote"/>, capacity sized by hardware). The website is the orchestrator;
/// this table is the additive assignment layer. The <c>BuildWorker</c> remains the sole owner of
/// EXECUTING internal builds  -  assignment never executes a build itself.
/// </summary>
public class RemoteServer
{
    public int Id { get; set; }

    /// <summary>Operator-facing label; unique across all servers.</summary>
    [Required]
    [StringLength(120)]
    public string Name { get; set; } = string.Empty;

    public RemoteServerKind Kind { get; set; } = RemoteServerKind.Remote;

    /// <summary>The Forge agent id (Hello frame) this row tracks. Null for the Internal row.</summary>
    [StringLength(120)]
    public string? AgentId { get; set; }

    /// <summary>Informational endpoint/host of the agent (display only  -  the agent dials out).</summary>
    [StringLength(256)]
    public string? Endpoint { get; set; }

    /// <summary>Hardware cores reported/entered for this box (sizes remote capacity).</summary>
    public int Cores { get; set; }

    /// <summary>Hardware RAM in GB reported/entered for this box (sizes remote capacity  -  see <see cref="CapacityFor"/>).</summary>
    public int RamGb { get; set; }

    /// <summary>Operator master switch: a disabled server is never assigned work.</summary>
    public bool Enabled { get; set; } = true;

    public RemoteServerStatus Status { get; set; } = RemoteServerStatus.Offline;

    /// <summary>When the agent last reported in (Hello / status frame). Null for an Internal row.</summary>
    public DateTime? LastHeartbeatUtc { get; set; }

    /// <summary>
    /// Comma-separated Forge verbs this server may run (e.g. <c>Build,Update</c>). Empty/blank on an
    /// Internal row means "all verbs"; on a Remote row an empty list permits nothing.
    /// </summary>
    [StringLength(400)]
    public string AllowedVerbsCsv { get; set; } = string.Empty;

    /// <summary>
    /// Comma-separated base ids this server may build (e.g. <c>Bitcoin,Litecoin</c>), or a single
    /// <c>*</c> for any base. Empty/blank on an Internal row means "all bases".
    /// </summary>
    [StringLength(2000)]
    public string AllowedBasesCsv { get; set; } = string.Empty;

    /// <summary>
    /// Live count of builds currently assigned to this server and not yet terminal. Mutated only via a
    /// guarded compare-and-set (no read-modify-write) and periodically reconciled from the database.
    /// </summary>
    public int InFlight { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    // ---- Cloud build-farm (on-demand Hyperstack box)  -  all null on a static/admin-entered or Internal row ----

    /// <summary>
    /// The cloud provider's box id (Hyperstack virtual-machine id) for an on-demand build box, or null
    /// for the Internal row and statically-configured agents. Set when the orchestrator provisions a box.
    /// </summary>
    [StringLength(120)]
    public string? CloudBoxId { get; set; }

    /// <summary>
    /// The capacity tier this box was provisioned at (<c>small</c>/<c>medium</c>/<c>large</c>), or null
    /// when the box is not cloud-provisioned. Informational; <see cref="Capacity"/> stays hardware-derived.
    /// </summary>
    [StringLength(32)]
    public string? Tier { get; set; }

    /// <summary>When the cloud box was provisioned (drives the 60-minute minimum-lifetime floor), or null.</summary>
    public DateTime? CloudProvisionedUtc { get; set; }

    /// <summary>
    /// The ACTUAL provider flavour the box was provisioned as (e.g. <c>n3-RTX-A4000x1</c>), or null for a
    /// non-cloud row. Recorded alongside the tier so the cost ledger attributes the real, chosen flavour
    /// (the tier resolves to a candidate CHAIN  -  this pins which one actually launched).
    /// </summary>
    [StringLength(120)]
    public string? FlavorName { get; set; }

    /// <summary>The region the cloud box landed in (e.g. <c>NORWAY-1</c> / <c>CANADA-1</c>), or null.</summary>
    [StringLength(64)]
    public string? Region { get; set; }

    /// <summary>
    /// True when this cloud box was provisioned on a SPOT (reclaimable) flavour  -  the provider may reclaim it
    /// WITHOUT notice. Lets the reaper treat a vanished spot box as an EXPECTED reclamation (INFO, not an alarm)
    /// rather than an out-of-band deletion. Defaults false; only set on a spot cloud box.
    /// </summary>
    public bool IsSpot { get; set; }

    // ---- Capacity sizing ----

    /// <summary>Default cores reserved per remote build slot (see <c>BuildEngine:CoresPerSlot</c>).</summary>
    public const int DefaultCoresPerSlot = 8;

    /// <summary>Default RAM (GB) reserved per remote build slot (see <c>BuildEngine:RamGbPerSlot</c>).</summary>
    public const int DefaultRamGbPerSlot = 8;

    /// <summary>
    /// Concurrent build slots for <paramref name="s"/> under a given per-slot sizing policy. Internal is
    /// always 1. A Remote box reserves <paramref name="coresPerSlot"/> cores + <paramref name="ramGbPerSlot"/>
    /// GB per slot, so capacity is <c>floor(min(cores/coresPerSlot, ram/ramGbPerSlot))</c> (never negative).
    /// 8c/8GB is a soft target chosen to create a little contention for throughput  -  builds don't pin all
    /// 8 cores the whole time, so overlapping ~N of them keeps a big box busy. This is the authoritative
    /// formula the <c>BuildScheduler</c> guards assignment with; it reads the configured per-slot values.
    /// </summary>
    public static int CapacityFor(RemoteServer s, int coresPerSlot, int ramGbPerSlot)
    {
        if (s.Kind == RemoteServerKind.Internal)
        {
            return 1;
        }
        var perCore = Math.Max(1, coresPerSlot);
        var perRam = Math.Max(1, ramGbPerSlot);
        return Math.Max(0, Math.Min(s.Cores / perCore, s.RamGb / perRam));
    }

    // ---- Computed (not mapped) ----

    /// <summary>
    /// Concurrent build slots at the DEFAULT 8c/8GB-per-slot policy. Used by display/telemetry; the
    /// <c>BuildScheduler</c> uses <see cref="CapacityFor"/> with the configured values to guard assignment.
    /// </summary>
    [NotMapped]
    public int Capacity => CapacityFor(this, DefaultCoresPerSlot, DefaultRamGbPerSlot);

    /// <summary>Free assignment slots right now (never negative).</summary>
    [NotMapped]
    public int FreeSlots => Math.Max(0, Capacity - InFlight);
}
