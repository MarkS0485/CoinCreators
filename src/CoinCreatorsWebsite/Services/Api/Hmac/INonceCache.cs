namespace CoinCreatorsWebsite.Services.Api.Hmac;

/// <summary>Tracks single-use nonces per key id so a captured request cannot be replayed.</summary>
public interface INonceCache
{
    /// <summary>
    /// Atomically records <paramref name="nonce"/> for <paramref name="keyId"/>.
    /// Returns <see langword="true"/> if newly registered, <see langword="false"/> if already seen.
    /// </summary>
    bool TryRegister(string keyId, string nonce);
}
