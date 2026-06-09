namespace CoinCreatorsWebsite.Services.Api.Hmac;

/// <summary>The signing key + the resolved reseller identity for a given API key id.</summary>
/// <param name="KeyBytes">The reseller's HMAC secret as UTF-8 bytes.</param>
/// <param name="ResellerId">The internal <c>Reseller.Id</c> the key belongs to.</param>
/// <param name="OwnerUserId">The ASP.NET Identity user id the reseller account is tied to.</param>
public sealed record HmacKeyMaterial(byte[] KeyBytes, int ResellerId, string OwnerUserId);

/// <summary>Resolves the shared HMAC key (and reseller identity) for a public API key id.</summary>
public interface IHmacKeyResolver
{
    /// <summary>
    /// Returns the key material for an active reseller's <paramref name="keyId"/>, or
    /// <see langword="null"/> when the key id is unknown or the reseller is inactive.
    /// </summary>
    Task<HmacKeyMaterial?> ResolveAsync(string keyId, CancellationToken cancellationToken);
}
