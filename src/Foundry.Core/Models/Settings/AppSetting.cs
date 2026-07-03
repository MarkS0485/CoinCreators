using System.ComponentModel.DataAnnotations;

namespace Foundry.Core.Models.Settings;

/// <summary>
/// A single operator-editable configuration value, persisted in the database so it can be changed at
/// runtime from <c>/Admin/Settings</c> without a redeploy or a config-file edit. Each row mirrors one
/// dotted config key (e.g. <c>Email:Host</c>, <c>GitHub:Org</c>).
///
/// Precedence: config/env seeds the table ONCE (see <c>SettingsSeeder</c>); thereafter the DB value is
/// authoritative. Non-secret rows are surfaced into <c>IConfiguration</c> by the
/// <c>AppSettingsConfigurationProvider</c> (so every bound options type sees them live); secret rows resolve
/// through <c>ISecretResolver</c> (DB-encrypted-first -> env) and are never placed into plaintext config.
///
/// For secret keys (<see cref="IsSecret"/> = true) the <see cref="Value"/> holds DataProtection-encrypted
/// ciphertext  -  never plaintext  -  recoverable because the consumers (SMTP auth, gh CLI) need the secret
/// itself, not a one-way hash. Plaintext secrets are never stored, never sent to the view, and never logged.
/// </summary>
public class AppSetting
{
    public int Id { get; set; }

    /// <summary>The dotted config key this row backs, e.g. <c>Email:Password</c>. Unique.</summary>
    [Required]
    [StringLength(128)]
    public string Key { get; set; } = string.Empty;

    /// <summary>
    /// The stored value. For a non-secret key this is the plain string; for a secret key
    /// (<see cref="IsSecret"/>) it is the DataProtection-protected ciphertext. <c>null</c> means unset.
    /// </summary>
    public string? Value { get; set; }

    /// <summary>True when <see cref="Value"/> is DataProtection-encrypted and must never be surfaced as plaintext.</summary>
    public bool IsSecret { get; set; }

    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>The Identity user id of the admin who last wrote this value (audit only).</summary>
    public string? UpdatedByUserId { get; set; }
}
