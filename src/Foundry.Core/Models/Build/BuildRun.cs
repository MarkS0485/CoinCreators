namespace Foundry.Core.Models.Build;

/// <summary>
/// One terminal build attempt for a <see cref="CoinRequest"/>  -  a permanent, per-attempt
/// record written by the <c>BuildWorker</c> whenever a build reaches a terminal state
/// (Ready or Failed), including the stuck-build reclaim/park-as-failed path.
///
/// This is ADDITIVE history: the latest-run snapshot still lives on the request itself
/// (<see cref="CoinRequest.BuildLog"/> / <see cref="CoinRequest.LastBuildError"/> /
/// <see cref="CoinRequest.BuildStartedUtc"/> / <see cref="CoinRequest.BuildFinishedUtc"/>),
/// so existing pages keep working unchanged. Each row captures that one attempt's outcome,
/// timings, log and error so admins and customers can see the full timeline of attempts.
/// </summary>
public class BuildRun
{
    public int Id { get; set; }

    /// <summary>The owning request (FK, cascade-deleted with the request).</summary>
    public int CoinRequestId { get; set; }

    /// <summary>The attempt number this run represents (= <see cref="CoinRequest.BuildAttempts"/> at the time).</summary>
    public int Attempt { get; set; }

    /// <summary>The terminal outcome of this attempt: <see cref="CoinRequestStatus.Ready"/> or <see cref="CoinRequestStatus.Failed"/>.</summary>
    public CoinRequestStatus Outcome { get; set; }

    /// <summary>When this attempt started building.</summary>
    public DateTime StartedUtc { get; set; }

    /// <summary>When this attempt finished (terminal).</summary>
    public DateTime? FinishedUtc { get; set; }

    /// <summary>The full step-by-step log of this attempt (same truncation rule as the request snapshot).</summary>
    public string? Log { get; set; }

    /// <summary>The error that ended this attempt, if it failed.</summary>
    public string? Error { get; set; }

    // ---- Server assignment (wired by a later stage; null for now) ----

    /// <summary>The id of the build server this attempt ran on, once servers are wired (null for now).</summary>
    public int? AssignedServerId { get; set; }

    /// <summary>The display name of the build server this attempt ran on, once servers are wired (null for now).</summary>
    public string? ServerName { get; set; }
}
