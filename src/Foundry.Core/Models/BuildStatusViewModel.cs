namespace Foundry.Core.Models;

/// <summary>
/// Customer-facing view of one of their own builds: friendly status, attempt history, the
/// SANITISED build log, and ALL downloadable artifacts. Owner-gated by the controller  -
/// the log here is the cleaned projection (see <see cref="Foundry.Core.Services.Build.BuildLogSanitizer"/>),
/// never the operator-internal verbatim text.
/// </summary>
public sealed record BuildStatusViewModel(
    int Id,
    string Name,
    string Ticker,
    CoinTier Tier,
    CoinRequestStatus Status,
    DateTime CreatedUtc,
    DateTime? StartedUtc,
    DateTime? FinishedUtc,
    int Attempts,
    string? SanitisedLog,
    bool RetryAllowedFree,
    IReadOnlyList<BuildAttemptSummary> History,
    IReadOnlyList<BuildArtifactRow> Artifacts,
    string? RepoUrl,
    bool RepoAccessGranted);

/// <summary>
/// One downloadable build artifact as shown to the customer on the build-status page. Mirrors the
/// live <c>BuildArtifact</c> fields the Coins/Index download dropdown uses, so both pages can render
/// the same per-artifact list and "Download all" entry.
/// </summary>
public sealed record BuildArtifactRow(
    int Id,
    string FileName,
    long SizeBytes,
    DateTime? ExpiresUtc);

/// <summary>One past attempt as shown to the customer (no logs/errors verbatim  -  just the outcome line).</summary>
public sealed record BuildAttemptSummary(
    int Attempt,
    CoinRequestStatus Outcome,
    DateTime? FinishedUtc);
