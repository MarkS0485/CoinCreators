namespace Foundry.Core.Services.Forge;

/// <summary>The verbs the portal can dispatch  -  a portal-side mirror of <c>Forge.Protocol.JobVerb</c>
/// so the public dispatcher API does not leak the (#if-compiled) protocol enum.</summary>
public enum ForgeVerb
{
    /// <summary>Generate (and compile, agent-side) a coin from a recipe against a base tree.</summary>
    Build,

    /// <summary>Re-derive a coin against a newer upstream base.</summary>
    Update,

    /// <summary>Produce a coin's patch set against a base tree.</summary>
    Patchset,

    /// <summary>Publish a completed coin's artifacts.</summary>
    Publish,

    /// <summary>Report agent health / capacity.</summary>
    Status,
}

/// <summary>
/// A typed job the portal asks an agent to run  -  a portal-side, protocol-free description that the
/// dispatcher validates and translates into a signed <c>Forge.Protocol.JobRequest</c>. Fields are
/// interpreted per <see cref="Verb"/> exactly as the protocol record documents.
/// </summary>
public sealed record ForgeJobSpec
{
    /// <summary>Filesystem-safe slug (no <c>..</c>, no invalid chars)  -  the agent's per-job output dir.</summary>
    public required string JobId { get; init; }

    public required ForgeVerb Verb { get; init; }

    /// <summary>The full <c>coincreators-recipe/v1</c> JSON for Build/Update/Patchset.</summary>
    public string? RecipeJson { get; init; }

    /// <summary>Base identifier (e.g. <c>Bitcoin</c>)  -  must be in the website's <c>BaseCatalog</c>.</summary>
    public string? BaseId { get; init; }

    /// <summary>Optional explicit upstream ref (tag/commit) the portal resolved as current.</summary>
    public string? BaseRef { get; init; }

    /// <summary>For Update: the previous base ref (distinguishes Updated from UpToDate).</summary>
    public string? PreviousBaseRef { get; init; }

    /// <summary>Portal-side identifier (order/coin) echoed back on the result; opaque to the agent.</summary>
    public string? CoinId { get; init; }

    /// <summary>For Publish: the target repo + access, JSON-encoded.</summary>
    public string? PublishJson { get; init; }
}

/// <summary>A streamed log line from a running job (portal-side mirror of <c>Forge.Protocol.LogFrame</c>).</summary>
public sealed record ForgeLogLine(string JobId, long Seq, string Stream, string Text);

/// <summary>The terminal outcome of a dispatched job (portal-side mirror of <c>Forge.Protocol.JobResult</c>).</summary>
public sealed record ForgeJobOutcome(string JobId, string Status, int ExitCode, string? Message, string? Patch)
{
    /// <summary>A synthetic failure outcome (validation rejected / transport error / build failed).</summary>
    public static ForgeJobOutcome Failed(string jobId, string message)
        => new(jobId, "failed", -1, message, null);

    /// <summary>
    /// A TRANSIENT "could not place the job right now" outcome (no live/permitted agent at this instant  -
    /// e.g. agents still reconnecting after a restart, or the queue momentarily outruns free slots). The
    /// scheduler must leave the request QUEUED and retry it next tick rather than marking it Failed; otherwise
    /// a large queue self-destructs the moment capacity is briefly unavailable.
    /// </summary>
    public static ForgeJobOutcome Unavailable(string jobId, string message)
        => new(jobId, "unavailable", -1, message, null);

    /// <summary>True for the transient <see cref="Unavailable"/> outcome (keep Queued, retry  -  never a real failure).</summary>
    public bool IsUnavailable => string.Equals(Status, "unavailable", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The portal's public command-channel API: dispatch a typed, validated <see cref="ForgeJobSpec"/> to a
/// connected Forge build agent, stream its logs, and await its terminal result. The build/update flow
/// and the scheduler (task #35) call this  -  they never touch the wire directly.
///
/// Every outbound job is validated BEFORE it is signed (recipe schema must be the frozen
/// <c>coincreators-recipe/v1</c>; <c>baseId</c> must be an Available base in <c>BaseCatalog</c>;
/// <c>jobId</c> must be a filesystem-safe slug) and the chosen agent must be permitted the verb + base.
/// </summary>
public interface IForgeDispatcher
{
    /// <summary>True when the command channel is compiled in (FORGE_LIB) and at least one agent is configured.</summary>
    bool ChannelEnabled { get; }

    /// <summary>
    /// Dispatch <paramref name="spec"/> to a connected agent. When <paramref name="agentId"/> is null,
    /// the dispatcher picks any connected agent that is permitted the verb (and base, for build jobs).
    /// Streams each <c>Log</c> frame to <paramref name="onLog"/> (if supplied) and resolves with the
    /// terminal result; on validation failure / no agent / transport error it resolves with a
    /// <see cref="ForgeJobOutcome.Failed(string,string)"/> outcome (it does not throw for those cases).
    /// </summary>
    Task<ForgeJobOutcome> DispatchAsync(
        string? agentId,
        ForgeJobSpec spec,
        Func<ForgeLogLine, Task>? onLog,
        CancellationToken ct);
}
