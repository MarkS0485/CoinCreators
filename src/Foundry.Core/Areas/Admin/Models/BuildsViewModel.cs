using Foundry.Core.Models;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>
/// Operator view of the in-app build engine: the live queue (Queued/Building) and recently
/// finished jobs (Ready/Failed) with attempts and timings, plus a per-base source-tree status panel.
/// </summary>
public sealed class BuildsViewModel
{
    public bool EngineAvailable { get; set; }

    public IReadOnlyList<BuildRow> Active { get; set; } = [];
    public IReadOnlyList<BuildRow> Recent { get; set; } = [];
    public IReadOnlyList<BaseTreeStatus> BaseTrees { get; set; } = [];

    public string WorkDir { get; set; } = string.Empty;
    public bool AutoClone { get; set; }
    public int MaxConcurrent { get; set; }
    public int PollIntervalSeconds { get; set; }

    // ---- Forge command channel (WebSocket + HMAC transport to remote build agents) ----
    /// <summary>True when the command channel is compiled in AND at least one agent is configured.</summary>
    public bool ForgeChannelEnabled { get; set; }

    /// <summary>Connected (and recently-connected) Forge build agents — read-only, no secrets.</summary>
    public IReadOnlyList<ForgeAgentRow> ForgeAgents { get; set; } = [];
}

/// <summary>A connected Forge build agent as shown to the operator (no secret material).</summary>
public sealed record ForgeAgentRow(
    string AgentId,
    IReadOnlyList<string> Verbs,
    DateTime ConnectedUtc,
    DateTime LastSeenUtc,
    bool Connected);

/// <summary>One build job as shown to the operator.</summary>
public sealed record BuildRow(
    int Id,
    string Name,
    string Ticker,
    CoinTier Tier,
    CoinRequestStatus Status,
    DateTime CreatedUtc,
    int Attempts,
    DateTime? StartedUtc,
    DateTime? FinishedUtc,
    int? ArtifactId,
    string? ArtifactFileName,
    long? ArtifactSizeBytes,
    string? LastBuildError,
    string? BuildLog);

/// <summary>Status of a single configured base source tree.</summary>
public sealed record BaseTreeStatus(
    string Base,
    string? Path,
    bool Exists,
    string? Repo,
    string? Tag);
