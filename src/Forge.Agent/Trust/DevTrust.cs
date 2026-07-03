using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Forge.Agent;

/// <summary>
/// TLS trust policy for the agent's outbound WSS dial. Production behaviour is unchanged  -  a server
/// certificate that validates against the OS trust store is accepted. In addition, the agent intrinsically
/// trusts <b>one</b> specific self-signed DEV portal certificate by pinning its SHA256 thumbprint, so a
/// freshly-provisioned box trusts the dev portal's endpoint with no per-box CA install.
/// <para>
/// The pin only <b>adds</b> trust for that one cert (nobody else holds its key); it never matches a real
/// CA-issued certificate, so it cannot weaken production validation, and there is no "accept any cert" path.
/// The pinned thumbprint comes from the embedded <c>Trust/portal-dev-ca.crt</c>, or  -  to allow rotation
/// without recompiling  -  from the <c>FORGE_DEV_CERT_SHA256</c> environment variable, which replaces it when set.
/// </para>
/// </summary>
internal static class DevTrust
{
    /// <summary>Optional override: a SHA256 thumbprint (hex, no colons) that replaces the embedded pin.</summary>
    private const string OverrideEnvVar = "FORGE_DEV_CERT_SHA256";

    /// <summary>Logical embedded-resource name for the public DEV trust anchor (RootNamespace + folder + file).</summary>
    private const string ResourceName = "Forge.Agent.Trust.portal-dev-ca.crt";

    /// <summary>
    /// The pinned dev-cert SHA256 thumbprint as upper-case hex (no separators), or <c>null</c> when neither the
    /// override env var nor the embedded resource yields one  -  in which case only OS-chain validation applies.
    /// Computed once, lazily.
    /// </summary>
    private static readonly string? PinnedThumbprint = ResolvePinnedThumbprint();

    /// <summary>
    /// The <see cref="RemoteCertificateValidationCallback"/> wired onto the ClientWebSocket. Returns true when the
    /// OS chain is clean, or when the presented leaf certificate's SHA256 thumbprint matches the pin.
    /// </summary>
    public static bool ValidateServerCertificate(
        object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors sslPolicyErrors)
    {
        // Production path: a certificate that validates against the OS trust store is always accepted.
        if (sslPolicyErrors == SslPolicyErrors.None)
        {
            return true;
        }

        // Dev path: accept iff the presented cert's SHA256 thumbprint exactly matches the pin.
        if (PinnedThumbprint is null || certificate is null)
        {
            return false;
        }

        string presented = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));

        // Ordinal compare of two fixed-length hex strings; case-insensitive. No early-exit length-leak concern  -
        // both operands are 64-char SHA256 hex, and a thumbprint is not a secret.
        return string.Equals(presented, PinnedThumbprint, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolvePinnedThumbprint()
    {
        // Override wins, so the dev cert can be rotated on a box without recompiling the agent.
        string? overrideHex = Environment.GetEnvironmentVariable(OverrideEnvVar);
        if (!string.IsNullOrWhiteSpace(overrideHex))
        {
            string cleaned = overrideHex.Replace(":", string.Empty, StringComparison.Ordinal).Trim();
            return cleaned.Length > 0 ? cleaned.ToUpperInvariant() : null;
        }

        return EmbeddedThumbprint();
    }

    /// <summary>Loads the embedded public DEV cert and returns its SHA256 thumbprint (upper-case hex), or null if absent.</summary>
    private static string? EmbeddedThumbprint()
    {
        using Stream? stream = typeof(DevTrust).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            return null; // no embedded anchor  -  fall back to OS-chain-only validation
        }

        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        using var cert = X509CertificateLoader.LoadCertificate(ms.ToArray());
        return Convert.ToHexString(SHA256.HashData(cert.RawData));
    }
}
