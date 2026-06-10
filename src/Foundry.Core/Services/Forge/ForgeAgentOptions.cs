using System.Security.Cryptography;

namespace Foundry.Core.Services.Forge;

/// <summary>
/// Bound from the <c>ForgeAgents</c> config section. Configures the Forge command channel: the set of
/// remote build agents the portal will accept WSS connections from, and what each agent's shared
/// secret is permitted to drive.
///
/// DISABLED BY DEFAULT: with no agents configured the channel accepts nothing — an unknown
/// <c>agentId</c> is rejected at the Hello frame. Each agent's shared secret is NEVER stored in
/// config; only the NAME of the environment variable that holds it (<see cref="ForgeAgentConfig.SecretEnvVar"/>)
/// is configured. The secret is read from the environment at connection time, must be ≥ 32 bytes, and
/// is never logged.
/// </summary>
public sealed class ForgeAgentOptions
{
    public const string SectionName = "ForgeAgents";

    /// <summary>Minimum shared-secret length in bytes (hard requirement: ≥ 32 bytes of entropy).</summary>
    public const int MinSecretBytes = 32;

    /// <summary>
    /// Master switch. Default <c>false</c> — even with agents listed, the endpoint stays closed until
    /// an operator turns it on. Belt-and-braces alongside an empty <see cref="Agents"/> list.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Replay-guard / clock-skew acceptance window in seconds (default 300). Applied per frame, every
    /// frame — see <c>Forge.Protocol.ReplayGuard</c>.
    /// </summary>
    public int ReplayWindowSeconds { get; set; } = 300;

    /// <summary>How long the duplex receive loop waits for the next frame before the socket is closed
    /// as idle (heartbeat/timeout). Default 120 s — agents send periodic <c>status</c> logs.</summary>
    public int IdleTimeoutSeconds { get; set; } = 120;

    /// <summary>The agents the portal will accept. Keyed by <see cref="ForgeAgentConfig.AgentId"/>.</summary>
    public List<ForgeAgentConfig> Agents { get; set; } = [];

    /// <summary>True only when the channel is on AND at least one agent is declared.</summary>
    public bool IsConfigured => Enabled && Agents.Count > 0;

    /// <summary>Case-insensitive lookup of a declared agent by id; null if unknown.</summary>
    public ForgeAgentConfig? Find(string? agentId)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return null;
        }

        foreach (var a in Agents)
        {
            if (string.Equals(a.AgentId, agentId, StringComparison.Ordinal))
            {
                return a;
            }
        }

        return null;
    }
}

/// <summary>
/// One remote build agent the portal accepts. The shared secret is provisioned out-of-band in the
/// environment variable named by <see cref="SecretEnvVar"/>; only that NAME lives in config. The
/// agent's authority is scoped: <see cref="AllowedVerbs"/> (which jobs it may run) and
/// <see cref="AllowedBaseIds"/> (which bases it may build) — defence in depth alongside per-frame HMAC.
/// </summary>
public sealed class ForgeAgentConfig
{
    /// <summary>Stable identifier the agent presents in its <c>Hello</c> frame (opaque, e.g. <c>norway-01</c>).</summary>
    public string AgentId { get; set; } = string.Empty;

    /// <summary>
    /// Name of the environment variable holding this agent's shared secret (≥ 32 bytes). The secret
    /// itself is NEVER stored in config, never on a command line, never logged. One secret per agent.
    /// </summary>
    public string SecretEnvVar { get; set; } = string.Empty;

    /// <summary>
    /// Verbs this agent's secret may be asked to run (e.g. <c>Build</c>, <c>Update</c>, <c>Patchset</c>,
    /// <c>Publish</c>, <c>Status</c>). Matched case-insensitively against <c>JobVerb</c>. Empty ⇒ none.
    /// </summary>
    public List<string> AllowedVerbs { get; set; } = [];

    /// <summary>
    /// Base ids this agent may build (e.g. <c>Bitcoin</c>, <c>Litecoin</c>), or a single <c>*</c> to allow
    /// any base in the website's <c>BaseCatalog</c>. Empty ⇒ none.
    /// </summary>
    public List<string> AllowedBaseIds { get; set; } = [];

    /// <summary>True if <paramref name="verb"/> is in this agent's allow-list (case-insensitive).</summary>
    public bool AllowsVerb(string verb)
        => AllowedVerbs.Any(v => string.Equals(v, verb, StringComparison.OrdinalIgnoreCase));

    /// <summary>True if <paramref name="baseId"/> is allowed (case-insensitive), or the list is <c>*</c>.</summary>
    public bool AllowsBase(string? baseId)
    {
        if (AllowedBaseIds.Any(b => b == "*"))
        {
            return true;
        }

        return baseId is not null
            && AllowedBaseIds.Any(b => string.Equals(b, baseId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Resolves the shared secret from the environment. Returns null (with <paramref name="error"/>
    /// set) when the env var is unset or the secret is shorter than <see cref="ForgeAgentOptions.MinSecretBytes"/>.
    /// The secret bytes are returned to the caller and NEVER logged anywhere.
    /// </summary>
    public byte[]? ResolveSecret(out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(SecretEnvVar))
        {
            error = $"agent '{AgentId}' has no SecretEnvVar configured";
            return null;
        }

        var raw = Environment.GetEnvironmentVariable(SecretEnvVar);
        if (string.IsNullOrEmpty(raw))
        {
            error = $"agent '{AgentId}' secret env var '{SecretEnvVar}' is not set";
            return null;
        }

        // Accept either a raw UTF-8 secret or a base64-encoded one; measure the decoded byte length.
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(raw.Trim());
            if (bytes.Length < ForgeAgentOptions.MinSecretBytes)
            {
                // Treat short base64 as a literal secret instead (the operator may have pasted text).
                bytes = System.Text.Encoding.UTF8.GetBytes(raw);
            }
        }
        catch (FormatException)
        {
            bytes = System.Text.Encoding.UTF8.GetBytes(raw);
        }

        if (bytes.Length < ForgeAgentOptions.MinSecretBytes)
        {
            CryptographicOperations.ZeroMemory(bytes);
            error = $"agent '{AgentId}' secret is too short (< {ForgeAgentOptions.MinSecretBytes} bytes)";
            return null;
        }

        return bytes;
    }
}
