using Foundry.Core.Data;
using Foundry.Core.Models.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;

namespace Foundry.Core.Services.Settings;

/// <summary>
/// DB-backed runtime settings store. Reads the <c>AppSetting</c> table into a cached dictionary
/// (invalidated via a <see cref="CancellationChangeToken"/> on every write) and exposes typed getters.
///
/// Resolution order for any key:
///   1. the DB value (operator-edited, authoritative once set);
///   2. fall back to <see cref="IConfiguration"/> / environment variable, so env-only secrets such as
///      <c>GH_TOKEN</c> and Forge agent secrets still resolve and any seed gap is covered.
///
/// Secret keys are stored DataProtection-encrypted; <see cref="GetSecret"/> auto-unprotects.
///
/// Scoped (it uses <see cref="AppDbContext"/>). NEVER inject into a singleton  -  resolve a fresh scope.
/// The cache + change token are shared singletons (IMemoryCache), so writes from any scope are seen by all.
/// </summary>
public sealed class SettingsService(
    AppDbContext db,
    IMemoryCache cache,
    IConfiguration configuration,
    SettingsSecretProtector protector,
    ILogger<SettingsService> logger)
{
    private const string CacheKey = "Foundry.Core.Settings.Snapshot";

    // Shared across all scopes via the singleton IMemoryCache: the token instance lives in the cache
    // entry, and a write cancels it to evict the snapshot and trip every IOptionsMonitor change token.
    private static readonly object TokenSourceGate = new();

    /// <summary>
    /// The change token that fires whenever any setting is written. Consumed by the
    /// <c>IOptionsChangeTokenSource</c>s so <c>IOptionsMonitor.CurrentValue</c> re-binds on edit.
    /// </summary>
    // CA2000: the CTS is owned by the IMemoryCache entry (see InvalidateCache  -  it is cancelled but
    // deliberately NOT disposed to avoid an ObjectDisposedException race in the options-bind path, then
    // reclaimed by GC). This accessor returns its token; it does not own the source's lifetime.
#pragma warning disable CA2000
    public IChangeToken GetChangeToken() => new CancellationChangeToken(CurrentTokenSource().Token);
#pragma warning restore CA2000

    private CancellationTokenSource CurrentTokenSource()
    {
        lock (TokenSourceGate)
        {
            if (cache.TryGetValue<CancellationTokenSource>(CacheKey + ":cts", out var cts) && cts is not null)
            {
                return cts;
            }
            var fresh = new CancellationTokenSource();
            cache.Set(CacheKey + ":cts", fresh);
            return fresh;
        }
    }

    private void InvalidateCache()
    {
        lock (TokenSourceGate)
        {
            cache.Remove(CacheKey);
            if (cache.TryGetValue<CancellationTokenSource>(CacheKey + ":cts", out var cts) && cts is not null)
            {
                cache.Remove(CacheKey + ":cts");
                cts.Cancel();   // trips the snapshot's CancellationChangeToken + every options change token
                // NB: do NOT Dispose() here. A consumer may be between reading .Token and registering a
                // callback; disposing would throw ObjectDisposedException into the options-bind path. A
                // cancelled-but-undisposed source registers callbacks safely (fires immediately) and is
                // reclaimed by GC once unreferenced.
            }
        }
    }

    /// <summary>Loads (or returns the cached) raw DB snapshot: key -> (value, isSecret).</summary>
    private IReadOnlyDictionary<string, (string? Value, bool IsSecret)> Snapshot()
    {
        if (cache.TryGetValue<IReadOnlyDictionary<string, (string?, bool)>>(CacheKey, out var cached) && cached is not null)
        {
            return cached;
        }

        var rows = db.Set<AppSetting>().AsNoTracking().ToList();
        var dict = rows.ToDictionary(
            r => r.Key,
            r => (r.Value, r.IsSecret),
            StringComparer.OrdinalIgnoreCase);

        var entry = cache.CreateEntry(CacheKey);
        entry.Value = dict;
#pragma warning disable CA2000 // CTS lifetime is cache-owned and deliberately not disposed here (see GetChangeToken / InvalidateCache).
        entry.AddExpirationToken(new CancellationChangeToken(CurrentTokenSource().Token));
#pragma warning restore CA2000
        entry.Dispose(); // commits the entry

        return dict;
    }

    /// <summary>The raw stored value for a key, or <c>null</c>. Does NOT unprotect secrets.</summary>
    private string? Raw(string key, out bool isSecret)
    {
        if (Snapshot().TryGetValue(key, out var hit))
        {
            isSecret = hit.IsSecret;
            return hit.Value;
        }
        isSecret = false;
        return null;
    }

    // ---- Typed getters (DB -> config/env fallback) ----

    /// <summary>Plain (non-secret) value: DB first, then <c>IConfiguration[key]</c> / env var.</summary>
    public string? Get(string key)
    {
        var raw = Raw(key, out var isSecret);
        if (raw is not null)
        {
            return isSecret ? TryUnprotect(key, raw) : raw;
        }
        return configuration[key] ?? Environment.GetEnvironmentVariable(EnvName(key));
    }

    public string GetOrDefault(string key, string fallback)
    {
        var v = Get(key);
        return string.IsNullOrWhiteSpace(v) ? fallback : v;
    }

    public bool GetBool(string key, bool fallback = false)
        => bool.TryParse(Get(key), out var b) ? b : fallback;

    public int GetInt(string key, int fallback)
        => int.TryParse(Get(key), out var i) ? i : fallback;

    /// <summary>A secret value, auto-unprotected. DB (encrypted) first, then config/env fallback (plain).</summary>
    public string? GetSecret(string key)
    {
        var raw = Raw(key, out var isSecret);
        if (raw is not null)
        {
            return isSecret ? TryUnprotect(key, raw) : raw;
        }
        // Env-only secrets (e.g. GH_TOKEN) live unprotected in the environment.
        return configuration[key] ?? Environment.GetEnvironmentVariable(EnvName(key));
    }

    /// <summary>True when a DB row exists for the key with a non-empty stored value.</summary>
    public bool HasDbValue(string key)
        => Snapshot().TryGetValue(key, out var hit) && !string.IsNullOrEmpty(hit.Value);

    // ---- Writer ----

    /// <summary>
    /// Upsert a setting by <see cref="AppSetting.Key"/>. When <paramref name="isSecret"/> is true the
    /// value is DataProtection-protected before storage. Stamps audit fields and invalidates the cache
    /// (which trips the change token so live options re-bind).
    /// </summary>
    public async Task SetAsync(string key, string? value, bool isSecret, string? userId, CancellationToken ct = default)
    {
        var stored = isSecret && !string.IsNullOrEmpty(value) ? protector.Protect(value) : value;

        var existing = await db.Set<AppSetting>().FirstOrDefaultAsync(s => s.Key == key, ct);
        if (existing is null)
        {
            db.Set<AppSetting>().Add(new AppSetting
            {
                Key = key,
                Value = stored,
                IsSecret = isSecret,
                UpdatedUtc = DateTime.UtcNow,
                UpdatedByUserId = userId,
            });
        }
        else
        {
            existing.Value = stored;
            existing.IsSecret = isSecret;
            existing.UpdatedUtc = DateTime.UtcNow;
            existing.UpdatedByUserId = userId;
        }

        await db.SaveChangesAsync(ct);
        InvalidateCache();
    }

    /// <summary>The dotted key as a double-underscore env-var name (e.g. <c>Email:Password</c> -> <c>Email__Password</c>).</summary>
    private static string EnvName(string key) => key.Replace(":", "__");

    private string? TryUnprotect(string key, string protectedValue)
    {
        try
        {
            return protector.Unprotect(protectedValue);
        }
        catch (Exception ex)
        {
            // A key-ring change would make an old blob undecryptable. Don't throw into a request/options
            // bind  -  log and treat the secret as unset so the consumer falls back / fails clearly.
            logger.LogWarning(ex, "Could not unprotect setting {Key}; treating as unset.", key);
            return null;
        }
    }
}
