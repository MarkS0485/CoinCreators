using System.Linq;
using Foundry.Core.Models;
using Foundry.Core.Models.Recipe;
using Foundry.Core.Services.Recipe;

namespace Foundry.Core.Tests;

/// <summary>
/// Stage 4: the server-authoritative <see cref="PolicyValidator"/>. The client gating is progressive
/// enhancement only  -  these tests prove the server rejects tampered/forbidden posts and recomputes the
/// authoritative unsafe-value count.
/// </summary>
public class PolicyValidatorTests
{
    private readonly PolicyValidator _validator = new();

    /// <summary>A clean Bitcoin/PoW form (no optional knobs set, no lottery, no reward split).</summary>
    private static CoinRecipeForm CleanPowForm()
    {
        var form = new CoinRecipeForm();
        form.CoinType.Family = CoinFamily.Pow;
        form.CoinType.Base = "Bitcoin";
        // Reward-split inputs are prefilled with the Dash default on the live form; clear them so a PoW
        // form carries no split at all (the "use base default" path differs from "supplied").
        form.Masternode.MinerRewardPercent = null;
        form.Masternode.GovernanceRewardPercent = null;
        form.Masternode.MasternodeRewardPercent = null;
        return form;
    }

    private static CoinRecipeForm DashForm()
    {
        var form = CleanPowForm();
        form.CoinType.Family = CoinFamily.Masternode;
        form.CoinType.Base = "Dash";
        return form;
    }

    [Fact]
    public void CleanForm_NoErrors_ZeroUnsafe()
    {
        var result = _validator.Validate(CleanPowForm());

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
        Assert.Equal(0, result.UnsafeValueCount);
    }

    [Fact]
    public void Capability_NonCapableKnobSet_IsRejected()
    {
        // maxMoneySatoshis is NOT capable on the Masternode family (Dash). A client that forces it must
        // be rejected, bound to the Economics.MaxMoneySatoshis field.
        var form = DashForm();
        form.Economics.MaxMoneySatoshis = 2_100_000_000_000_000;

        var result = _validator.Validate(form);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e =>
            e.FieldKey == "Economics.MaxMoneySatoshis"
            && e.Message.Contains("not configurable", System.StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Compatibility_LotteryOnDash_IsRejected()
    {
        var form = DashForm();
        form.Rewards.Lottery.Enabled = true;

        var result = _validator.Validate(form);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.FieldKey == "Rewards.Lottery.Enabled");
    }

    [Fact]
    public void Planned_RewardSplitOnSyscoin_IsRejected()
    {
        // Syscoin's reward split is capable-but-planned (engine not yet patched) -> rejected as
        // "not yet supported by the engine".
        var form = CleanPowForm();
        form.CoinType.Family = CoinFamily.Masternode;
        form.CoinType.Base = "Syscoin";
        form.Masternode.MinerRewardPercent = 25;
        form.Masternode.GovernanceRewardPercent = 15;
        form.Masternode.MasternodeRewardPercent = 60;

        var result = _validator.Validate(form);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e =>
            e.FieldKey == "Masternode.MinerRewardPercent"
            && e.Message.Contains("not yet supported", System.StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RewardSplit_SumNot100_IsRejected()
    {
        var form = DashForm();
        form.Masternode.MinerRewardPercent = 30;
        form.Masternode.GovernanceRewardPercent = 30;
        form.Masternode.MasternodeRewardPercent = 60; // sums to 120

        var result = _validator.Validate(form);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e =>
            e.FieldKey == "Masternode.MinerRewardPercent"
            && e.Message.Contains("100", System.StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RewardSplit_DashDefault_IsAllowed_NotUnsafe()
    {
        // The untouched Dash default 20/20/60 is "use the base default": allowed, not counted as unsafe.
        var form = DashForm();
        form.Masternode.MinerRewardPercent = 20;
        form.Masternode.GovernanceRewardPercent = 20;
        form.Masternode.MasternodeRewardPercent = 60;

        var result = _validator.Validate(form);

        Assert.True(result.IsValid);
        Assert.Equal(0, result.UnsafeValueCount);
    }

    [Fact]
    public void RewardSplit_ValidNonDefaultOnDash_IsAllowed_NotCountedUnsafe()
    {
        var form = DashForm();
        form.Masternode.MinerRewardPercent = 25;
        form.Masternode.GovernanceRewardPercent = 15;
        form.Masternode.MasternodeRewardPercent = 60;

        var result = _validator.Validate(form);

        Assert.True(result.IsValid);
        // Reward-split percents are 0-100 validation only; never part of the GBP10 unsafe count.
        Assert.Equal(0, result.UnsafeValueCount);
    }

    [Fact]
    public void UnsafeCount_OutOfRangeBlockSpacing_CountsOne()
    {
        // Block target spacing safe range is [15,1200]; 5 is below the floor -> 1 unsafe, no error.
        var form = CleanPowForm();
        form.Economics.BlockTargetSpacingSeconds = 5;

        var result = _validator.Validate(form);

        Assert.True(result.IsValid);
        Assert.Equal(1, result.UnsafeValueCount);
    }

    [Fact]
    public void UnsafeCount_InRangeBlockSpacing_CountsZero()
    {
        var form = CleanPowForm();
        form.Economics.BlockTargetSpacingSeconds = 120; // within [15,1200]

        var result = _validator.Validate(form);

        Assert.True(result.IsValid);
        Assert.Equal(0, result.UnsafeValueCount);
    }
}
