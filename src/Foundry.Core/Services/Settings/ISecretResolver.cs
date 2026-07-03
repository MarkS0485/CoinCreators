namespace Foundry.Core.Services.Settings;

/// <summary>
/// The single resolution point for EVERY runtime secret: the DataProtection-encrypted DB value first
/// (operator-edited at <c>/Admin/Settings</c>), then the named environment variable as a fallback, so
/// env-only secrets (<c>GH_TOKEN</c>, Forge agent secrets, ...) still resolve before any DB override is set.
///
/// Secrets are deliberately EXCLUDED from <see cref="AppSettingsConfigurationProvider"/> (they never live in
/// plaintext config), so options classes no longer carry the secret value  -  callers resolve it here at use
/// time instead. Singleton: it resolves the scoped <see cref="SettingsService"/> through a fresh scope per
/// call (mirroring the old DB overlay), so a singleton/options consumer can depend on it safely.
/// </summary>
public interface ISecretResolver
{
    /// <summary>
    /// Resolve a secret: the DB-encrypted value for <paramref name="settingKey"/> (auto-unprotected), else
    /// the <paramref name="envFallbackName"/> environment variable, else <c>null</c>. Whitespace-only values
    /// are treated as unset.
    /// </summary>
    string? Resolve(string settingKey, string? envFallbackName);

    /// <summary>
    /// As <see cref="Resolve"/>, but with a structured outcome the validators want: <paramref name="value"/>
    /// is the resolved secret on success; on failure <paramref name="error"/> explains which source was empty
    /// (e.g. "No DB secret for {key} and env var {env} is unset"). Returns <c>true</c> only on a non-empty value.
    /// </summary>
    bool TryResolve(string settingKey, string? envFallbackName, out string value, out string? error);

    /// <summary>
    /// Resolve a secret then decode it to bytes: try base64 (<see cref="Convert.FromBase64String"/>), and on a
    /// <see cref="FormatException"/> fall back to UTF-8 bytes. <c>null</c> when the secret is unset. Centralises
    /// the base64-or-UTF8 decode previously duplicated in <c>ForgeAgentConfig</c>/<c>ArtifactUrlSigner</c>.
    /// </summary>
    byte[]? ResolveBytes(string settingKey, string? envFallbackName);
}
