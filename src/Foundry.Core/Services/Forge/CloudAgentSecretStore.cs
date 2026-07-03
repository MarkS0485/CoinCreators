using System.Collections.Concurrent;
using System.Security.Cryptography;
using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Settings;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Services.Forge;

/// <summary>
/// Default <see cref="ICloudAgentSecretStore"/> (singleton, thread-safe). Persists per-box HMAC secrets
/// DataProtection-encrypted in the <see cref="CloudAgentSecret"/> table and caches the decrypted
/// resolution in memory for the Hello hot path. Scoped DB access is resolved through a fresh scope per
/// call (the store is a singleton and must never capture the scoped <see cref="AppDbContext"/>).
///
/// The plaintext secret is held only in the in-memory cache for the process lifetime and is never logged.
/// Storage encodes the raw bytes as base64 before <see cref="SettingsSecretProtector.Protect"/> (which
/// takes a string), so the at-rest value is ciphertext of the base64 form  -  never plaintext.
/// </summary>
public sealed class CloudAgentSecretStore(
    IServiceScopeFactory scopeFactory,
    SettingsSecretProtector protector,
    ILogger<CloudAgentSecretStore> logger) : ICloudAgentSecretStore
{
    /// <summary>The minimum secret length, matching the static Forge agent requirement.</summary>
    public const int MinSecretBytes = ForgeAgentOptions.MinSecretBytes;

    private static readonly string[] DefaultVerbs = ["Build"];
    private static readonly string[] DefaultBases = ["*"];

    // Hot-path cache of decrypted resolutions, keyed by agentId.
    private readonly ConcurrentDictionary<string, CloudAgentResolution> _cache = new(StringComparer.Ordinal);

    public async Task RegisterAsync(
        string agentId, byte[] secretBytes, CloudAgentSecretMetadata? metadata, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentNullException.ThrowIfNull(secretBytes);
        if (secretBytes.Length < MinSecretBytes)
        {
            throw new ArgumentException(
                $"a cloud agent secret must be at least {MinSecretBytes} bytes.", nameof(secretBytes));
        }

        var verbs = NormaliseList(metadata?.AllowedVerbs, DefaultVerbs);
        var bases = NormaliseList(metadata?.AllowedBases, DefaultBases);

        // Encode then encrypt (never store plaintext). Keep an independent copy of the bytes for the cache.
        var b64 = Convert.ToBase64String(secretBytes);
        var protectedSecret = protector.Protect(b64);
        var cacheCopy = (byte[])secretBytes.Clone();

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var row = await db.CloudAgentSecrets.FirstOrDefaultAsync(s => s.AgentId == agentId, ct);
        if (row is null)
        {
            row = new CloudAgentSecret { AgentId = agentId, CreatedUtc = DateTime.UtcNow };
            db.CloudAgentSecrets.Add(row);
        }
        row.ProtectedSecret = protectedSecret;
        row.AllowedVerbsCsv = string.Join(",", verbs);
        row.AllowedBasesCsv = string.Join(",", bases);
        row.CloudBoxId = metadata?.CloudBoxId;
        await db.SaveChangesAsync(ct);

        _cache[agentId] = new CloudAgentResolution(cacheCopy, verbs, bases);
    }

    public CloudAgentResolution? TryResolve(string agentId)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return null;
        }
        return _cache.TryGetValue(agentId, out var resolution) ? resolution : null;
    }

    public async Task<CloudAgentResolution?> ResolveAsync(string agentId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return null;
        }

        if (_cache.TryGetValue(agentId, out var cached))
        {
            return cached;
        }

        CloudAgentSecret? row;
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            row = await db.CloudAgentSecrets.AsNoTracking().FirstOrDefaultAsync(s => s.AgentId == agentId, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cloud agent secret lookup failed for '{Agent}'.", agentId);
            return null;
        }

        if (row is null)
        {
            return null;
        }

        byte[] secret;
        try
        {
            var b64 = protector.Unprotect(row.ProtectedSecret);
            secret = Convert.FromBase64String(b64);
        }
        catch (Exception ex)
        {
            // A decrypt/decode failure (e.g. rotated key ring) is a miss, never an exception to the caller.
            logger.LogWarning(ex, "Cloud agent secret for '{Agent}' could not be decrypted.", agentId);
            return null;
        }

        if (secret.Length < MinSecretBytes)
        {
            CryptographicOperations.ZeroMemory(secret);
            return null;
        }

        var resolution = new CloudAgentResolution(secret, SplitCsv(row.AllowedVerbsCsv, DefaultVerbs), SplitCsv(row.AllowedBasesCsv, DefaultBases));
        _cache[agentId] = resolution;
        return resolution;
    }

    public async Task InvalidateAsync(string agentId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return;
        }

        _cache.TryRemove(agentId, out _);

        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.CloudAgentSecrets.Where(s => s.AgentId == agentId).ExecuteDeleteAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not delete cloud agent secret for '{Agent}'.", agentId);
        }
    }

    private static IReadOnlyList<string> NormaliseList(IReadOnlyList<string>? supplied, string[] fallback)
    {
        if (supplied is null)
        {
            return fallback;
        }
        var cleaned = supplied
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return cleaned.Length > 0 ? cleaned : fallback;
    }

    private static IReadOnlyList<string> SplitCsv(string? csv, string[] fallback)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return fallback;
        }
        var parts = csv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return parts.Length > 0 ? parts : fallback;
    }
}
