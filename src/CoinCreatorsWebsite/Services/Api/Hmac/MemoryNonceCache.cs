using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Services.Api.Hmac;

/// <summary>
/// <see cref="INonceCache"/> backed by <see cref="IMemoryCache"/>. Each nonce is retained for the
/// configured lifetime (twice the skew window by default), long enough that any request old enough
/// to have its nonce evicted would already be rejected for clock skew. Ported from Jack.Core.
/// </summary>
public sealed class MemoryNonceCache(IMemoryCache cache, IOptions<HmacOptions> options) : INonceCache
{
    private readonly HmacOptions _options = options.Value;
    private readonly Lock _gate = new();

    /// <inheritdoc/>
    public bool TryRegister(string keyId, string nonce)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(nonce);

        var key = $"cc.nonce::{keyId}::{nonce}";
        var lifetime = _options.NonceLifetime;

        lock (_gate)
        {
            if (cache.TryGetValue(key, out _))
            {
                return false;
            }

            cache.Set(key, true, lifetime);
            return true;
        }
    }
}
