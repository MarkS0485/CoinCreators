using System.ComponentModel.DataAnnotations;

namespace Foundry.Core.Models.Recipe;

/// <summary>
/// The rich aggregate view model the Submit form binds to. It carries EVERY field for every
/// recipe section, grouped as nested plain mutable classes (get/set) so MVC model binding works
/// and each section can be rendered by its own partial. Defaults mirror the canonical samples
/// (see <c>D:\Claude\Forge\samples\mvp-moon.json</c>).
///
/// CONTRACT: feature agents READ this type and bind their section partials to the matching nested
/// type. They must NOT edit this file. The exact property paths are the agreed surface.
/// </summary>
public sealed class CoinRecipeForm
{
    /// <summary>Commercial tier (kept here so the summary column can be set on save).</summary>
    [Display(Name = "Tier")]
    public CoinTier Tier { get; set; } = CoinTier.Demo;

    public IdentitySection Identity { get; set; } = new();

    public CoinTypeSection CoinType { get; set; } = new();

    public BrandingSection Branding { get; set; } = new();

    public NetworksSection Networks { get; set; } = new();

    /// <summary>Genesis coinbase reward, in satoshis. Lives at the recipe root.</summary>
    [Display(Name = "Genesis reward (satoshis)")]
    public long GenesisRewardSatoshis { get; set; } = 5_000_000_000;

    public EconomicsSection Economics { get; set; } = new();

    public DifficultySection Difficulty { get; set; } = new();

    public CheckpointingSection Checkpointing { get; set; } = new();

    public RewardsSection Rewards { get; set; } = new();

    /// <summary>
    /// Optional masternode reward split (Masternode family only). Null/all-default means "use the
    /// base default" and is not emitted. The three percentages must sum to 100 (server-validated;
    /// the form shows a soft client hint). Live for Dash; planned (disabled) for Syscoin.
    /// </summary>
    public MasternodeSection Masternode { get; set; } = new();
}

/// <summary>
/// Masternode reward split (recipe <c>economics.minerRewardPercent</c> / <c>governanceRewardPercent</c>
/// / <c>masternodeRewardPercent</c>). Masternode-family only. Each value is null when left at the base
/// default; when set, the three are expected to sum to 100. Mapping to the recipe is Stage 4  -  this
/// type only carries the form values.
/// </summary>
public sealed class MasternodeSection
{
    [Display(Name = "Miner reward (%)")]
    [Range(0, 100)]
    public int? MinerRewardPercent { get; set; }

    [Display(Name = "Governance reward (%)")]
    [Range(0, 100)]
    public int? GovernanceRewardPercent { get; set; }

    [Display(Name = "Masternode reward (%)")]
    [Range(0, 100)]
    public int? MasternodeRewardPercent { get; set; }
}

/// <summary>Branding and the genesis coinbase inputs shared across all networks.</summary>
public sealed class IdentitySection
{
    [Required]
    [Display(Name = "Coin name")]
    [StringLength(64)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [Display(Name = "Ticker")]
    [StringLength(12)]
    public string Ticker { get; set; } = string.Empty;

    [Display(Name = "Genesis timestamp message")]
    [StringLength(256)]
    public string PszTimestamp { get; set; } = string.Empty;

    /// <summary>Uncompressed genesis pubkey: 130 hex chars, '04'-prefixed.</summary>
    [Display(Name = "Genesis public key (hex)")]
    [StringLength(130)]
    public string GenesisPubKeyHex { get; set; } =
        "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f";
}

/// <summary>The coin family and the base chain / version / hash algorithm it derives from.</summary>
public sealed class CoinTypeSection
{
    [Display(Name = "Coin family")]
    public CoinFamily Family { get; set; } = CoinFamily.Pow;

    [Display(Name = "Base chain")]
    [StringLength(32)]
    public string Base { get; set; } = "Bitcoin";

    [Display(Name = "Base version")]
    [StringLength(32)]
    public string BaseVersion { get; set; } = "v29.1";

    [Display(Name = "Hash algorithm")]
    [StringLength(32)]
    public string Algorithm { get; set; } = "sha256d";
}

/// <summary>
/// Branding. In the wizard these are step 2 and ALL mandatory (the client pre-fills sensible
/// defaults from the coin name, which the user can edit, but none may be left blank).
/// </summary>
public sealed class BrandingSection
{
    [Required]
    [Display(Name = "Binary name")]
    [StringLength(64)]
    public string? BinaryName { get; set; }

    [Required]
    [Display(Name = "Brand name")]
    [StringLength(64)]
    public string? BrandName { get; set; }

    [Required]
    [Display(Name = "Config file name")]
    [StringLength(64)]
    public string? ConfFileName { get; set; }

    [Required]
    [Display(Name = "Data directory (Unix)")]
    [StringLength(64)]
    public string? DataDirUnix { get; set; }

    [Required]
    [Display(Name = "Data directory (other)")]
    [StringLength(64)]
    public string? DataDirOther { get; set; }
}

/// <summary>The three networks the generator emits, in canonical order.</summary>
public sealed class NetworksSection
{
    public NetworkForm Main { get; set; } = new()
    {
        NTime = 1733904000,
        NBits = "0x1e0ffff0",
        MagicBytes = "4d4f4e41",
        P2pPort = 9333,
        RpcPort = 9332,
        Bech32Hrp = "moon",
        PubkeyAddressPrefix = 50,
        ScriptAddressPrefix = 5,
        SecretKeyPrefix = 178,
    };

    public NetworkForm Testnet { get; set; } = new()
    {
        NTime = 1733904000,
        NBits = "0x1e0ffff0",
        MagicBytes = "4d4f4e54",
        P2pPort = 19333,
        RpcPort = 19332,
        Bech32Hrp = "tmoon",
        PubkeyAddressPrefix = 111,
        ScriptAddressPrefix = 196,
        SecretKeyPrefix = 239,
    };

    public NetworkForm Regtest { get; set; } = new()
    {
        NTime = 1733904000,
        NBits = "0x207fffff",
        MagicBytes = "4d4f4e52",
        P2pPort = 19444,
        RpcPort = 19443,
        Bech32Hrp = "rmoon",
        PubkeyAddressPrefix = 111,
        ScriptAddressPrefix = 196,
        SecretKeyPrefix = 239,
    };
}

/// <summary>Per-network parameters. <see cref="NBits"/> / <see cref="MagicBytes"/> are hex strings.</summary>
public sealed class NetworkForm
{
    [Display(Name = "nTime")]
    public long NTime { get; set; }

    [Display(Name = "nBits")]
    [StringLength(16)]
    public string NBits { get; set; } = "0x1e0ffff0";

    [Display(Name = "Magic bytes (8 hex)")]
    [StringLength(8)]
    public string MagicBytes { get; set; } = string.Empty;

    [Display(Name = "P2P port")]
    public int P2pPort { get; set; }

    [Display(Name = "RPC port")]
    public int RpcPort { get; set; }

    [Display(Name = "Bech32 HRP")]
    [StringLength(32)]
    public string Bech32Hrp { get; set; } = string.Empty;

    [Display(Name = "Pubkey address prefix")]
    public int PubkeyAddressPrefix { get; set; }

    [Display(Name = "Script address prefix")]
    public int ScriptAddressPrefix { get; set; }

    [Display(Name = "Secret key prefix")]
    public int SecretKeyPrefix { get; set; }
}

/// <summary>Optional money/timing knobs (recipe <c>economics</c> block). Null keeps the base value.</summary>
public sealed class EconomicsSection
{
    [Display(Name = "Block target spacing (seconds)")]
    public int? BlockTargetSpacingSeconds { get; set; }

    [Display(Name = "Subsidy halving interval (blocks)")]
    public int? SubsidyHalvingIntervalBlocks { get; set; }

    [Display(Name = "Initial block reward (satoshis)")]
    public long? InitialBlockRewardSatoshis { get; set; }

    [Display(Name = "Max money (satoshis)")]
    public long? MaxMoneySatoshis { get; set; }
}

/// <summary>Optional retarget/difficulty knobs (recipe <c>difficulty</c> block).</summary>
public sealed class DifficultySection
{
    [Display(Name = "PoW target timespan (seconds)")]
    public int? PowTargetTimespanSeconds { get; set; }

    [Display(Name = "Allow min-difficulty blocks")]
    public bool? AllowMinDifficultyBlocks { get; set; }

    [Display(Name = "No retargeting")]
    public bool? NoRetargeting { get; set; }
}

/// <summary>Optional checkpointing (recipe <c>checkpointing</c> block).</summary>
public sealed class CheckpointingSection
{
    public List<CheckpointForm> Static { get; set; } = new();

    [Display(Name = "Max reorg depth")]
    public int? MaxReorgDepth { get; set; }

    /// <summary>
    /// Opt-in auto-anchoring. A brand-new coin has no chain to checkpoint yet, so when enabled the
    /// build mines the chain to ~1000 blocks (plus coinbase maturity), then bakes up to
    /// <see cref="AutoAnchorCount"/> checkpoints at random heights into the generated daemon. Honoured
    /// by the build pipeline (recipe directive <c>checkpointing.autoAnchor</c>); implies a longer build.
    /// </summary>
    [Display(Name = "Auto-anchor checkpoints after 1000 blocks")]
    public bool EnableAutoAnchor { get; set; }

    [Display(Name = "Number of auto-anchored checkpoints")]
    [Range(1, 3)]
    public int AutoAnchorCount { get; set; } = 3;
}

/// <summary>One hardcoded checkpoint: a height pinned to a known block hash.</summary>
public sealed class CheckpointForm
{
    [Display(Name = "Height")]
    public int Height { get; set; }

    [Display(Name = "Block hash")]
    [StringLength(64)]
    public string Hash { get; set; } = string.Empty;
}

/// <summary>Optional reward modifiers (recipe <c>rewards</c> block).</summary>
public sealed class RewardsSection
{
    public LotteryForm Lottery { get; set; } = new();
}

/// <summary>Tier-2 "lottery"/"bingo" bonus: every <c>OneIn</c> blocks multiplies the subsidy.</summary>
public sealed class LotteryForm
{
    [Display(Name = "Enable lottery blocks")]
    public bool Enabled { get; set; }

    [Display(Name = "One in")]
    public int OneIn { get; set; } = 100;

    [Display(Name = "Bonus multiplier")]
    public int BonusMultiplier { get; set; } = 10;
}
