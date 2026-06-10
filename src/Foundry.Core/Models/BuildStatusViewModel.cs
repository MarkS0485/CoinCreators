namespace Foundry.Core.Models;

/// <summary>
/// Customer-facing view of one of their own builds: friendly status, attempt history, the
/// SANITISED build log, and the latest downloadable artifact. Owner-gated by the controller —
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
    int? ArtifactId,
    string? ArtifactFileName,
    long? ArtifactSizeBytes,
    DateTime? ArtifactExpiresUtc);

/// <summary>One past attempt as shown to the customer (no logs/errors verbatim — just the outcome line).</summary>
public sealed record BuildAttemptSummary(
    int Attempt,
    CoinRequestStatus Outcome,
    DateTime? FinishedUtc);
