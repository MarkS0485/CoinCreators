using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Services.Api.Hmac;

/// <summary>The result of validating an HMAC-signed request.</summary>
/// <param name="Error">The failure category (<see cref="HmacError.None"/> on success).</param>
/// <param name="Key">The resolved reseller key material (only set on success).</param>
public sealed record HmacValidationResult(HmacError Error, HmacKeyMaterial? Key)
{
    public bool Succeeded => Error == HmacError.None;
}

/// <summary>
/// Validates incoming HMAC-signed requests: resolves the reseller key, rejects requests outside the
/// skew window, verifies the signature in constant time, then consumes the nonce so a verified
/// request cannot be replayed. Ported/adapted from Jack.Core's <c>HmacRequestValidator</c>.
/// </summary>
public sealed class HmacRequestValidator(
    IHmacKeyResolver keyResolver,
    INonceCache nonceCache,
    TimeProvider clock,
    IOptions<HmacOptions> options)
{
    private readonly HmacOptions _options = options.Value;

    /// <summary>Validates <paramref name="parts"/> against the supplied <paramref name="signature"/> envelope.</summary>
    public async Task<HmacValidationResult> ValidateAsync(
        HmacRequestParts parts, HmacSignature signature, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(signature);

        if (string.IsNullOrWhiteSpace(signature.KeyId)
            || string.IsNullOrWhiteSpace(signature.Nonce)
            || string.IsNullOrWhiteSpace(signature.SignatureBase64))
        {
            return new HmacValidationResult(HmacError.MissingHeaders, null);
        }

        var skewSeconds = (long)_options.MaxClockSkew.TotalSeconds;

        var material = await keyResolver.ResolveAsync(signature.KeyId, cancellationToken).ConfigureAwait(false);
        if (material is null || material.KeyBytes.Length == 0)
        {
            return new HmacValidationResult(HmacError.UnknownKey, null);
        }

        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (Math.Abs(now - signature.UnixTimestamp) > skewSeconds)
        {
            return new HmacValidationResult(HmacError.Skew, null);
        }

        if (!TryDecodeSignature(signature.SignatureBase64, out var provided))
        {
            return new HmacValidationResult(HmacError.InvalidSignature, null);
        }

        var canonical = HmacCanonicalRequest.Build(
            parts.Method, parts.Path, parts.Query, parts.Body.Span,
            signature.UnixTimestamp, signature.Nonce, signature.KeyId);

        var expected = HmacRequestSigner.Compute(material.KeyBytes, canonical);
        if (!CryptographicOperations.FixedTimeEquals(provided, expected))
        {
            return new HmacValidationResult(HmacError.InvalidSignature, null);
        }

        // Consume the nonce only after the signature is proven valid so unauthenticated traffic
        // cannot exhaust the replay cache.
        if (!nonceCache.TryRegister(signature.KeyId, signature.Nonce))
        {
            return new HmacValidationResult(HmacError.Replay, null);
        }

        return new HmacValidationResult(HmacError.None, material);
    }

    private static bool TryDecodeSignature(string base64, out byte[] value)
    {
        value = [];
        Span<byte> buffer = stackalloc byte[HMACSHA256.HashSizeInBytes];
        if (!Convert.TryFromBase64String(base64, buffer, out var written) || written != buffer.Length)
        {
            return false;
        }

        value = buffer.ToArray();
        return true;
    }
}
