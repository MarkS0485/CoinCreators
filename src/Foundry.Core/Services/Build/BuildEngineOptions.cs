namespace Foundry.Core.Services.Build;

/// <summary>
/// Bound from the <c>BuildEngine</c> config section. Configures the in-app coin-generation
/// engine: where the per-base upstream source trees live (and whether to clone them), the
/// scratch work directory, and the job-worker scheduling knobs.
/// </summary>
public sealed class BuildEngineOptions
{
    public const string SectionName = "BuildEngine";

    /// <summary>
    /// Per-base upstream source-tree config, keyed by base name (case-insensitive:
    /// <c>bitcoin</c>, <c>dash</c>, <c>pivx</c>, <c>ravencoin</c>, ...).
    /// </summary>
    public Dictionary<string, BaseTreeOptions> BaseTrees { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When a base tree is missing on disk, clone it from its configured repo/tag. The user authorised cloning bitcoin.</summary>
    public bool AutoClone { get; set; } = true;

    /// <summary>
    /// Scratch directory for unpacking/patching trees during a build. Defaults to a
    /// ContentRoot-relative path (<c>App_Data/_work</c>) so the app is portable; a relative
    /// value here is resolved against the content root in <c>Program.cs</c>. Override with an
    /// absolute path (e.g. a fast scratch volume) via config/env on a real deployment.
    /// </summary>
    public string WorkDir { get; set; } = "App_Data/_work";

    /// <summary>How many builds may run concurrently. Default 1  -  genesis mining is CPU-heavy.</summary>
    public int MaxConcurrent { get; set; } = 1;

    /// <summary>
    /// Cores reserved per remote build slot when sizing a remote box's concurrency
    /// (<c>capacity = floor(min(cores/CoresPerSlot, ram/RamGbPerSlot))</c>). Default 8: a single
    /// build on a big box is wasteful, but 8 cores covers almost all builds, so overlapping ~N builds
    /// keeps the box busy. This is the throughput dial  -  LOWER it for more concurrency/contention,
    /// raise it to be more conservative. Does NOT affect the in-process Internal box (always 1).
    /// </summary>
    public int CoresPerSlot { get; set; } = 8;

    /// <summary>RAM (GB) reserved per remote build slot. See <see cref="CoresPerSlot"/>. Default 8.</summary>
    public int RamGbPerSlot { get; set; } = 8;

    /// <summary>
    /// Absolute path to the Forge AGENT's work directory on THIS box (the agent runs on loopback, same
    /// host as the portal). A finished remote job leaves its pre-zipped wallet packages under
    /// <c>{AgentWorkDir}/{jobId}/_artifacts/</c>; the scheduler harvests those into the portal's
    /// BuildOutput so they surface as website downloads (the MANDATORY CORE for every remote build).
    /// EMPTY by default (no machine-specific path committed): the harvest then degrades safely to a
    /// logged no-op. ON THE BOX set this to <c>/home/ubuntu/forge/work</c> (the agent's WORKDIR).
    /// </summary>
    public string AgentWorkDir { get; set; } = string.Empty;

    /// <summary>How often the worker polls for queued jobs.</summary>
    public int PollIntervalSeconds { get; set; } = 15;

    /// <summary>A job stuck in <c>Building</c> longer than this is reclaimed back to <c>Queued</c>.</summary>
    public int RetryStuckBuildsAfterMinutes { get; set; } = 30;

    /// <summary>Max build attempts before a job is parked as <c>Failed</c>.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Emit a once-daily queue-health log line.</summary>
    public bool DailySweep { get; set; } = true;
}

/// <summary>Upstream source-tree config for a single base chain.</summary>
public sealed class BaseTreeOptions
{
    /// <summary>
    /// Path to the local source tree. May be absolute, or relative to the content root
    /// (resolved in <c>Program.cs</c>, e.g. <c>App_Data/_bases/bitcoin-v29.1</c>). If it
    /// exists, it is used as-is; otherwise it becomes the clone target when AutoClone is on.
    /// </summary>
    public string? Path { get; set; }

    /// <summary>Git repository to clone from when <see cref="Path"/> is absent and AutoClone is on.</summary>
    public string? Repo { get; set; }

    /// <summary>Tag to clone (shallow): <c>git clone --depth 1 --branch &lt;tag&gt;</c>.</summary>
    public string? Tag { get; set; }

    /// <summary>Pinned commit (best-effort checkout after a shallow clone; tag is sufficient if unreachable).</summary>
    public string? Commit { get; set; }

    /// <summary>
    /// True when this base can be auto-cloned: AutoClone is on, a <see cref="Repo"/> is set, and there is a
    /// shallow-clone ref  -  either a <see cref="Tag"/> or a pinned <see cref="Commit"/> (commit-only bases are
    /// fetched by SHA, which hosts like GitHub allow for reachable commits). Shared by the startup validator
    /// and <c>BaseTreeProvider</c> so the "will builds work?" check and the actual clone agree.
    /// </summary>
    public bool CanAutoClone(bool autoClone) =>
        autoClone
        && !string.IsNullOrWhiteSpace(Repo)
        && (!string.IsNullOrWhiteSpace(Tag) || !string.IsNullOrWhiteSpace(Commit));
}
