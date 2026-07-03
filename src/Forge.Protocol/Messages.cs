using System.Text.Json;
using System.Text.Json.Serialization;

namespace Forge.Protocol;

/// <summary>
/// The fixed, allow-listed set of operations the command channel accepts. The wire NEVER carries a raw
/// shell command  -  only one of these typed verbs with validated parameters. This is the primary control
/// on a channel that can trigger arbitrary system work on the build box.
/// </summary>
public enum JobVerb
{
    /// <summary>Generate (and compile, agent-side) a coin from a recipe against a base tree.</summary>
    Build,

    /// <summary>Re-derive a coin against a newer upstream base (see <c>Forge.Update.CoinUpdater</c>).</summary>
    Update,

    /// <summary>Produce a coin's patch set against a base tree.</summary>
    Patchset,

    /// <summary>Publish a completed coin's artifacts (push source + wallets to its repo).</summary>
    Publish,

    /// <summary>Report agent health / capacity / current job.</summary>
    Status,
}

/// <summary>A typed job the portal asks the agent to run. Fields are interpreted per <see cref="Verb"/>.</summary>
public sealed record JobRequest
{
    [JsonPropertyName("jobId")] public required string JobId { get; init; }
    [JsonPropertyName("verb")] public required JobVerb Verb { get; init; }

    /// <summary>The full recipe JSON (schema <c>coincreators-recipe/v1</c>) for Build/Update/Patchset.</summary>
    [JsonPropertyName("recipeJson")] public string? RecipeJson { get; init; }

    /// <summary>Base identifier (e.g. <c>bitcoin</c>) the agent resolves to an on-disk tree.</summary>
    [JsonPropertyName("baseId")] public string? BaseId { get; init; }

    /// <summary>Optional explicit upstream ref (tag/commit) to resolve; defaults to the manifest pin / latest.</summary>
    [JsonPropertyName("baseRef")] public string? BaseRef { get; init; }

    /// <summary>For Update: the previous base ref, so the agent can distinguish Updated from UpToDate.</summary>
    [JsonPropertyName("previousBaseRef")] public string? PreviousBaseRef { get; init; }

    /// <summary>Portal-side identifier (order/coin) echoed back on results; opaque to the agent.</summary>
    [JsonPropertyName("coinId")] public string? CoinId { get; init; }

    /// <summary>For Publish: the target repo (<c>USERNAME-COINNAME</c>) and access email, JSON-encoded.</summary>
    [JsonPropertyName("publishJson")] public string? PublishJson { get; init; }
}

/// <summary>The terminal outcome of a job.</summary>
public sealed record JobResult
{
    [JsonPropertyName("jobId")] public required string JobId { get; init; }

    /// <summary>A short status token: <c>ok</c>, <c>updated</c>, <c>uptodate</c>, <c>blocked-on-upstream</c>, <c>failed</c>.</summary>
    [JsonPropertyName("status")] public required string Status { get; init; }

    [JsonPropertyName("exitCode")] public int ExitCode { get; init; }
    [JsonPropertyName("message")] public string? Message { get; init; }

    /// <summary>Optional emitted patch set (for Build/Update/Patchset).</summary>
    [JsonPropertyName("patch")] public string? Patch { get; init; }
}

/// <summary>A line of streamed output from a running job.</summary>
public sealed record LogFrame
{
    [JsonPropertyName("jobId")] public required string JobId { get; init; }
    [JsonPropertyName("seq")] public long Seq { get; init; }

    /// <summary><c>stdout</c>, <c>stderr</c>, or <c>status</c>.</summary>
    [JsonPropertyName("stream")] public required string Stream { get; init; }
    [JsonPropertyName("text")] public required string Text { get; init; }
}

/// <summary>The kind of frame carried inside a <see cref="SignedEnvelope"/>'s payload.</summary>
public enum FrameKind
{
    /// <summary>An agent -> portal authentication hello (capabilities + agent id).</summary>
    Hello,

    /// <summary>A portal -> agent job request.</summary>
    Job,

    /// <summary>An agent -> portal streamed log line.</summary>
    Log,

    /// <summary>An agent -> portal terminal result.</summary>
    Result,
}

/// <summary>Shared JSON options + helpers for protocol payloads (camelCase enums as strings, compact).</summary>
public static class ProtocolJson
{
    /// <summary>The canonical serializer options for all protocol payloads.</summary>
    public static JsonSerializerOptions Options { get; } = Build();

    private static JsonSerializerOptions Build()
    {
        var o = new JsonSerializerOptions
        {
            // camelCase + case-insensitive so payload types WITHOUT explicit [JsonPropertyName] (e.g. the
            // agent's HelloPayload) serialize to the same wire names the attributed portal types expect
            // (ForgeHello -> "agentId"). Without this the agent emitted "AgentId" and the portal's
            // case-sensitive lookup for "agentId" read null -> "Hello rejected: unknown agentId 'null'".
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
        };
        o.Converters.Add(new JsonStringEnumConverter());
        return o;
    }

    /// <summary>Serializes a payload object to its compact JSON string.</summary>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>Deserializes a payload JSON string, throwing on malformed input.</summary>
    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new FormatException($"invalid {typeof(T).Name} payload");
}
