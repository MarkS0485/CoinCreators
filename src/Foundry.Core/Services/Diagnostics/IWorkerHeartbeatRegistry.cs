using Forge.Protocol;

namespace Foundry.Core.Services.Diagnostics;

/// <summary>
/// A live, in-memory registry of worker heartbeats. Each long-running hosted service calls <see cref="Beat"/>
/// once per loop iteration (and <see cref="Error"/> from its catch blocks); the connected build agents and the
/// local build box also report here (with live host metrics) on each WSS keepalive. The admin "Worker health"
/// board reads this to show, at a glance, which workers are ticking, what they last did, their CPU/RAM/disk/net,
/// and whether any are stale or have recently errored. Deliberately cheap: a couple of dictionary writes per cycle, no DB.
/// </summary>
public interface IWorkerHeartbeatRegistry
{
    /// <summary>
    /// Record a heartbeat for <paramref name="name"/>: stamp the tick time, set the last status line
    /// (e.g. <c>"idle"</c> or <c>"working: req-42"</c>) and bump the tick count. Optionally tag the worker's
    /// <paramref name="category"/> (e.g. "Build agent") and attach a live host-<paramref name="metrics"/> sample.
    /// A null category/metrics leaves any previously-reported value intact. Cheap; safe to call hot.
    /// </summary>
    void Beat(string name, string status, string? category = null, HostMetricsSample? metrics = null);

    /// <summary>
    /// Record that <paramref name="name"/> hit an error: stamp the error time and message, leaving the last
    /// good status/tick intact so the board shows both the last activity AND the last failure.
    /// </summary>
    void Error(string name, string message);

    /// <summary>An immutable snapshot of every known worker's current status, for the admin board.</summary>
    IReadOnlyCollection<WorkerStatus> Snapshot();
}

/// <summary>
/// The current health of one background worker. A mutable holder kept in the registry's dictionary; the
/// board reads a copied snapshot so a concurrent <see cref="IWorkerHeartbeatRegistry.Beat"/> never tears a read.
/// </summary>
public sealed class WorkerStatus
{
    /// <summary>The worker's stable display name (e.g. <c>"BuildWorker"</c>).</summary>
    public required string Name { get; init; }

    /// <summary>Optional grouping label (e.g. <c>"Background"</c>, <c>"Build agent"</c>, <c>"Build box"</c>), or null.</summary>
    public string? Category { get; set; }

    /// <summary>The worker's last reported host telemetry, or null for workers that don't report metrics.</summary>
    public HostMetricsSample? Metrics { get; set; }

    /// <summary>When the worker last ticked (UTC), or null if it has only ever errored.</summary>
    public DateTime? LastTickUtc { get; set; }

    /// <summary>The last status line the worker reported (e.g. <c>"idle"</c> / <c>"working: <detail>"</c>).</summary>
    public string? LastStatus { get; set; }

    /// <summary>The last error message the worker reported, or null if it has never errored.</summary>
    public string? LastError { get; set; }

    /// <summary>When the last error was reported (UTC), or null.</summary>
    public DateTime? LastErrorUtc { get; set; }

    /// <summary>How many heartbeats the worker has reported since the process started.</summary>
    public long TickCount { get; set; }
}
