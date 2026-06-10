#if FORGE_LIB
using System.Text.Json.Serialization;

namespace Foundry.Core.Services.Forge;

/// <summary>
/// Portal-side DTO for the agent → portal <c>Hello</c> frame body. There is no Hello record in
/// Forge.Protocol (the wire is <c>{ "agentId": "...", "verbs": [...] }</c>), so we deserialize it here
/// with the protocol's camelCase options. The portal authenticates the connection from this frame's id
/// + verified HMAC before any job is accepted.
/// </summary>
internal sealed record ForgeHello
{
    [JsonPropertyName("agentId")] public string? AgentId { get; init; }
    [JsonPropertyName("verbs")] public List<string>? Verbs { get; init; }
}
#endif
