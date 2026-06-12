using System.Text;
using Foundry.Core.Services.Settings;

namespace Foundry.Core.Tests;

/// <summary>
/// Test double for <see cref="ISecretResolver"/> that reproduces the pre-refactor env-fallback behaviour:
/// an optional DB-secret override dictionary keyed by setting key, otherwise the named environment variable.
/// Existing tests set the env var named by the options' <c>*EnvVar</c> property, so token/key assertions still hold.
/// </summary>
public sealed class TestSecretResolver : ISecretResolver
{
    private readonly Dictionary<string, string?> _db;

    public TestSecretResolver(Dictionary<string, string?>? db = null)
    {
        _db = db ?? new Dictionary<string, string?>();
    }

    public string? Resolve(string settingKey, string? envFallbackName)
    {
        if (_db.TryGetValue(settingKey, out var dbValue) && !string.IsNullOrWhiteSpace(dbValue))
        {
            return dbValue;
        }

        if (string.IsNullOrWhiteSpace(envFallbackName))
        {
            return null;
        }

        var env = Environment.GetEnvironmentVariable(envFallbackName);
        return string.IsNullOrWhiteSpace(env) ? null : env;
    }

    public bool TryResolve(string settingKey, string? envFallbackName, out string value, out string? error)
    {
        value = Resolve(settingKey, envFallbackName) ?? "";
        error = value == "" ? "unset" : null;
        return value.Length > 0;
    }

    public byte[]? ResolveBytes(string settingKey, string? envFallbackName)
    {
        var value = Resolve(settingKey, envFallbackName);
        if (value is null)
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return Encoding.UTF8.GetBytes(value);
        }
    }
}
