using Foundry.Core.Models.Recipe;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Options;
#if FORGE_LIB
using System.Text.Json;
using Forge.Protocol;
#endif

namespace Foundry.Core.Services.Forge;

/// <summary>
/// Shared, transport-independent outbound-job validation: the defence-in-depth checks the portal runs
/// on EVERY job before it is signed and sent, regardless of whether the channel is compiled in.
/// </summary>
internal static class ForgeJobValidation
{
    /// <summary>The frozen recipe schema id the channel accepts.</summary>
    public const string RecipeSchema = "coincreators-recipe/v1";

    private static readonly char[] InvalidJobIdChars =
        Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', ' ']).Distinct().ToArray();

    /// <summary>Validates a job spec; returns null if OK, else a human-readable rejection reason.</summary>
    public static string? Validate(ForgeJobSpec spec)
    {
        if (!IsSafeJobId(spec.JobId))
        {
            return $"jobId '{spec.JobId}' is not a filesystem-safe slug";
        }

        switch (spec.Verb)
        {
            case ForgeVerb.Build:
            case ForgeVerb.Update:
            case ForgeVerb.Patchset:
                if (string.IsNullOrWhiteSpace(spec.RecipeJson))
                {
                    return $"{spec.Verb} requires a recipe";
                }
                if (!RecipeHasFrozenSchema(spec.RecipeJson!))
                {
                    return $"recipe schema is not '{RecipeSchema}'";
                }
                if (!IsAllowedBase(spec.BaseId))
                {
                    return $"baseId '{spec.BaseId}' is not an Available base in the catalog";
                }
                break;

            case ForgeVerb.Publish:
                if (string.IsNullOrWhiteSpace(spec.CoinId) || string.IsNullOrWhiteSpace(spec.PublishJson))
                {
                    return "Publish requires coinId and publishJson";
                }
                break;

            case ForgeVerb.Status:
                break;

            default:
                return $"unknown verb {spec.Verb}";
        }

        return null;
    }

    /// <summary>True for a non-empty slug with no path-traversal or invalid filename characters.</summary>
    public static bool IsSafeJobId(string? jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId) || jobId.Length > 200)
        {
            return false;
        }
        if (jobId.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }
        return jobId.IndexOfAny(InvalidJobIdChars) < 0;
    }

    /// <summary>True only if <paramref name="baseId"/> resolves to an Available base in <see cref="BaseCatalog"/>.</summary>
    public static bool IsAllowedBase(string? baseId)
        => BaseCatalog.Find(baseId) is { IsAvailable: true };

    /// <summary>True if the recipe JSON declares the frozen <see cref="RecipeSchema"/> at its top-level <c>schema</c>.</summary>
    public static bool RecipeHasFrozenSchema(string recipeJson)
    {
#if FORGE_LIB
        try
        {
            using var doc = JsonDocument.Parse(recipeJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("schema", out var schema)
                && schema.ValueKind == JsonValueKind.String
                && string.Equals(schema.GetString(), RecipeSchema, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
#else
        // Lightweight check without System.Text.Json import churn: the schema literal must be present.
        return recipeJson.Contains("\"schema\"", StringComparison.Ordinal)
            && recipeJson.Contains(RecipeSchema, StringComparison.Ordinal);
#endif
    }
}

#if FORGE_LIB
/// <summary>
/// Real <see cref="IForgeDispatcher"/>: validates the job, picks a connected+permitted agent, signs a
/// <see cref="JobRequest"/> with that agent's secret, sends it, streams Log frames to the caller and
/// awaits the terminal <see cref="JobResult"/>. Never the place where the wire is read  -  the duplex
/// pump in <see cref="ForgeChannelEndpoint"/> feeds Log/Result back through the connection.
/// </summary>
public sealed class ForgeDispatcher(
    ForgeAgentRegistry registry,
    IOptionsMonitor<ForgeAgentOptions> options,
    NotificationDispatcher notifications,
    ILogger<ForgeDispatcher> logger) : IForgeDispatcher
{
    public bool ChannelEnabled => options.CurrentValue.IsConfigured;

    public async Task<ForgeJobOutcome> DispatchAsync(
        string? agentId,
        ForgeJobSpec spec,
        Func<ForgeLogLine, Task>? onLog,
        CancellationToken ct)
    {
        // 1) Outbound validation (schema + base allow-list + safe jobId) BEFORE we sign anything.
        var reject = ForgeJobValidation.Validate(spec);
        if (reject is not null)
        {
            logger.LogWarning("Rejected outbound job {JobId} ({Verb}): {Reason}", spec.JobId, spec.Verb, reject);
            return ForgeJobOutcome.Failed(spec.JobId, "rejected: " + reject);
        }

        var verb = (JobVerb)(int)spec.Verb;
        var verbName = spec.Verb.ToString();

        // 2) Pick a connected agent that the config permits this verb (+ base) for.
        var opts = options.CurrentValue;
        ForgeAgentConnection? conn = SelectAgent(agentId, verbName, spec.BaseId, opts);
        if (conn is null)
        {
            var who = agentId ?? "any";
            logger.LogWarning("No connected agent for job {JobId} ({Verb}, base {Base}, agent {Agent})",
                spec.JobId, verbName, spec.BaseId, who);
            // TRANSIENT, not a build failure: agents may be reconnecting (e.g. after a restart) or the queue
            // briefly outran free slots. Signal "unavailable" so the scheduler keeps the request Queued and
            // retries next tick  -  failing it here is what makes a big queue collapse into hundreds of Failed.
            return ForgeJobOutcome.Unavailable(spec.JobId, $"no connected agent permitted for {verbName}");
        }

        // 3) Build the protocol request + per-job log adapter; register the awaiting result.
        var request = new JobRequest
        {
            JobId = spec.JobId,
            Verb = verb,
            RecipeJson = spec.RecipeJson,
            BaseId = spec.BaseId,
            BaseRef = spec.BaseRef,
            PreviousBaseRef = spec.PreviousBaseRef,
            CoinId = spec.CoinId,
            PublishJson = spec.PublishJson,
        };

        Func<LogFrame, Task>? logAdapter = onLog is null
            ? null
            : async lf => await onLog(new ForgeLogLine(lf.JobId, lf.Seq, lf.Stream, lf.Text));

        Task<JobResult> awaiting;
        try
        {
            awaiting = conn.RegisterJob(spec.JobId, logAdapter, ct);
        }
        catch (InvalidOperationException ex)
        {
            return ForgeJobOutcome.Failed(spec.JobId, ex.Message);
        }

        // 4) Sign + send the Job frame, then await the Result (forwarded via the duplex pump).
        try
        {
            var payload = ProtocolJson.Serialize(request);
            await conn.SendAsync(FrameKind.Job, payload, ct);
            logger.LogInformation("Dispatched job {JobId} ({Verb}) to agent {Agent}", spec.JobId, verbName, conn.AgentId);

            var result = await awaiting;
            return new ForgeJobOutcome(result.JobId, result.Status, result.ExitCode, result.Message, result.Patch);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ForgeJobOutcome.Failed(spec.JobId, "dispatch cancelled / timed out");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Dispatch of job {JobId} to agent {Agent} failed", spec.JobId, conn.AgentId);
            notifications.OpsError(SlackChannelKind.Forge, $"Dispatch of job {spec.JobId} to agent {conn.AgentId} failed", ex);
            return ForgeJobOutcome.Failed(spec.JobId, "transport error: " + ex.Message);
        }
    }

    /// <summary>Pick the named agent (if connected + permitted) or any connected+permitted agent.</summary>
    private ForgeAgentConnection? SelectAgent(string? agentId, string verb, string? baseId, ForgeAgentOptions opts)
    {
        bool Permitted(string id)
        {
            var cfg = opts.Find(id);
            if (cfg is null || !cfg.AllowsVerb(verb))
            {
                return false;
            }
            // Base allow-list only constrains build-family verbs that carry a base.
            return baseId is null || cfg.AllowsBase(baseId);
        }

        if (agentId is not null)
        {
            var c = registry.Get(agentId);
            return c is not null && Permitted(c.AgentId) ? c : null;
        }

        foreach (var c in registry.Live())
        {
            if (Permitted(c.AgentId))
            {
                return c;
            }
        }
        return null;
    }
}
#else
/// <summary>No-op <see cref="IForgeDispatcher"/> when the command channel is not compiled in (FORGE_LIB
/// undefined): still runs the transport-independent outbound validation, then reports the channel as
/// unavailable. Keeps the public API + #35's call sites compiling on a deployment without the engine.</summary>
public sealed class ForgeDispatcher(ILogger<ForgeDispatcher> logger) : IForgeDispatcher
{
    public bool ChannelEnabled => false;

    public Task<ForgeJobOutcome> DispatchAsync(
        string? agentId,
        ForgeJobSpec spec,
        Func<ForgeLogLine, Task>? onLog,
        CancellationToken ct)
    {
        _ = agentId;
        _ = onLog;
        _ = ct;
        var reject = ForgeJobValidation.Validate(spec);
        if (reject is not null)
        {
            return Task.FromResult(ForgeJobOutcome.Failed(spec.JobId, "rejected: " + reject));
        }
        logger.LogDebug("Forge command channel unavailable (FORGE_LIB not defined); job {JobId} not dispatched.", spec.JobId);
        return Task.FromResult(ForgeJobOutcome.Failed(spec.JobId, "forge command channel not available on this deployment"));
    }
}
#endif
