namespace Foundry.Core.Services.Settings;

using System.Text;

/// <summary>
/// Default <see cref="ISecretResolver"/>: DB-encrypted-first -> env fallback, resolving the scoped
/// <see cref="SettingsService"/> through a fresh scope per call so this singleton never captures it.
/// </summary>
public sealed class SecretResolver(IServiceScopeFactory scopeFactory) : ISecretResolver
{
    public string? Resolve(string settingKey, string? envFallbackName)
    {
        using var scope = scopeFactory.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();

        var dbValue = settings.GetSecret(settingKey);
        if (!string.IsNullOrWhiteSpace(dbValue))
        {
            return dbValue;
        }

        if (!string.IsNullOrWhiteSpace(envFallbackName))
        {
            var env = Environment.GetEnvironmentVariable(envFallbackName);
            if (!string.IsNullOrWhiteSpace(env))
            {
                return env;
            }
        }

        return null;
    }

    public bool TryResolve(string settingKey, string? envFallbackName, out string value, out string? error)
    {
        var resolved = Resolve(settingKey, envFallbackName);
        if (!string.IsNullOrWhiteSpace(resolved))
        {
            value = resolved;
            error = null;
            return true;
        }

        value = string.Empty;
        error = string.IsNullOrWhiteSpace(envFallbackName)
            ? $"No DB secret for {settingKey} and no env var configured"
            : $"No DB secret for {settingKey} and env var {envFallbackName} is unset";
        return false;
    }

    public byte[]? ResolveBytes(string settingKey, string? envFallbackName)
    {
        var resolved = Resolve(settingKey, envFallbackName);
        if (string.IsNullOrWhiteSpace(resolved))
        {
            return null;
        }

        var raw = resolved.Trim();
        try
        {
            return Convert.FromBase64String(raw);
        }
        catch (FormatException)
        {
            return Encoding.UTF8.GetBytes(resolved);
        }
    }
}
