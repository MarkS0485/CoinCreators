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
    IReadOnlyDictionary<string, NetworkSpec> Networks)
{
    /// <summary>The three networks the MVP generates, in canonical order.</summary>
    public static readonly IReadOnlyList<string> NetworkOrder = ["main", "testnet", "regtest"];
}

/// <summary>Branding and the genesis coinbase inputs that are shared across all networks.</summary>
public sealed record CoinIdentity(
    string Name,
    string Ticker,
    string PszTimestamp,
    string GenesisPubKeyHex);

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
