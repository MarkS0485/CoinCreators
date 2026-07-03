namespace Foundry.Core.Services.Update;

/// <summary>
/// Bound from the <c>CoinUpdate</c> config section. Configures the scheduled "continuous update"
/// worker (task #35) that rebuilds each paid maintenance-plan coin against newer upstream on its
/// plan cadence (monthly / weekly / daily), like clockwork.
///
/// DISABLED BY DEFAULT (<see cref="Enabled"/> = false) until remote Forge build agents are wired up:
/// when off, the worker logs once and idles. Even when on it degrades gracefully  -  if no agent is
/// connected the dispatcher returns a Failed outcome, which is recorded and retried later (nothing is
/// charged or penalised).
/// </summary>
public sealed class CoinUpdateOptions
{
    public const string SectionName = "CoinUpdate";

    /// <summary>
    /// Master switch. Default <c>false</c>  -  the scheduler stays inert (logs once, no scans) until an
    /// operator turns it on AND a Forge agent is available to receive Update jobs.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>How often (seconds) the worker scans for due updates. Default 300 s (every few minutes).</summary>
    public int ScanIntervalSeconds { get; set; } = 300;

    /// <summary>
    /// How long (minutes) an in-flight update claim may sit before it is considered crashed and
    /// reclaimable by another scan. Default 60  -  an update dispatch is bounded by the agent timeout.
    /// </summary>
    public int ClaimTimeoutMinutes { get; set; } = 60;

    /// <summary>
    /// When the engine reports <c>blocked-on-upstream</c> (an anchor moved/removed), retry after this
    /// many days rather than advancing a full cadence. Default 1  -  try again tomorrow; never penalise.
    /// </summary>
    public int BlockedRetryDays { get; set; } = 1;

    /// <summary>
    /// When an update <c>failed</c> (recipe/validation/transport/no-agent), retry after this many hours.
    /// The schedule is NOT advanced to a clean state on failure  -  a failed update must never burn a slot.
    /// Default 6 hours.
    /// </summary>
    public int FailedRetryHours { get; set; } = 6;

    /// <summary>
    /// How long (seconds) to allow a single dispatched Update job to run before cancelling it. Default
    /// 1800 s (30 min)  -  re-deriving + compiling a coin on the agent is heavy but bounded.
    /// </summary>
    public int JobTimeoutSeconds { get; set; } = 1800;
}
