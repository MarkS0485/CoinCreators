using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>A minted artifact URL + the bearer token a box presents to fetch it.</summary>
/// <param name="Url">The absolute artifact URL (portal public base + <c>/forge/artifacts/{name}</c>).</param>
/// <param name="Token">The short-lived bearer token (<c>exp.nonce.sig</c>), presented as <c>Authorization: Bearer</c>.</param>
/// <param name="ExpiresUtc">When the token stops validating.</param>
public sealed record SignedArtifact(string Url, string Token, DateTimeOffset ExpiresUtc);

/// <summary>Why an artifact token failed to validate (<see cref="ArtifactTokenError.None"/> on success).</summary>
public enum ArtifactTokenError
{
    /// <summary>The token validated.</summary>
    None,

    /// <summary>No signing key is configured/available, so nothing can be validated (fail closed).</summary>
    NoKey,

    /// <summary>The token was missing or not in the <c>exp.nonce.sig</c> shape.</summary>
    Malformed,

    /// <summary>The token's expiry is in the past.</summary>
    Expired,

    /// <summary>The signature did not match the artifact name + expiry + nonce.</summary>
    BadSignature,
}

/// <summary>
/// Mints and validates SHORT-LIVED HMAC-signed URLs + bearer tokens for a named build-farm artifact
/// (e.g. <c>forge-agent</c>, <c>base-bundle/&lt;id&gt;</c>). A booting box fetches its agent + base bundle
/// from these URLs; the artifact-serving endpoint validates the token before streaming the file.
///
/// The scheme is HMAC-SHA256 (the same primitive as the reseller API <see cref="Api.Hmac.HmacRequestSigner"/>),
/// signing over the canonical string <c>name + "\n" + expiryUnixSeconds + "\n" + nonce</c>. The token is
/// <c>{expiryUnixSeconds}.{nonceBase64Url}.{signatureBase64Url}</c> and is compared in constant time. The key
/// is resolved from the env var NAME in <see cref="ArtifactOptions.SigningKeyEnvVar"/> at call time and is
/// never logged. No custom crypto is invented.
/// </summary>
public interface IArtifactUrlSigner
{
    /// <summary>
    /// Mint a signed URL + bearer token for <paramref name="name"/> valid for the configured TTL. Returns
    /// null when no signing key is available (fail closed — the caller surfaces a clear error). The
    /// <paramref name="publicBaseUrl"/> is the portal's public base (e.g. <c>https://foundry.example</c>).
    /// </summary>
    SignedArtifact? Mint(string name, string publicBaseUrl);

    /// <summary>
    /// Validate <paramref name="token"/> against <paramref name="name"/>: shape, expiry, then a constant-time
    /// signature check. Never throws; a missing key or malformed token is a typed failure.
    /// </summary>
    ArtifactTokenError Validate(string name, string? token);
}

/// <summary>Default <see cref="IArtifactUrlSigner"/>: HMAC-SHA256 over name+expiry+nonce, base64url token.</summary>
public sealed class ArtifactUrlSigner(IOptionsMonitor<ArtifactOptions> options, TimeProvider clock)
    : IArtifactUrlSigner
{
    /// <summary>The route the minted URL points at (kept in sync with the mapped endpoint in Program.cs).</summary>
    public const string RoutePrefix = "/forge/artifacts/";

    private const int NonceBytes = 16;
    private const int MinTtlMinutes = 1;
    private const int MaxTtlMinutes = 24 * 60;

    public SignedArtifact? Mint(string name, string publicBaseUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicBaseUrl);

        var key = ResolveKey();
        if (key is null)
        {
            return null;
        }

        var opts = options.CurrentValue;
        var ttl = Math.Clamp(opts.TtlMinutes <= 0 ? 15 : opts.TtlMinutes, MinTtlMinutes, MaxTtlMinutes);
        var expires = clock.GetUtcNow().AddMinutes(ttl);
        var expiryUnix = expires.ToUnixTimeSeconds();
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var nonceB64 = Base64Url(nonce);

        var sig = Sign(key, name, expiryUnix, nonceB64);
        CryptographicOperations.ZeroMemory(key);

        var token = $"{expiryUnix}.{nonceB64}.{Base64Url(sig)}";
        var url = $"{publicBaseUrl.TrimEnd('/')}{RoutePrefix}{Uri.EscapeDataString(name)}";
        return new SignedArtifact(url, token, expires);
    }

    public ArtifactTokenError Validate(string name, string? token)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(token))
        {
            return ArtifactTokenError.Malformed;
        }

        var parts = token.Split('.');
        if (parts.Length != 3
            || !long.TryParse(parts[0], out var expiryUnix)
            || !TryBase64Url(parts[2], out var providedSig))
        {
            return ArtifactTokenError.Malformed;
        }

        var key = ResolveKey();
        if (key is null)
        {
            return ArtifactTokenError.NoKey;
        }

        try
        {
            if (DateTimeOffset.FromUnixTimeSeconds(expiryUnix) <= clock.GetUtcNow())
            {
                return ArtifactTokenError.Expired;
            }

            var expected = Sign(key, name, expiryUnix, parts[1]);
            return CryptographicOperations.FixedTimeEquals(providedSig, expected)
                ? ArtifactTokenError.None
                : ArtifactTokenError.BadSignature;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>HMAC-SHA256 over the canonical <c>name\nexpiry\nnonce</c> string.</summary>
    private static byte[] Sign(byte[] key, string name, long expiryUnix, string nonceB64)
    {
        var canonical = $"{name}\n{expiryUnix}\n{nonceB64}";
        return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical));
    }

    /// <summary>
    /// Resolve the signing key from the configured env var NAME. Accepts base64 first (the recommended
    /// 32-byte form), then falls back to raw UTF-8 bytes. Returns null (fail closed) when unset/blank.
    /// </summary>
    private byte[]? ResolveKey()
    {
        var envVar = options.CurrentValue.SigningKeyEnvVar;
        if (string.IsNullOrWhiteSpace(envVar))
        {
            return null;
        }

        var raw = Environment.GetEnvironmentVariable(envVar);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        raw = raw.Trim();
        Span<byte> buffer = stackalloc byte[raw.Length];
        if (Convert.TryFromBase64String(raw, buffer, out var written) && written >= 16)
        {
            return buffer[..written].ToArray();
        }

        return Encoding.UTF8.GetBytes(raw);
    }

    private static string Base64Url(ReadOnlySpan<byte> bytes)
        => Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static bool TryBase64Url(string value, out byte[] bytes)
    {
        bytes = [];
        var s = value.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
            case 1: return false;
            default: break;
        }

        try
        {
            bytes = Convert.FromBase64String(s);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
