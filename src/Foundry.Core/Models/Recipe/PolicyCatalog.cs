using System;
using System.Collections.Generic;

namespace Foundry.Core.Models.Recipe;

/// <summary>
/// Policy for a single editable numeric (or boolean/list) knob on a base:
/// whether the engine actually applies it (<see cref="Capable"/>), and  -  for numeric knobs  -  an
/// inclusive soft "safe" range. A <c>null</c> bound means unbounded on that side; both bounds null
/// (the default) means no safe range is defined for this knob (e.g. booleans/lists).
/// </summary>
/// <param name="Capable">True when the engine for this base/family actually applies this knob (hard).</param>
/// <param name="SafeMin">Inclusive lower bound of the soft safe range, or null for "no lower bound".</param>
/// <param name="SafeMax">Inclusive upper bound of the soft safe range, or null for "no upper bound".</param>
/// <param name="Unit">Human label for the value's unit (e.g. <c>seconds</c>, <c>blocks</c>, <c>satoshis</c>); null when not applicable.</param>
/// <param name="Planned">
/// True when the knob is exposed in policy but NOT yet patched by the engine  -  "planned / needs engine
/// support". The matrix page surfaces this so users know the value is captured but not yet applied. Most
/// knobs are wired (false); the masternode reward-split knobs are planned (Tier-2 consensus  -  see
/// <see cref="PolicyCatalog.RewardSplitKeys"/>).
/// </param>
public sealed record KnobPolicy(
    bool Capable,
    long? SafeMin = null,
    long? SafeMax = null,
    string? Unit = null,
    bool Planned = false)
{
    /// <summary>True when a safe range is defined (at least one bound is set)  -  only meaningful for numeric knobs.</summary>
    public bool HasSafeRange => SafeMin.HasValue || SafeMax.HasValue;
}

/// <summary>
/// Compatibility of an optional feature with a base/family: whether it is allowed (hard), and  -  when
/// forbidden, and informatively when allowed  -  a human <see cref="Reason"/> shown on the matrix page.
/// </summary>
/// <param name="Allowed">True when the optional feature may be selected on this base/family.</param>
/// <param name="Reason">Why it is forbidden (or an advisory note when allowed); null when there is nothing to say.</param>
public sealed record FeaturePolicy(
    bool Allowed,
    string? Reason = null);

/// <summary>
/// The full policy for one base: its name and <see cref="CoinFamily"/>, the per-knob
/// <see cref="KnobPolicy"/> map and the per-feature <see cref="FeaturePolicy"/> map, both keyed by the
/// stable string field keys shared with later stages (form JS, validator, matrix page). Plain
/// properties + dictionaries so it serializes cleanly with System.Text.Json.
/// </summary>
public sealed class BasePolicy
{
    /// <summary>Base chain name (matches <see cref="BaseInfo.Name"/> / the recipe <c>base</c> field).</summary>
    public string BaseName { get; init; } = string.Empty;

    /// <summary>The family this base belongs to (capability is assigned by family).</summary>
    public CoinFamily Family { get; init; }

    /// <summary>Per-knob policy, keyed by stable field key (e.g. <c>economics.maxMoneySatoshis</c>).</summary>
    public IReadOnlyDictionary<string, KnobPolicy> Knobs { get; init; } =
        new Dictionary<string, KnobPolicy>();

    /// <summary>Per-feature compatibility, keyed by stable feature key (e.g. <c>rewards.lottery</c>).</summary>
    public IReadOnlyDictionary<string, FeaturePolicy> Features { get; init; } =
        new Dictionary<string, FeaturePolicy>();
}

/// <summary>
/// Website-owned policy layer  -  the single source of truth for, per coin base:
/// (1) <b>capability</b>  -  does the engine actually apply a given knob? (hard, sourced from the
/// engine's documented capability matrix and assigned by <see cref="CoinFamily"/>);
/// (2) <b>compatibility</b>  -  is an optional feature forbidden on this base/family? (hard);
/// (3) <b>safe bounds</b>  -  for editable numeric knobs, an inclusive <c>[min,max]</c> safe range;
/// values outside are "unsafe" (allowed later for a surcharge  -  out of scope here).
///
/// <para><b>Provenance &amp; tunability.</b> Capability is transcribed from the engine (Forge) capability
/// matrix and is authoritative. The safe-bound numbers and the lottery compatibility calls below are
/// a first-cut policy owned by the website  -  deliberately conservative and freely tunable; they are NOT
/// engine guarantees. First-cut safe ranges (inclusive):
/// blockTargetSpacingSeconds [15,1200]; subsidyHalvingIntervalBlocks [10000,10500000];
/// initialBlockRewardSatoshis [1,100000000000] (1 sat ... 1000 coins);
/// maxMoneySatoshis [100000000000,2100000000000000] (1000 ... 21,000,000 coins);
/// powTargetTimespanSeconds [3600,2419200] (1h ... 4 weeks); maxReorgDepth [6,1000000];
/// rewards.lottery.oneIn [20,100000]; rewards.lottery.bonusMultiplier [2,100].
/// Lottery compatibility: allowed (experimental) on Pow/Token; forbidden on Masternode/Pos (reward-split conflicts).</para>
///
/// <para>Bases resolve to a family via <see cref="BaseCatalog"/> (not duplicated here); every base in the
/// same family shares the same policy. The API is shaped for the later consumers (form gating, pricing,
/// server-side validation, and the public matrix page).</para>
/// </summary>
public static class PolicyCatalog
{
    // ---- Stable field keys (shared verbatim with form JS, the validator and the matrix page) ----

    /// <summary>Stable field/feature keys. Treat these as a wire contract  -  do not rename.</summary>
    public static class Keys
    {
        public const string BlockTargetSpacingSeconds = "economics.blockTargetSpacingSeconds";
        public const string SubsidyHalvingIntervalBlocks = "economics.subsidyHalvingIntervalBlocks";
        public const string InitialBlockRewardSatoshis = "economics.initialBlockRewardSatoshis";
        public const string MaxMoneySatoshis = "economics.maxMoneySatoshis";

        public const string PowTargetTimespanSeconds = "difficulty.powTargetTimespanSeconds";
        public const string AllowMinDifficultyBlocks = "difficulty.allowMinDifficultyBlocks";
        public const string NoRetargeting = "difficulty.noRetargeting";

        public const string MaxReorgDepth = "checkpointing.maxReorgDepth";
        public const string CheckpointingStatic = "checkpointing.static";

        public const string LotteryOneIn = "rewards.lottery.oneIn";
        public const string LotteryBonusMultiplier = "rewards.lottery.bonusMultiplier";

        // Masternode reward split (Masternode family only). The three MUST sum to 100  -  a composite
        // constraint enforced by the later PolicyValidator stage, not here. PLANNED / needs engine
        // support: the engine does not yet patch the Dash/Syscoin reward split (Tier-2 consensus).
        // See <see cref="PolicyCatalog.RewardSplitKeys"/>.

        /// <summary>Miner share of the block reward, percent. Masternode-only; planned (not yet engine-wired).</summary>
        public const string MinerRewardPercent = "economics.minerRewardPercent";

        /// <summary>Governance/treasury share of the block reward, percent. Masternode-only; planned (not yet engine-wired).</summary>
        public const string GovernanceRewardPercent = "economics.governanceRewardPercent";

        /// <summary>Masternode share of the block reward, percent. Masternode-only; planned (not yet engine-wired).</summary>
        public const string MasternodeRewardPercent = "economics.masternodeRewardPercent";

        // Feature keys
        public const string LotteryFeature = "rewards.lottery";
    }

    /// <summary>
    /// The three masternode reward-split knobs (miner / governance / masternode percentages). These form
    /// a <b>composite constraint: they MUST sum to 100</b>, and are <b>Masternode-family only</b>. This
    /// descriptor lets later stages (the cross-field <c>PolicyValidator</c>, the matrix page) discover the
    /// group without re-listing the keys; the catalog itself deliberately does NOT enforce the sum.
    ///
    /// <para><b>Planned / needs engine support.</b> The CoinCreators (Forge) engine does not yet patch the
    /// Dash/Syscoin reward split (it is Tier-2 consensus). These knobs are exposed for capture and pricing
    /// but are not yet applied to the emitted daemon  -  their <see cref="KnobPolicy.Planned"/> flag is true.</para>
    /// </summary>
    public static readonly IReadOnlyList<string> RewardSplitKeys =
    [
        Keys.MinerRewardPercent,
        Keys.GovernanceRewardPercent,
        Keys.MasternodeRewardPercent,
    ];

    // ---- First-cut safe ranges, applied identically across families where the knob is capable ----

    private const string UnitSeconds = "seconds";
    private const string UnitBlocks = "blocks";
    private const string UnitSatoshis = "satoshis";
    private const string UnitPercent = "percent";

    private static readonly IReadOnlyDictionary<string, (long? Min, long? Max, string? Unit)> SafeBounds =
        new Dictionary<string, (long?, long?, string?)>
        {
            [Keys.BlockTargetSpacingSeconds] = (15, 1_200, UnitSeconds),
            [Keys.SubsidyHalvingIntervalBlocks] = (10_000, 10_500_000, UnitBlocks),
            [Keys.InitialBlockRewardSatoshis] = (1, 100_000_000_000, UnitSatoshis),       // 1 sat ... 1000 coins
            [Keys.MaxMoneySatoshis] = (100_000_000_000, 2_100_000_000_000_000, UnitSatoshis), // 1000 ... 21,000,000 coins
            [Keys.PowTargetTimespanSeconds] = (3_600, 2_419_200, UnitSeconds),            // 1h ... 4 weeks
            [Keys.MaxReorgDepth] = (6, 1_000_000, UnitBlocks),
            [Keys.LotteryOneIn] = (20, 100_000, null),
            [Keys.LotteryBonusMultiplier] = (2, 100, null),
            // Reward split (Masternode-only): each percent in [0,100]; the three must sum to 100 (composite,
            // enforced in the validator stage, not here).
            [Keys.MinerRewardPercent] = (0, 100, UnitPercent),
            [Keys.GovernanceRewardPercent] = (0, 100, UnitPercent),
            [Keys.MasternodeRewardPercent] = (0, 100, UnitPercent),
        };

    private static readonly StringComparer KeyComparer = StringComparer.Ordinal;
    private static readonly StringComparer BaseComparer = StringComparer.OrdinalIgnoreCase;

    // Per-family capability + features, built once. Keyed by family.
    private static readonly IReadOnlyDictionary<CoinFamily, BasePolicyTemplate> Templates = BuildTemplates();

    /// <summary>
    /// The per-knob/feature policy for a base, resolved case-insensitively via <see cref="BaseCatalog"/>.
    /// Unknown bases fall back to the PoW/Bitcoin baseline (mirrors <see cref="CoinTypeCatalog.For"/>).
    /// </summary>
    public static BasePolicy GetPolicy(string baseName)
    {
        var info = BaseCatalog.Find(baseName);
        var family = info?.Family ?? CoinFamily.Pow;
        var resolvedName = info?.Name ?? (baseName ?? string.Empty);

        var template = Templates.TryGetValue(family, out var t) ? t : Templates[CoinFamily.Pow];
        return new BasePolicy
        {
            BaseName = resolvedName,
            Family = family,
            Knobs = ApplyEngineSupportOverrides(resolvedName, template.Knobs),
            Features = template.Features,
        };
    }

    /// <summary>
    /// Bases whose masternode reward split the engine actually patches today. The reward-split knobs are
    /// modelled <see cref="KnobPolicy.Planned"/> at the Masternode-family level (Syscoin is still planned),
    /// but the Forge engine now patches Dash's split in <c>src/validation.cpp</c>, so for Dash the three
    /// reward-split knobs are live (Planned = false). Daemon compile-verification on the build box is the
    /// remaining release gate, not a capability gap.
    /// </summary>
    private static readonly HashSet<string> RewardSplitEngineSupportedBases =
        new(BaseComparer) { "Dash" };

    /// <summary>
    /// Applies per-base overrides on top of the family template. Currently: clears the
    /// <see cref="KnobPolicy.Planned"/> flag on the reward-split knobs for bases the engine already
    /// patches (<see cref="RewardSplitEngineSupportedBases"/>). Returns the family map unchanged when no
    /// override applies, so the common path allocates nothing.
    /// </summary>
    private static IReadOnlyDictionary<string, KnobPolicy> ApplyEngineSupportOverrides(
        string baseName, IReadOnlyDictionary<string, KnobPolicy> knobs)
    {
        if (!RewardSplitEngineSupportedBases.Contains(baseName))
        {
            return knobs;
        }

        var overridden = new Dictionary<string, KnobPolicy>(knobs, KeyComparer);
        foreach (var key in RewardSplitKeys)
        {
            if (overridden.TryGetValue(key, out var k) && k.Capable && k.Planned)
            {
                overridden[key] = k with { Planned = false };
            }
        }

        return overridden;
    }

    /// <summary>True when the engine for <paramref name="baseName"/> actually applies <paramref name="fieldKey"/>.</summary>
    public static bool IsCapable(string baseName, string fieldKey)
    {
        var policy = GetPolicy(baseName);
        return policy.Knobs.TryGetValue(fieldKey, out var knob) && knob.Capable;
    }

    /// <summary>
    /// The inclusive safe range for a knob, or null when the knob has no defined range (boolean/list,
    /// non-capable, or simply unbounded both sides). Either bound may be null (unbounded on that side).
    /// </summary>
    public static (long? min, long? max)? SafeRange(string baseName, string fieldKey)
    {
        var policy = GetPolicy(baseName);
        if (!policy.Knobs.TryGetValue(fieldKey, out var knob) || !knob.Capable || !knob.HasSafeRange)
        {
            return null;
        }

        return (knob.SafeMin, knob.SafeMax);
    }

    /// <summary>
    /// True when <paramref name="fieldKey"/> is capable on <paramref name="baseName"/> AND
    /// <paramref name="value"/> falls outside the inclusive safe range. A null bound is unbounded on that
    /// side. Non-capable knobs, and knobs without a defined range, are never "unsafe" (returns false).
    /// </summary>
    public static bool IsUnsafe(string baseName, string fieldKey, long value)
    {
        var range = SafeRange(baseName, fieldKey);
        if (range is not { } r)
        {
            return false;
        }

        if (r.min.HasValue && value < r.min.Value)
        {
            return true;
        }

        if (r.max.HasValue && value > r.max.Value)
        {
            return true;
        }

        return false;
    }

    /// <summary>True when the optional <paramref name="featureKey"/> is allowed on <paramref name="baseName"/>.</summary>
    public static bool IsFeatureAllowed(string baseName, string featureKey)
    {
        var policy = GetPolicy(baseName);
        // Unknown feature: default to allowed (no policy forbids it).
        return !policy.Features.TryGetValue(featureKey, out var feature) || feature.Allowed;
    }

    // ---------------------------------------------------------------------
    // Template construction (one per family).
    // ---------------------------------------------------------------------

    private sealed record BasePolicyTemplate(
        IReadOnlyDictionary<string, KnobPolicy> Knobs,
        IReadOnlyDictionary<string, FeaturePolicy> Features);

    private const string ExperimentalLotteryNote =
        "Experimental: lottery generator not yet wired  -  currently builds a baseline-equivalent daemon.";

    private const string MasternodeLotteryReason =
        "Lottery bonus blocks collide with the masternode/governance reward split (Dash pays 60% masternode / 20% governance via superblocks) and would corrupt payment accounting.";

    private const string PosLotteryReason =
        "Lottery bonus blocks break the PoS see-saw reward split between stakers and masternodes in the coinstake transaction.";

    private static IReadOnlyDictionary<CoinFamily, BasePolicyTemplate> BuildTemplates()
    {
        return new Dictionary<CoinFamily, BasePolicyTemplate>
        {
            [CoinFamily.Pow] = BuildPow(),
            [CoinFamily.Masternode] = BuildMasternode(),
            [CoinFamily.Pos] = BuildPos(),
            [CoinFamily.Token] = BuildToken(),
        };
    }

    // Pow: ALL knobs capable EXCEPT maxReorgDepth (engine matrix shows Bitcoin ' - ' for maxReorgDepth).
    private static BasePolicyTemplate BuildPow()
    {
        var knobs = NewKnobMap();
        SetCapable(knobs, Keys.BlockTargetSpacingSeconds);
        SetCapable(knobs, Keys.SubsidyHalvingIntervalBlocks);
        SetCapable(knobs, Keys.InitialBlockRewardSatoshis);
        SetCapable(knobs, Keys.MaxMoneySatoshis);
        SetCapable(knobs, Keys.PowTargetTimespanSeconds);
        SetCapable(knobs, Keys.AllowMinDifficultyBlocks);
        SetCapable(knobs, Keys.NoRetargeting);
        SetCapable(knobs, Keys.CheckpointingStatic);
        SetIncapable(knobs, Keys.MaxReorgDepth);
        // Lottery sub-knobs (capability tracks the feature's family allowance).
        SetCapable(knobs, Keys.LotteryOneIn);
        SetCapable(knobs, Keys.LotteryBonusMultiplier);
        // Reward split is Masternode-only.
        SetRewardSplitIncapable(knobs);

        var features = new Dictionary<string, FeaturePolicy>(KeyComparer)
        {
            [Keys.LotteryFeature] = new FeaturePolicy(true, ExperimentalLotteryNote),
        };
        return new BasePolicyTemplate(knobs, features);
    }

    // Masternode (Dash, Syscoin): subsidy/initialReward/maxMoney/maxReorgDepth NOT capable.
    private static BasePolicyTemplate BuildMasternode()
    {
        var knobs = NewKnobMap();
        SetCapable(knobs, Keys.BlockTargetSpacingSeconds);
        SetIncapable(knobs, Keys.SubsidyHalvingIntervalBlocks);
        SetIncapable(knobs, Keys.InitialBlockRewardSatoshis);
        SetIncapable(knobs, Keys.MaxMoneySatoshis);
        SetCapable(knobs, Keys.PowTargetTimespanSeconds);
        SetCapable(knobs, Keys.AllowMinDifficultyBlocks);
        SetCapable(knobs, Keys.NoRetargeting);
        SetCapable(knobs, Keys.CheckpointingStatic);
        SetIncapable(knobs, Keys.MaxReorgDepth);
        // Lottery forbidden on this family  -  sub-knobs are not applicable.
        SetIncapable(knobs, Keys.LotteryOneIn);
        SetIncapable(knobs, Keys.LotteryBonusMultiplier);
        // Reward split: capable here, but PLANNED  -  engine does not yet patch the Tier-2 reward split.
        SetCapablePlanned(knobs, Keys.MinerRewardPercent);
        SetCapablePlanned(knobs, Keys.GovernanceRewardPercent);
        SetCapablePlanned(knobs, Keys.MasternodeRewardPercent);

        var features = new Dictionary<string, FeaturePolicy>(KeyComparer)
        {
            [Keys.LotteryFeature] = new FeaturePolicy(false, MasternodeLotteryReason),
        };
        return new BasePolicyTemplate(knobs, features);
    }

    // Pos (Pivx, Particl, Peercoin): subsidyHalvingIntervalBlocks + powTargetTimespanSeconds NOT capable.
    private static BasePolicyTemplate BuildPos()
    {
        var knobs = NewKnobMap();
        SetCapable(knobs, Keys.BlockTargetSpacingSeconds);
        SetIncapable(knobs, Keys.SubsidyHalvingIntervalBlocks);
        SetCapable(knobs, Keys.InitialBlockRewardSatoshis);
        SetCapable(knobs, Keys.MaxMoneySatoshis);
        SetIncapable(knobs, Keys.PowTargetTimespanSeconds);
        SetCapable(knobs, Keys.AllowMinDifficultyBlocks);
        SetCapable(knobs, Keys.NoRetargeting);
        SetCapable(knobs, Keys.CheckpointingStatic);
        SetCapable(knobs, Keys.MaxReorgDepth);
        // Lottery forbidden on this family  -  sub-knobs are not applicable.
        SetIncapable(knobs, Keys.LotteryOneIn);
        SetIncapable(knobs, Keys.LotteryBonusMultiplier);
        // Reward split is Masternode-only.
        SetRewardSplitIncapable(knobs);

        var features = new Dictionary<string, FeaturePolicy>(KeyComparer)
        {
            [Keys.LotteryFeature] = new FeaturePolicy(false, PosLotteryReason),
        };
        return new BasePolicyTemplate(knobs, features);
    }

    // Token (Ravencoin): maxMoneySatoshis + maxReorgDepth NOT capable.
    private static BasePolicyTemplate BuildToken()
    {
        var knobs = NewKnobMap();
        SetCapable(knobs, Keys.BlockTargetSpacingSeconds);
        SetCapable(knobs, Keys.SubsidyHalvingIntervalBlocks);
        SetCapable(knobs, Keys.InitialBlockRewardSatoshis);
        SetIncapable(knobs, Keys.MaxMoneySatoshis);
        SetCapable(knobs, Keys.PowTargetTimespanSeconds);
        SetCapable(knobs, Keys.AllowMinDifficultyBlocks);
        SetCapable(knobs, Keys.NoRetargeting);
        SetCapable(knobs, Keys.CheckpointingStatic);
        SetIncapable(knobs, Keys.MaxReorgDepth);
        SetCapable(knobs, Keys.LotteryOneIn);
        SetCapable(knobs, Keys.LotteryBonusMultiplier);
        // Reward split is Masternode-only.
        SetRewardSplitIncapable(knobs);

        var features = new Dictionary<string, FeaturePolicy>(KeyComparer)
        {
            [Keys.LotteryFeature] = new FeaturePolicy(true, ExperimentalLotteryNote),
        };
        return new BasePolicyTemplate(knobs, features);
    }

    /// <summary>Mark all three reward-split knobs not-capable (every non-Masternode family).</summary>
    private static void SetRewardSplitIncapable(Dictionary<string, KnobPolicy> knobs)
    {
        SetIncapable(knobs, Keys.MinerRewardPercent);
        SetIncapable(knobs, Keys.GovernanceRewardPercent);
        SetIncapable(knobs, Keys.MasternodeRewardPercent);
    }

    private static Dictionary<string, KnobPolicy> NewKnobMap() => new(KeyComparer);

    /// <summary>Mark a knob capable, attaching its first-cut safe range/unit if one is defined.</summary>
    private static void SetCapable(Dictionary<string, KnobPolicy> knobs, string key)
    {
        if (SafeBounds.TryGetValue(key, out var b))
        {
            knobs[key] = new KnobPolicy(true, b.Min, b.Max, b.Unit);
        }
        else
        {
            // Booleans/lists (allowMinDifficultyBlocks, noRetargeting, checkpointing.static): no range.
            knobs[key] = new KnobPolicy(true);
        }
    }

    /// <summary>Mark a knob not-capable (no range  -  a non-capable knob is never unsafe).</summary>
    private static void SetIncapable(Dictionary<string, KnobPolicy> knobs, string key)
    {
        knobs[key] = new KnobPolicy(false);
    }

    /// <summary>
    /// Mark a knob capable but <see cref="KnobPolicy.Planned"/> = true (exposed/priced but not yet patched
    /// by the engine), attaching its first-cut safe range/unit. Used for the masternode reward-split knobs.
    /// </summary>
    private static void SetCapablePlanned(Dictionary<string, KnobPolicy> knobs, string key)
    {
        if (SafeBounds.TryGetValue(key, out var b))
        {
            knobs[key] = new KnobPolicy(true, b.Min, b.Max, b.Unit, Planned: true);
        }
        else
        {
            knobs[key] = new KnobPolicy(true, Planned: true);
        }
    }
}
