namespace CoinCreatorsWebsite.Services.Build;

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
    /// <c>bitcoin</c>, <c>dash</c>, <c>pivx</c>, <c>ravencoin</c>, …).
    /// </summary>
    public Dictionary<string, BaseTreeOptions> BaseTrees { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When a base tree is missing on disk, clone it from its configured repo/tag. The user authorised cloning bitcoin.</summary>
    public bool AutoClone { get; set; } = true;

    /// <summary>Scratch directory for unpacking/patching trees during a build (lives OUTSIDE the repo).</summary>
    public string WorkDir { get; set; } = @"D:\Claude\_build-work";

    /// <summary>How many builds may run concurrently. Default 1 — genesis mining is CPU-heavy.</summary>
    public int MaxConcurrent { get; set; } = 1;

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
    /// <summary>Absolute path to the local source tree. If it exists, it is used as-is.</summary>
    public string? Path { get; set; }

    /// <summary>Git repository to clone from when <see cref="Path"/> is absent and AutoClone is on.</summary>
    public string? Repo { get; set; }

    /// <summary>Tag to clone (shallow): <c>git clone --depth 1 --branch &lt;tag&gt;</c>.</summary>
    public string? Tag { get; set; }

    /// <summary>Pinned commit (best-effort checkout after a shallow clone; tag is sufficient if unreachable).</summary>
    public string? Commit { get; set; }
}
