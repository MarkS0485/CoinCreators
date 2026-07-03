namespace Foundry.Core.Services.Forge;

/// <summary>
/// What a dynamically-resolved (cloud) agent's secret is permitted to drive, plus the secret bytes. The
/// secret is returned to the caller for HMAC verification and is never logged or surfaced elsewhere.
/// </summary>
/// <param name="Secret">The agent's HMAC secret (>= 32 bytes), decrypted from the store.</param>
/// <param name="AllowedVerbs">Verbs this agent's secret may run (default <c>Build</c>).</param>
/// <param name="AllowedBases">Base ids this agent may build, or a single <c>*</c> for any (default <c>*</c>).</param>
public sealed record CloudAgentResolution(
    byte[] Secret,
    IReadOnlyList<string> AllowedVerbs,
    IReadOnlyList<string> AllowedBases);

/// <summary>
/// A dynamic store of per-box HMAC secrets for on-demand cloud build boxes, consulted by
/// <c>ForgeChannelEndpoint</c> on Hello IN ADDITION TO the static <c>ForgeAgentOptions</c>. The
/// orchestrator (later phases) mints <c>{agentId, secret}</c> for a freshly provisioned box and
/// <see cref="RegisterAsync"/>s it; the box presents that <c>agentId</c> in its Hello frame and the
/// endpoint resolves the secret here once the static lookup misses.
///
/// Secrets are persisted ENCRYPTED at rest (DataProtection, via <c>SettingsSecretProtector</c>) so a
/// portal restart can still authenticate a live ephemeral box; a hot-path in-memory cache avoids a DB
/// round-trip per Hello. INERT until first use: with no secrets registered, <see cref="TryResolve"/>
/// always misses and Hello behaviour is identical to today (static-only).
/// </summary>
public interface ICloudAgentSecretStore
{
    /// <summary>
    /// Mint/persist a per-box secret. <paramref name="secretBytes"/> must be >= 32 bytes. The verbs/bases
    /// default to <c>Build</c> / <c>*</c> when not supplied. Encrypts at rest and caches in memory. The
    /// caller owns/zeroes its copy of <paramref name="secretBytes"/>.
    /// </summary>
    Task RegisterAsync(
        string agentId, byte[] secretBytes, CloudAgentSecretMetadata? metadata, CancellationToken ct);

    /// <summary>
    /// Hot-path lookup: returns the decrypted secret + allow-lists for <paramref name="agentId"/>, or null
    /// if this store does not know the agent. Never throws; a decrypt failure is treated as a miss.
    /// </summary>
    CloudAgentResolution? TryResolve(string agentId);

    /// <summary>Async resolve (loads from the DB if not yet cached), or null if unknown. Never throws.</summary>
    Task<CloudAgentResolution?> ResolveAsync(string agentId, CancellationToken ct);

    /// <summary>Remove a per-box secret (cache + DB)  -  called by the reaper when a box is torn down.</summary>
    Task InvalidateAsync(string agentId, CancellationToken ct);
}

/// <summary>Optional metadata recorded alongside a minted per-box secret.</summary>
/// <param name="AllowedVerbs">Verbs the secret may drive (default <c>Build</c> when null).</param>
/// <param name="AllowedBases">Base ids the secret may build, or <c>*</c> (default <c>*</c> when null).</param>
/// <param name="CloudBoxId">The provider box id this secret belongs to, for the reaper's teardown link.</param>
public sealed record CloudAgentSecretMetadata(
    IReadOnlyList<string>? AllowedVerbs = null,
    IReadOnlyList<string>? AllowedBases = null,
    string? CloudBoxId = null);
