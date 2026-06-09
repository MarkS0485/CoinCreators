using System.Security.Cryptography;
using System.Text;

namespace CoinCreatorsWebsite.Services.Api.Hmac;

/// <summary>
/// HMAC-SHA256 signer over the canonical request. Used by clients (and the verification harness)
/// to produce the <c>X-CC-Signature</c> envelope. Ported from Jack.Core's <c>HmacRequestSigner</c>.
/// </summary>
public static class HmacRequestSigner
{
    /// <summary>Produces the signature envelope for <paramref name="parts"/> using the reseller's <paramref name="key"/>.</summary>
    public static HmacSignature Sign(
        ReadOnlySpan<byte> key, HmacRequestParts parts, string keyId, long unixTimestamp, string nonce)
    {
        if (key.IsEmpty)
        {
            throw new ArgumentException("Signing key must not be empty.", nameof(key));
        }

        ArgumentNullException.ThrowIfNull(parts);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(nonce);

        var canonical = HmacCanonicalRequest.Build(
            parts.Method, parts.Path, parts.Query, parts.Body.Span, unixTimestamp, nonce, keyId);

        var signature = Compute(key, canonical);
        return new HmacSignature(keyId, unixTimestamp, nonce, Convert.ToBase64String(signature));
    }

    /// <summary>Raw HMAC-SHA256 of a canonical string under a key (lower-level helper, shared with the validator).</summary>
    public static byte[] Compute(ReadOnlySpan<byte> key, string canonical)
    {
        var bytes = Encoding.UTF8.GetBytes(canonical);
        Span<byte> mac = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(key, bytes, mac);
        return mac.ToArray();
    }
}
