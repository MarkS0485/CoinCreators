using Foundry.Core.Models;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>
/// Operator detail view of a single build: the latest-run snapshot (status, timings, log, error),
/// the per-attempt history timeline, and the latest downloadable artifact. The latest log is the
/// request snapshot (<c>CoinRequest.BuildLog</c>); each <see cref="BuildAttemptRow"/> carries that
/// attempt's own log + error for the collapsible timeline.
/// </summary>
public sealed record BuildDetailViewModel(
    int Id,
    string Name,
    string Ticker,
    CoinTier Tier,
    CoinRequestStatus Status,
    DateTime CreatedUtc,
    int Attempts,
    DateTime? StartedUtc,
    DateTime? FinishedUtc,
    string? LatestLog,
    string? LastBuildError,
    IReadOnlyList<BuildAttemptRow> History,
    int? ArtifactId,
    string? ArtifactFileName,
    long? ArtifactSizeBytes);

/// <summary>One historical build attempt, as shown in the operator timeline (full, unsanitised log).</summary>
public sealed record BuildAttemptRow(
    int RunId,
    int Attempt,
    CoinRequestStatus Outcome,
    DateTime StartedUtc,
    DateTime? FinishedUtc,
    int? ServerId,
    string? ServerName,
    string? Log,
    string? Error);
