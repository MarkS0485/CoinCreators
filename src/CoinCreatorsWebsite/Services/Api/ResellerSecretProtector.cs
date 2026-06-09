using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace CoinCreatorsWebsite.Services.Api;

/// <summary>
/// Issues reseller API credentials and protects/unprotects the API secret at rest using ASP.NET
/// DataProtection. The secret must be RECOVERABLE (not a one-way hash) because the HMAC validator
/// needs the plaintext to recompute signatures — so it is encrypted, not hashed. The plaintext is
/// surfaced exactly once at issue/rotation and is never stored.
/// </summary>
public sealed class ResellerSecretProtector
{
    private const string Purpose = "CoinCreatorsWebsite.WhiteLabel.ResellerApiSecret.v1";

    private readonly IDataProtector _protector;

    public ResellerSecretProtector(IDataProtectionProvider provider)
        => _protector = provider.CreateProtector(Purpose);

    /// <summary>A fresh public key id, e.g. <c>ck_3f9a…</c> (URL-safe, ~22 chars of entropy).</summary>
    public static string NewKeyId() => "ck_" + RandomToken(16);

    /// <summary>A fresh high-entropy secret shown to the reseller once, e.g. <c>cs_…</c>.</summary>
    public static string NewSecret() => "cs_" + RandomToken(32);

    /// <summary>Encrypts a plaintext secret for storage in <c>Reseller.ApiSecretProtected</c>.</summary>
    public string Protect(string plaintext) => _protector.Protect(plaintext);

    /// <summary>Decrypts a stored secret back to plaintext for HMAC verification.</summary>
    public string Unprotect(string protectedValue) => _protector.Unprotect(protectedValue);

    private static string RandomToken(int bytes)
    {
        var buffer = RandomNumberGenerator.GetBytes(bytes);
        // Base64url without padding: URL/header-safe.
        return Convert.ToBase64String(buffer)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }
}
