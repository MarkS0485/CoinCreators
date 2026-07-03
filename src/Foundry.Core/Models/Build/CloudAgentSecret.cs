using System.ComponentModel.DataAnnotations;

namespace Foundry.Core.Models.Build;

/// <summary>
/// The per-box, single-use HMAC secret an on-demand cloud build box presents in its Forge <c>Hello</c>
/// frame. The orchestrator mints <c>{agentId, 32-byte secret}</c> for a freshly provisioned box, injects
/// the secret into the box's cloud-init, and stores it HERE so the channel endpoint can resolve it on
/// Hello in addition to the statically-configured <c>ForgeAgents</c> agents.
///
/// The secret is NEVER stored in plaintext: <see cref="ProtectedSecret"/> holds DataProtection-encrypted
/// ciphertext (via <c>SettingsSecretProtector</c>), recoverable because the HMAC verification needs the
/// secret bytes themselves. Persisting it (encrypted) means a portal restart can still resolve a live
/// ephemeral box's Hello; the reaper invalidates the row on teardown.
/// </summary>
public class CloudAgentSecret
{
    /// <summary>The Forge agent id the box presents in its Hello frame (primary key, opaque, e.g. <c>cloud-abc123</c>).</summary>
    [Key]
    [StringLength(120)]
    public string AgentId { get; set; } = string.Empty;

    /// <summary>
    /// DataProtection-encrypted ciphertext of the per-box secret (>= 32 bytes of entropy once decrypted).
    /// Never plaintext, never logged, never surfaced.
    /// </summary>
    [Required]
    public string ProtectedSecret { get; set; } = string.Empty;

    /// <summary>
    /// Comma-separated Forge verbs this dynamic agent's secret may drive (e.g. <c>Build</c>). Defaults to
    /// <c>Build</c> when the row is minted; mirrors <c>ForgeAgentConfig.AllowedVerbs</c> for a cloud box.
    /// </summary>
    [StringLength(400)]
    public string AllowedVerbsCsv { get; set; } = "Build";

    /// <summary>
    /// Comma-separated base ids this dynamic agent may build, or a single <c>*</c> for any base. Defaults
    /// to <c>*</c>  -  a cloud box is provisioned for whatever build is waiting.
    /// </summary>
    [StringLength(2000)]
    public string AllowedBasesCsv { get; set; } = "*";

    /// <summary>The cloud provider's box id this secret belongs to (informational link back to the box), or null.</summary>
    [StringLength(120)]
    public string? CloudBoxId { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
