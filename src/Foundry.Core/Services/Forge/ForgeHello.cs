#if FORGE_LIB
using System.Text.Json.Serialization;
using Forge.Protocol;

namespace Foundry.Core.Services.Forge;

/// <summary>
/// Portal-side DTO for the agent -> portal <c>Hello</c> frame body. There is no Hello record in
/// Forge.Protocol (the wire is <c>{ "agentId": "...", "verbs": [...] }</c>), so we deserialize it here
/// with the protocol's camelCase options. The portal authenticates the connection from this frame's id
/// + verified HMAC before any job is accepted.
/// </summary>
internal sealed record ForgeHello
{
    [JsonPropertyName("agentId")] public string? AgentId { get; init; }
    [JsonPropertyName("verbs")] public List<string>? Verbs { get; init; }

    /// <summary>
    /// Optional, forward-compatible hardware hints the agent MAY advertise so the portal can size its
    /// remote build capacity (1 thread = 1 core + 2 GB RAM). Absent on older agents  -  the portal then
    /// keeps the admin-entered hardware values for that server.
    /// </summary>
    [JsonPropertyName("cores")] public int? Cores { get; init; }
    [JsonPropertyName("ramGb")] public int? RamGb { get; init; }

    /// <summary>
    /// Optional live host telemetry (CPU load, RAM, disk, net IO) the agent samples on each keepalive Hello.
    /// Surfaced on the Worker health board; absent on older agents (the board then shows " - " for that box).
    /// </summary>
    [JsonPropertyName("metrics")] public HostMetricsSample? Metrics { get; init; }
}
#endif
