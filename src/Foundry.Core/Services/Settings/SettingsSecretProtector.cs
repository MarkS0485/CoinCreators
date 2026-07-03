using Microsoft.AspNetCore.DataProtection;

namespace Foundry.Core.Services.Settings;

/// <summary>
/// Protects/unprotects secret <c>AppSetting</c> values at rest using ASP.NET DataProtection. Like the
/// reseller API secret, settings secrets (the SMTP token, an optional GitHub PAT override) must be
/// RECOVERABLE  -  the SMTP client and the <c>gh</c> CLI need the plaintext  -  so they are encrypted, not
/// hashed. Mirrors <see cref="Foundry.Core.Services.Api.ResellerSecretProtector"/> exactly, with a
/// distinct purpose string so the two key rings never cross.
/// </summary>
public sealed class SettingsSecretProtector
{
    private const string Purpose = "Foundry.Core.Settings.AppSetting.v1";

    private readonly IDataProtector _protector;

    public SettingsSecretProtector(IDataProtectionProvider provider)
        => _protector = provider.CreateProtector(Purpose);

    /// <summary>Encrypts a plaintext secret for storage in <c>AppSetting.Value</c>.</summary>
    public string Protect(string plaintext) => _protector.Protect(plaintext);

    /// <summary>Decrypts a stored secret back to plaintext for the consumer (SMTP/gh).</summary>
    public string Unprotect(string protectedValue) => _protector.Unprotect(protectedValue);
}
