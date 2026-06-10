using System.ComponentModel.DataAnnotations;

namespace Foundry.Core.Models.Build;

/// <summary>
/// The kind of opportunistic, best-effort maintenance work the <c>BackfillScheduler</c> runs on a paid
/// cloud box's already-paid-for idle time. Stored as a string for readable rows. New kinds are added here
/// and given an <c>IBackfillExecutor</c>; an unregistered kind is handled by the NoOp stub (logged + completed).
/// </summary>
public enum BackfillKind
{
    /// <summary>Ensure all base trees are on the portal's disk, then (re)publish the base bundle tarball
    /// to the artifacts directory so a freshly-provisioned box can fetch a ready-made bundle. REAL.</summary>
    BaseBundlePublish,

    /// <summary>Refresh (git pull) the on-disk base trees to newer upstream. STUB (not yet implemented).</summary>
    BaseTreeRefresh,

    /// <summary>Run a smoke matrix of representative recipes to catch regressions early. STUB.</summary>
    SmokeMatrix,

    /// <summary>Speculatively pre-build popular recipes so a later real order is faster. STUB.</summary>
    SpeculativePrebuild,
}

/// <summary>The lifecycle state of a <see cref="BackfillTask"/>. Stored as a string.</summary>
public enum BackfillStatus
{
    /// <summary>Waiting to be claimed by an idle paid box's backfill slot.</summary>
    Queued,

    /// <summary>Claimed under a lease and currently executing (or interrupted mid-flight, resumable).</summary>
    Running,

    /// <summary>Finished successfully.</summary>
    Completed,

    /// <summary>Exhausted its attempts (or otherwise unrecoverable) and parked.</summary>
    Failed,
}

/// <summary>
/// One unit of opportunistic BACKFILL maintenance work. The <c>BackfillScheduler</c> claims these under a
/// short lease and runs them ONLY on a paid cloud box's idle, already-paid-for window — they are pure
/// best-effort and are PREEMPTED the moment any real (paid) build demand appears. A task is RESUMABLE:
/// an interrupted run leaves <see cref="Status"/>=<see cref="BackfillStatus.Running"/> with an updated
/// <see cref="CheckpointJson"/> and a released lease, so the next idle window can pick it up where it left off.
/// </summary>
public class BackfillTask
{
    public int Id { get; set; }

    /// <summary>What kind of maintenance work this is (selects the executor).</summary>
    public BackfillKind Kind { get; set; }

    /// <summary>Free-form JSON payload the executor interprets (e.g. which recipe to pre-build). Nullable.</summary>
    public string? Payload { get; set; }

    public BackfillStatus Status { get; set; } = BackfillStatus.Queued;

    /// <summary>How many times execution has been attempted (incremented on each failure).</summary>
    public int Attempts { get; set; }

    /// <summary>Attempt ceiling before the task is parked <see cref="BackfillStatus.Failed"/>. Default 3.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>
    /// Executor-owned resume checkpoint (JSON), or null. Carried forward across interrupted runs so a
    /// cancelled job continues from where it stopped rather than restarting.
    /// </summary>
    public string? CheckpointJson { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// The cloud box (agent id) whose idle window currently holds the lease on this task, or null when
    /// unclaimed. Released back to null when the lease lapses or the box tears down.
    /// </summary>
    [StringLength(120)]
    public string? ClaimedByAgentId { get; set; }

    /// <summary>When the current lease expires; null when unclaimed. A lapsed lease is reclaimable.</summary>
    public DateTime? LeaseUntilUtc { get; set; }
}
