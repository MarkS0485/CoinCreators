using System;
using System.Collections.Generic;
using Foundry.Core.Models.Recipe;

namespace Foundry.Core.Services.Recipe;

/// <summary>
/// One policy error: a human <see cref="Message"/> and the <see cref="CoinRecipeForm"/> model-binding
/// key it should attach to (e.g. <c>Economics.BlockTargetSpacingSeconds</c>,
/// <c>Rewards.Lottery.Enabled</c>, <c>Masternode.MinerRewardPercent</c>), so the controller can bind
/// it onto ModelState exactly like an engine diagnostic. An empty <see cref="FieldKey"/> is a
/// summary (model-level) error.
/// </summary>
/// <param name="FieldKey">Form model-binding key (PascalCase dotted path), or empty for a summary error.</param>
/// <param name="Message">The human-readable policy error.</param>
public readonly record struct PolicyError(string FieldKey, string Message);

/// <summary>
/// The structured result of validating a <see cref="CoinRecipeForm"/> against <see cref="PolicyCatalog"/>:
/// the list of policy <see cref="Errors"/> (each bindable to a form field) and the AUTHORITATIVE
/// server-side <see cref="UnsafeValueCount"/> used for pricing.
/// </summary>
/// <param name="Errors">Policy errors; empty when the form is policy-clean.</param>
/// <param name="UnsafeValueCount">
/// Count of capable numeric ECONOMICS/DIFFICULTY/CHECKPOINTING knobs whose supplied value falls
/// outside the policy safe range. Reward-split percents are NOT counted (0–100 validation only,
/// matching the client's Stage-3 behaviour). This is the £10-per-override count for pricing.
/// </param>
public sealed record PolicyValidationResult(IReadOnlyList<PolicyError> Errors, int UnsafeValueCount)
{
    /// <summary>True when there are no policy errors.</summary>
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Server-side, AUTHORITATIVE enforcement of the website policy layer (<see cref="PolicyCatalog"/>)
/// over a posted <see cref="CoinRecipeForm"/>. The Stage-2/3 client gating is progressive enhancement
/// only — never trusted; this is the gate. It checks, for the form's selected base:
/// <list type="number">
///   <item><b>Capability</b> — a value supplied for a knob that is NOT capable on the base is rejected
///   (a client that forced a non-capable field via dev tools must not get it through). A null/unset
///   value is silently dropped (not an error).</item>
///   <item><b>Compatibility</b> — lottery enabled while the feature is forbidden on the base is rejected.</item>
///   <item><b>Planned</b> — a value supplied for a knob the engine has not yet patched (Planned) on the
///   base (e.g. reward-split on Syscoin) is rejected.</item>
///   <item><b>Reward split</b> — if any masternode percent is set, all three must be present, each
///   0–100, summing to 100, and the base capable + not-planned (i.e. Dash). The Dash default
///   20/20/60 is allowed and is NOT treated as unsafe.</item>
///   <item><b>Unsafe count</b> — counts capable numeric economics/difficulty/checkpointing knobs
///   outside their <see cref="PolicyCatalog.SafeRange"/> (via <see cref="PolicyCatalog.IsUnsafe"/>).</item>
/// </list>
/// </summary>
public sealed class PolicyValidator
{
    // Masternode-family base on which the engine actually patches the reward split today.
    private const string DashBase = "Dash";

    // The Dash default reward split (20 / 20 / 60). An unchanged default is "use the base default":
    // it is allowed and is NOT emitted into the recipe nor counted as unsafe.
    private const int DefaultMinerPercent = 20;
    private const int DefaultGovernancePercent = 20;
    private const int DefaultMasternodePercent = 60;

    /// <summary>
    /// True when the three reward-split percents exactly equal the Dash base default (20/20/60). A form
    /// left at the default means "use the base default" — not an explicit override.
    /// </summary>
    public static bool IsRewardSplitBaseDefault(int? miner, int? governance, int? masternode)
        => miner == DefaultMinerPercent
           && governance == DefaultGovernancePercent
           && masternode == DefaultMasternodePercent;

    /// <summary>
    /// True when the three reward-split percents are an EXPLICIT, non-default override that should be
    /// emitted into the recipe: all three present and not the base default. (Range/sum validity is the
    /// validator's concern; this only decides "is there an override to emit".)
    /// </summary>
    public static bool IsRewardSplitExplicit(int? miner, int? governance, int? masternode)
        => miner.HasValue && governance.HasValue && masternode.HasValue
           && !IsRewardSplitBaseDefault(miner, governance, masternode);

    /// <summary>Validate <paramref name="form"/> against policy for its selected base.</summary>
    public PolicyValidationResult Validate(CoinRecipeForm form)
    {
        ArgumentNullException.ThrowIfNull(form);

        var baseName = form.CoinType.Base ?? string.Empty;
        var errors = new List<PolicyError>();

        ValidateNumericKnobs(form, baseName, errors, out var unsafeCount);
        ValidateLottery(form, baseName, errors);
        ValidateRewardSplit(form, baseName, errors);

        return new PolicyValidationResult(errors, unsafeCount);
    }

    /// <summary>
    /// Capability + planned + unsafe-count pass over the numeric economics/difficulty/checkpointing
    /// knobs. A supplied value for a non-capable knob is an error; for a planned knob is an error;
    /// otherwise, if capable and outside the safe range, it contributes to the unsafe count.
    /// Reward-split percents are handled separately (not part of the £10 unsafe count).
    /// </summary>
    private static void ValidateNumericKnobs(
        CoinRecipeForm form, string baseName, List<PolicyError> errors, out int unsafeCount)
    {
        unsafeCount = 0;

        foreach (var knob in NumericKnobs(form))
        {
            if (knob.Value is not { } value)
            {
                continue; // Not supplied → nothing to check, nothing to drop.
            }

            var policy = PolicyCatalog.GetPolicy(baseName);
            if (!policy.Knobs.TryGetValue(knob.Key, out var kp) || !kp.Capable)
            {
                errors.Add(new PolicyError(knob.FieldKey,
                    $"{knob.Label} is not configurable for {DisplayBase(baseName)}."));
                continue;
            }

            if (kp.Planned)
            {
                errors.Add(new PolicyError(knob.FieldKey,
                    $"{knob.Label} is not yet supported by the engine for {DisplayBase(baseName)}."));
                continue;
            }

            if (PolicyCatalog.IsUnsafe(baseName, knob.Key, value))
            {
                unsafeCount++;
            }
        }
    }

    /// <summary>Lottery compatibility: enabled on a base that forbids the feature is an error.</summary>
    private static void ValidateLottery(CoinRecipeForm form, string baseName, List<PolicyError> errors)
    {
        if (!form.Rewards.Lottery.Enabled)
        {
            return;
        }

        if (!PolicyCatalog.IsFeatureAllowed(baseName, PolicyCatalog.Keys.LotteryFeature))
        {
            var policy = PolicyCatalog.GetPolicy(baseName);
            var reason = policy.Features.TryGetValue(PolicyCatalog.Keys.LotteryFeature, out var fp)
                && !string.IsNullOrWhiteSpace(fp.Reason)
                ? fp.Reason!
                : $"Lottery blocks are not allowed for {DisplayBase(baseName)}.";

            errors.Add(new PolicyError(
                $"{nameof(CoinRecipeForm.Rewards)}.{nameof(RewardsSection.Lottery)}.{nameof(LotteryForm.Enabled)}",
                reason));
        }
    }

    /// <summary>
    /// Reward-split cross-field validation. If any of the three percents is set (and the trio is not the
    /// untouched base default), the base must be capable + not-planned for the split, all three must be
    /// present, each in 0–100, and they must sum to 100.
    /// </summary>
    private static void ValidateRewardSplit(CoinRecipeForm form, string baseName, List<PolicyError> errors)
    {
        var m = form.Masternode.MinerRewardPercent;
        var g = form.Masternode.GovernanceRewardPercent;
        var n = form.Masternode.MasternodeRewardPercent;

        var anySet = m.HasValue || g.HasValue || n.HasValue;
        if (!anySet)
        {
            return; // Nothing supplied → keep base default.
        }

        // An exact, fully-specified base default is "use the base default" — allowed, no further checks.
        if (IsRewardSplitBaseDefault(m, g, n))
        {
            return;
        }

        var policy = PolicyCatalog.GetPolicy(baseName);
        var minerKey = $"{nameof(CoinRecipeForm.Masternode)}.{nameof(MasternodeSection.MinerRewardPercent)}";
        var govKey = $"{nameof(CoinRecipeForm.Masternode)}.{nameof(MasternodeSection.GovernanceRewardPercent)}";
        var nodeKey = $"{nameof(CoinRecipeForm.Masternode)}.{nameof(MasternodeSection.MasternodeRewardPercent)}";

        // Capability: the split must be a capable knob on this base at all.
        var capable = policy.Knobs.TryGetValue(PolicyCatalog.Keys.MinerRewardPercent, out var kp) && kp.Capable;
        if (!capable)
        {
            errors.Add(new PolicyError(minerKey,
                $"A masternode reward split is not configurable for {DisplayBase(baseName)}."));
            return;
        }

        // Planned: capable but not yet engine-patched (e.g. Syscoin).
        if (kp!.Planned)
        {
            errors.Add(new PolicyError(minerKey,
                $"The masternode reward split is not yet supported by the engine for {DisplayBase(baseName)}."));
            return;
        }

        // All three must be present together.
        if (!m.HasValue || !g.HasValue || !n.HasValue)
        {
            errors.Add(new PolicyError(minerKey,
                "All three reward-split percentages (miner, governance, masternode) must be supplied together."));
            return;
        }

        // Each in 0–100.
        if (OutOfPercentRange(m.Value))
        {
            errors.Add(new PolicyError(minerKey, "Miner reward percent must be between 0 and 100."));
        }
        if (OutOfPercentRange(g.Value))
        {
            errors.Add(new PolicyError(govKey, "Governance reward percent must be between 0 and 100."));
        }
        if (OutOfPercentRange(n.Value))
        {
            errors.Add(new PolicyError(nodeKey, "Masternode reward percent must be between 0 and 100."));
        }

        // Must sum to 100.
        if (m.Value + g.Value + n.Value != 100)
        {
            errors.Add(new PolicyError(minerKey,
                $"The reward split must total 100% (got {m.Value + g.Value + n.Value}%)."));
        }
    }

    private static bool OutOfPercentRange(int value) => value < 0 || value > 100;

    /// <summary>A display name for the base in messages; falls back to the posted string.</summary>
    private static string DisplayBase(string baseName)
        => string.IsNullOrWhiteSpace(baseName) ? "this base" : baseName;

    // ---- The numeric knob set: key + form value + form-binding key + label. ----

    private readonly record struct NumericKnob(string Key, long? Value, string FieldKey, string Label);

    /// <summary>
    /// The capable-checkable numeric knobs (economics + difficulty + checkpointing). Booleans/lists are
    /// excluded (no safe range; capability for booleans is not gated server-side here). Reward-split
    /// percents are deliberately excluded — they are validated by <see cref="ValidateRewardSplit"/>.
    /// </summary>
    private static IEnumerable<NumericKnob> NumericKnobs(CoinRecipeForm form)
    {
        const string econ = nameof(CoinRecipeForm.Economics);
        const string diff = nameof(CoinRecipeForm.Difficulty);
        const string chk = nameof(CoinRecipeForm.Checkpointing);

        yield return new NumericKnob(
            PolicyCatalog.Keys.BlockTargetSpacingSeconds,
            form.Economics.BlockTargetSpacingSeconds,
            $"{econ}.{nameof(EconomicsSection.BlockTargetSpacingSeconds)}",
            "Block target spacing");

        yield return new NumericKnob(
            PolicyCatalog.Keys.SubsidyHalvingIntervalBlocks,
            form.Economics.SubsidyHalvingIntervalBlocks,
            $"{econ}.{nameof(EconomicsSection.SubsidyHalvingIntervalBlocks)}",
            "Subsidy halving interval");

        yield return new NumericKnob(
            PolicyCatalog.Keys.InitialBlockRewardSatoshis,
            form.Economics.InitialBlockRewardSatoshis,
            $"{econ}.{nameof(EconomicsSection.InitialBlockRewardSatoshis)}",
            "Initial block reward");

        yield return new NumericKnob(
            PolicyCatalog.Keys.MaxMoneySatoshis,
            form.Economics.MaxMoneySatoshis,
            $"{econ}.{nameof(EconomicsSection.MaxMoneySatoshis)}",
            "Max money");

        yield return new NumericKnob(
            PolicyCatalog.Keys.PowTargetTimespanSeconds,
            form.Difficulty.PowTargetTimespanSeconds,
            $"{diff}.{nameof(DifficultySection.PowTargetTimespanSeconds)}",
            "PoW target timespan");

        yield return new NumericKnob(
            PolicyCatalog.Keys.MaxReorgDepth,
            form.Checkpointing.MaxReorgDepth,
            $"{chk}.{nameof(CheckpointingSection.MaxReorgDepth)}",
            "Max reorg depth");
    }
}
