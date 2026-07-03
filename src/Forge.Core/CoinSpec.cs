namespace Forge.Core;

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
    BrandingSpec? Branding = null,
    EconomicsSpec? Economics = null,
    DifficultySpec? Difficulty = null,
    CheckpointingSpec? Checkpointing = null,
    RewardsSpec? Rewards = null,
    MasternodeSpec? Masternode = null)
{
    /// <summary>The three networks the MVP generates, in canonical order.</summary>
    public static readonly IReadOnlyList<string> NetworkOrder = ["main", "testnet", "regtest"];

    /// <summary>The effective branding: explicit recipe overrides layered onto values derived from <see cref="Identity"/>.</summary>
    public ResolvedBranding ResolveBranding() => ResolvedBranding.From(Identity, Branding);
}

/// <summary>
/// Optional money/timing knobs (recipe <c>economics</c> block). Anything left null keeps the base's
/// value. Each generator maps these neutral names onto its base's identifiers (e.g. block spacing is
/// <c>consensus.nPowTargetSpacing</c> on Bitcoin/Dash/Ravencoin, <c>consensus.nTargetSpacing</c> on PIVX)
/// and patches the per-network chainparams region (and <c>GetBlockSubsidy</c>/<c>GetBlockValue</c> for reward).
/// </summary>
public sealed record EconomicsSpec(
    int? BlockTargetSpacingSeconds = null,
    int? SubsidyHalvingIntervalBlocks = null,
    long? InitialBlockRewardSatoshis = null,
    long? MaxMoneySatoshis = null);

/// <summary>Optional retarget/difficulty knobs (recipe <c>difficulty</c> block).</summary>
public sealed record DifficultySpec(
    int? PowTargetTimespanSeconds = null,
    bool? AllowMinDifficultyBlocks = null,
    bool? NoRetargeting = null);

/// <summary>One hardcoded checkpoint: a height pinned to a known block hash.</summary>
public sealed record CheckpointSpec(int Height, string Hash);

/// <summary>
/// Optional checkpointing (recipe <c>checkpointing</c> block): a list of static checkpoints and/or a
/// maximum reorganisation depth beyond which blocks are treated as final (Dash/PIVX expose
/// <c>nMaxReorganizationDepth</c>).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="AutoAnchor"/> is a build-time DIRECTIVE, not a chainparams value the engine itself can
/// emit: a freshly generated coin has no chain yet, so there are no real block hashes to pin. When set,
/// the engine surfaces the directive (and <see cref="AutoAnchorCount"/>) to the build box via
/// <c>forge-build.json</c> in the generated tree; the build box mines a throwaway chain with the real
/// compiled daemon, captures real <c>height->hash</c> pairs, merges them into the recipe's
/// <see cref="Static"/> list and re-generates so this same emitter bakes them in. Mining a fake chain in
/// C# would diverge from the daemon's consensus and brick the coin, so it MUST happen on the real daemon.
/// </para>
/// <para>Backward-compatible: a recipe with no <c>autoAnchor</c> key parses to <c>false</c>/<c>3</c>.</para>
/// </remarks>
public sealed record CheckpointingSpec(
    IReadOnlyList<CheckpointSpec> Static,
    int? MaxReorgDepth = null,
    bool AutoAnchor = false,
    int AutoAnchorCount = 3);

/// <summary>
/// Tier-2 "lottery"/"bingo" blocks (recipe <c>rewards.lottery</c>): a deterministic bonus applied when
/// the previous block hash (a consensus-safe seed every node agrees on) selects a lucky block  -  i.e.
/// <c>prevHash % OneIn == 0</c> multiplies the subsidy by <see cref="BonusMultiplier"/>.
/// </summary>
public sealed record LotterySpec(
    bool Enabled = false,
    int OneIn = 100,
    int BonusMultiplier = 10);

/// <summary>Optional reward modifiers (recipe <c>rewards</c> block).</summary>
public sealed record RewardsSpec(LotterySpec? Lottery = null);

/// <summary>
/// Optional masternode-specific knobs (recipe <c>masternode</c> block). Dash-only. Currently carries
/// the configurable block-reward split between miner, governance/treasury and masternodes.
/// </summary>
public sealed record MasternodeSpec(RewardSplitSpec? RewardSplit = null);

/// <summary>
/// A configurable masternode reward split (recipe <c>masternode.rewardSplit</c>). The three percentages
/// MUST sum to 100. They map onto Dash's two v20 reward expressions in <c>src/validation.cpp</c>: the
/// governance/treasury share (<c>nSubsidy * {gov} / 100</c>) and the masternode share of the remaining
/// block portion (<c>blockValue * {mn} / ({mn} + {miner})</c>); the miner gets the remainder. The Dash
/// defaults (gov=20, mn=60, miner=20) reproduce the stock <c>/5</c> and <c>* 3 / 4</c> exactly.
/// </summary>
public sealed record RewardSplitSpec(int MinerPercent, int GovernancePercent, int MasternodePercent);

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

    /// <summary>Lowercased name with every non-alphanumeric character removed (e.g. "MoonCoin" => "mooncoin").</summary>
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
    int SecretKeyPrefix,
    IReadOnlyList<string>? SeedNodes = null)
{
    /// <summary>Configured seed nodes for this network (host or host:port; IPv4 or DNS name).
    /// Empty when the recipe sets none  -  generators then clear the base chain's compiled-in seeds.
    /// When non-empty, generators inject these as the network's seeds so a fresh chain can
    /// bootstrap (e.g. the build server that runs test wallets).</summary>
    public IReadOnlyList<string> Seeds => SeedNodes ?? [];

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
