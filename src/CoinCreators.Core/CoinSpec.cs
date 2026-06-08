namespace CoinCreators.Core;

/// <summary>
/// A coin recipe: everything needed to generate a coin's source tree. Mirrors the
/// <c>coincreators-recipe/v1</c> JSON (see <c>samples/mvp-moon.json</c>) one-to-one.
/// </summary>
public sealed record CoinSpec(
    CoinIdentity Identity,
    BaseChain Base,
    string BaseVersion,
    string Algorithm,
    long GenesisRewardSatoshis,
    IReadOnlyDictionary<string, NetworkSpec> Networks,
    BrandingSpec? Branding = null)
{
    /// <summary>The three networks the MVP generates, in canonical order.</summary>
    public static readonly IReadOnlyList<string> NetworkOrder = ["main", "testnet", "regtest"];

    /// <summary>The effective branding: explicit recipe overrides layered onto values derived from <see cref="Identity"/>.</summary>
    public ResolvedBranding ResolveBranding() => ResolvedBranding.From(Identity, Branding);
}

/// <summary>Branding and the genesis coinbase inputs that are shared across all networks.</summary>
public sealed record CoinIdentity(
    string Name,
    string Ticker,
    string PszTimestamp,
    string GenesisPubKeyHex);

/// <summary>Optional, all-fields-optional branding overrides from the recipe. Anything omitted is derived from <see cref="CoinIdentity"/>.</summary>
public sealed record BrandingSpec(
    string? BinaryName = null,
    string? BrandName = null,
    string? ConfFileName = null,
    string? DataDirUnix = null,
    string? DataDirOther = null);

/// <summary>
/// The fully-resolved branding values used by the generator. Every field is non-empty: explicit
/// overrides from <see cref="BrandingSpec"/> take precedence, otherwise values are derived from
/// <see cref="CoinIdentity.Name"/>.
/// </summary>
public sealed record ResolvedBranding(
    string BinaryName,
    string BrandName,
    string ConfFileName,
    string DataDirUnix,
    string DataDirOther)
{
    /// <summary>Derives branding from identity, applying any explicit overrides.</summary>
    public static ResolvedBranding From(CoinIdentity identity, BrandingSpec? overrides)
    {
        ArgumentNullException.ThrowIfNull(identity);

        string brandName = Coalesce(overrides?.BrandName, identity.Name);
        string binaryName = Coalesce(overrides?.BinaryName, DeriveBinaryName(identity.Name));
        string confFileName = Coalesce(overrides?.ConfFileName, binaryName + ".conf");
        string dataDirUnix = Coalesce(overrides?.DataDirUnix, "." + binaryName);
        string dataDirOther = Coalesce(overrides?.DataDirOther, brandName);

        return new ResolvedBranding(binaryName, brandName, confFileName, dataDirUnix, dataDirOther);
    }

    /// <summary>Lowercased name with every non-alphanumeric character removed (e.g. "MoonCoin" ⇒ "mooncoin").</summary>
    public static string DeriveBinaryName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var sb = new System.Text.StringBuilder(name.Length);
        foreach (char ch in name)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    private static string Coalesce(string? overrideValue, string derived)
        => string.IsNullOrWhiteSpace(overrideValue) ? derived : overrideValue;
}

/// <summary>Per-network parameters. <see cref="NBits"/> and <see cref="MagicBytes"/> are hex strings.</summary>
public sealed record NetworkSpec(
    uint NTime,
    string NBits,
    string MagicBytes,
    int P2pPort,
    int RpcPort,
    string Bech32Hrp,
    int PubkeyAddressPrefix,
    int ScriptAddressPrefix,
    int SecretKeyPrefix)
{
    /// <summary>Parses <see cref="NBits"/> (e.g. <c>"0x1e0ffff0"</c>) into a compact target.</summary>
    public uint ParseNBits() => ParseHexUInt(NBits);

    /// <summary>Parses <see cref="MagicBytes"/> (8 hex chars) into 4 bytes, most-significant first.</summary>
    public byte[] ParseMagicBytes() => Convert.FromHexString(MagicBytes);

    internal static uint ParseHexUInt(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string trimmed = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
        return Convert.ToUInt32(trimmed, 16);
    }
}
