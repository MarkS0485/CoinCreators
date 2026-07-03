using System.Text.Json;

using Foundry.Core.Models;
using Foundry.Core.Models.Recipe;

using K = Foundry.Core.Models.Recipe.PolicyCatalog.Keys;

namespace Foundry.Core.Tests;

public class PolicyCatalogTests
{
    // ---- Capability: true/false per family ----

    [Theory]
    // Pow (Bitcoin): all numeric/feature knobs capable except maxReorgDepth.
    [InlineData("Bitcoin", K.MaxMoneySatoshis, true)]
    [InlineData("Bitcoin", K.SubsidyHalvingIntervalBlocks, true)]
    [InlineData("Bitcoin", K.PowTargetTimespanSeconds, true)]
    [InlineData("Bitcoin", K.MaxReorgDepth, false)]
    // Masternode (Dash): subsidy/initialReward/maxMoney/maxReorgDepth NOT capable.
    [InlineData("Dash", K.MaxMoneySatoshis, false)]
    [InlineData("Dash", K.SubsidyHalvingIntervalBlocks, false)]
    [InlineData("Dash", K.InitialBlockRewardSatoshis, false)]
    [InlineData("Dash", K.MaxReorgDepth, false)]
    [InlineData("Dash", K.BlockTargetSpacingSeconds, true)]
    [InlineData("Dash", K.PowTargetTimespanSeconds, true)]
    [InlineData("Dash", K.CheckpointingStatic, true)]
    // Pos (Pivx): subsidyHalvingIntervalBlocks + powTargetTimespanSeconds NOT capable.
    [InlineData("Pivx", K.PowTargetTimespanSeconds, false)]
    [InlineData("Pivx", K.SubsidyHalvingIntervalBlocks, false)]
    [InlineData("Pivx", K.InitialBlockRewardSatoshis, true)]
    [InlineData("Pivx", K.MaxMoneySatoshis, true)]
    [InlineData("Pivx", K.MaxReorgDepth, true)]
    // Token (Ravencoin): maxMoneySatoshis + maxReorgDepth NOT capable.
    [InlineData("Ravencoin", K.MaxMoneySatoshis, false)]
    [InlineData("Ravencoin", K.MaxReorgDepth, false)]
    [InlineData("Ravencoin", K.SubsidyHalvingIntervalBlocks, true)]
    [InlineData("Ravencoin", K.PowTargetTimespanSeconds, true)]
    public void IsCapable_PerFamily(string baseName, string fieldKey, bool expected)
        => Assert.Equal(expected, PolicyCatalog.IsCapable(baseName, fieldKey));

    [Theory]
    // The three boolean/list knobs are capable for ALL families.
    [InlineData("Bitcoin")]
    [InlineData("Dash")]
    [InlineData("Pivx")]
    [InlineData("Ravencoin")]
    public void IsCapable_BooleanKnobs_CapableForAllFamilies(string baseName)
    {
        Assert.True(PolicyCatalog.IsCapable(baseName, K.AllowMinDifficultyBlocks));
        Assert.True(PolicyCatalog.IsCapable(baseName, K.NoRetargeting));
        Assert.True(PolicyCatalog.IsCapable(baseName, K.CheckpointingStatic));
    }

    // ---- SafeRange: expected bounds + no range for booleans / non-capable ----

    [Fact]
    public void SafeRange_ReturnsExpectedBounds()
    {
        Assert.Equal((15L, 1_200L), PolicyCatalog.SafeRange("Bitcoin", K.BlockTargetSpacingSeconds));
        Assert.Equal((1L, 100_000_000_000L), PolicyCatalog.SafeRange("Bitcoin", K.InitialBlockRewardSatoshis));
        Assert.Equal((100_000_000_000L, 2_100_000_000_000_000L), PolicyCatalog.SafeRange("Bitcoin", K.MaxMoneySatoshis));
        Assert.Equal((3_600L, 2_419_200L), PolicyCatalog.SafeRange("Bitcoin", K.PowTargetTimespanSeconds));
        Assert.Equal((6L, 1_000_000L), PolicyCatalog.SafeRange("Pivx", K.MaxReorgDepth));
    }

    [Fact]
    public void SafeRange_NullForBooleanKnobs()
    {
        Assert.Null(PolicyCatalog.SafeRange("Bitcoin", K.AllowMinDifficultyBlocks));
        Assert.Null(PolicyCatalog.SafeRange("Bitcoin", K.NoRetargeting));
        Assert.Null(PolicyCatalog.SafeRange("Bitcoin", K.CheckpointingStatic));
    }

    [Fact]
    public void SafeRange_NullForNonCapableKnob()
    {
        // maxReorgDepth is not capable on Pow -> no range.
        Assert.Null(PolicyCatalog.SafeRange("Bitcoin", K.MaxReorgDepth));
        // maxMoney not capable on Token -> no range, even though Pow has one.
        Assert.Null(PolicyCatalog.SafeRange("Ravencoin", K.MaxMoneySatoshis));
    }

    // ---- IsUnsafe ----

    [Theory]
    [InlineData("Bitcoin", K.BlockTargetSpacingSeconds, 86_400, true)]  // way above 1200
    [InlineData("Bitcoin", K.BlockTargetSpacingSeconds, 600, false)]    // inside [15,1200]
    [InlineData("Bitcoin", K.BlockTargetSpacingSeconds, 15, false)]     // inclusive lower
    [InlineData("Bitcoin", K.BlockTargetSpacingSeconds, 1_200, false)]  // inclusive upper
    [InlineData("Bitcoin", K.BlockTargetSpacingSeconds, 14, true)]      // just below
    [InlineData("Bitcoin", K.BlockTargetSpacingSeconds, 1_201, true)]   // just above
    public void IsUnsafe_NumericKnob(string baseName, string fieldKey, long value, bool expected)
        => Assert.Equal(expected, PolicyCatalog.IsUnsafe(baseName, fieldKey, value));

    [Fact]
    public void IsUnsafe_NonCapableKnob_IsNeverUnsafe()
    {
        // maxReorgDepth not capable on Pow  -  any value is "not unsafe".
        Assert.False(PolicyCatalog.IsUnsafe("Bitcoin", K.MaxReorgDepth, 5));
        Assert.False(PolicyCatalog.IsUnsafe("Bitcoin", K.MaxReorgDepth, 99_999_999));
        // maxMoney not capable on Token.
        Assert.False(PolicyCatalog.IsUnsafe("Ravencoin", K.MaxMoneySatoshis, 0));
    }

    [Fact]
    public void IsUnsafe_BooleanKnob_IsNeverUnsafe()
        => Assert.False(PolicyCatalog.IsUnsafe("Bitcoin", K.NoRetargeting, 1));

    // ---- IsFeatureAllowed ----

    [Theory]
    [InlineData("Bitcoin", true)]
    [InlineData("Ravencoin", true)]
    [InlineData("Dash", false)]
    [InlineData("Pivx", false)]
    public void IsFeatureAllowed_Lottery(string baseName, bool expected)
        => Assert.Equal(expected, PolicyCatalog.IsFeatureAllowed(baseName, K.LotteryFeature));

    [Theory]
    [InlineData("Dash")]
    [InlineData("Pivx")]
    public void ForbiddenLottery_HasNonEmptyReason(string baseName)
    {
        var policy = PolicyCatalog.GetPolicy(baseName);
        var feature = policy.Features[K.LotteryFeature];
        Assert.False(feature.Allowed);
        Assert.False(string.IsNullOrWhiteSpace(feature.Reason));
    }

    [Theory]
    [InlineData("Bitcoin")]
    [InlineData("Ravencoin")]
    public void AllowedLottery_CarriesExperimentalReason(string baseName)
    {
        var policy = PolicyCatalog.GetPolicy(baseName);
        var feature = policy.Features[K.LotteryFeature];
        Assert.True(feature.Allowed);
        Assert.False(string.IsNullOrWhiteSpace(feature.Reason));
    }

    // ---- Case-insensitive base lookup + unknown fallback ----

    [Fact]
    public void GetPolicy_IsCaseInsensitive_AndNormalisesName()
    {
        var lower = PolicyCatalog.GetPolicy("bitcoin");
        Assert.Equal(CoinFamily.Pow, lower.Family);
        Assert.Equal("Bitcoin", lower.BaseName); // normalised to catalog casing
        Assert.True(PolicyCatalog.IsCapable("DASH", K.BlockTargetSpacingSeconds));
        Assert.False(PolicyCatalog.IsCapable("rAvEnCoIn", K.MaxMoneySatoshis));
    }

    [Fact]
    public void GetPolicy_UnknownBase_FallsBackToPowBaseline()
    {
        var policy = PolicyCatalog.GetPolicy("NotARealCoin");
        Assert.Equal(CoinFamily.Pow, policy.Family);
        // Behaves like Pow: maxMoney capable, maxReorgDepth not.
        Assert.True(PolicyCatalog.IsCapable("NotARealCoin", K.MaxMoneySatoshis));
        Assert.False(PolicyCatalog.IsCapable("NotARealCoin", K.MaxReorgDepth));
    }

    // ---- JSON round-trip / serialization ----

    [Fact]
    public void GetPolicy_SerializesAndRoundTrips()
    {
        var original = PolicyCatalog.GetPolicy("Bitcoin");

        var json = JsonSerializer.Serialize(original);
        Assert.Contains(K.MaxMoneySatoshis, json);
        Assert.Contains(K.LotteryFeature, json);

        var restored = JsonSerializer.Deserialize<BasePolicy>(json);
        Assert.NotNull(restored);
        Assert.Equal(original.BaseName, restored!.BaseName);
        Assert.Equal(original.Family, restored.Family);

        // Knob policy survives the round-trip.
        var blockSpacing = restored.Knobs[K.BlockTargetSpacingSeconds];
        Assert.True(blockSpacing.Capable);
        Assert.Equal(15L, blockSpacing.SafeMin);
        Assert.Equal(1_200L, blockSpacing.SafeMax);
        Assert.Equal("seconds", blockSpacing.Unit);

        // Feature policy survives the round-trip.
        var lottery = restored.Features[K.LotteryFeature];
        Assert.True(lottery.Allowed);
        Assert.False(string.IsNullOrWhiteSpace(lottery.Reason));
    }

    // ---- Masternode reward split (miner / governance / masternode percent) ----

    // Syscoin's reward split is capable but still PLANNED  -  the engine doesn't patch it yet.
    [Theory]
    [InlineData("Syscoin", K.MinerRewardPercent)]
    [InlineData("Syscoin", K.GovernanceRewardPercent)]
    [InlineData("Syscoin", K.MasternodeRewardPercent)]
    public void RewardSplit_CapableWithRangeAndPlanned_ForMasternode(string baseName, string fieldKey)
    {
        Assert.True(PolicyCatalog.IsCapable(baseName, fieldKey));
        Assert.Equal((0L, 100L), PolicyCatalog.SafeRange(baseName, fieldKey));

        var knob = PolicyCatalog.GetPolicy(baseName).Knobs[fieldKey];
        Assert.True(knob.Planned);
        Assert.Equal("percent", knob.Unit);
    }

    // Dash's reward split is capable AND live (Planned = false)  -  the engine now patches it in
    // src/validation.cpp. (Syscoin stays planned; see the theory above.)
    [Theory]
    [InlineData(K.MinerRewardPercent)]
    [InlineData(K.GovernanceRewardPercent)]
    [InlineData(K.MasternodeRewardPercent)]
    public void RewardSplit_CapableAndLive_ForDash(string fieldKey)
    {
        Assert.True(PolicyCatalog.IsCapable("Dash", fieldKey));
        Assert.Equal((0L, 100L), PolicyCatalog.SafeRange("Dash", fieldKey));

        var knob = PolicyCatalog.GetPolicy("Dash").Knobs[fieldKey];
        Assert.False(knob.Planned);
        Assert.Equal("percent", knob.Unit);
    }

    [Theory]
    [InlineData("Bitcoin")]
    [InlineData("Pivx")]
    [InlineData("Ravencoin")]
    public void RewardSplit_NotCapable_ForNonMasternodeFamilies(string baseName)
    {
        Assert.False(PolicyCatalog.IsCapable(baseName, K.MinerRewardPercent));
        Assert.False(PolicyCatalog.IsCapable(baseName, K.GovernanceRewardPercent));
        Assert.False(PolicyCatalog.IsCapable(baseName, K.MasternodeRewardPercent));
    }

    [Theory]
    [InlineData(150, true)]   // above 100
    [InlineData(20, false)]   // inside [0,100]
    public void RewardSplit_IsUnsafe_ForDashMinerPercent(long value, bool expected)
        => Assert.Equal(expected, PolicyCatalog.IsUnsafe("Dash", K.MinerRewardPercent, value));

    [Fact]
    public void RewardSplitKeys_HasExactlyTheThreeExpectedKeys()
        => Assert.Equal(
            new[] { K.MinerRewardPercent, K.GovernanceRewardPercent, K.MasternodeRewardPercent },
            PolicyCatalog.RewardSplitKeys);

    [Fact]
    public void NonRewardSplitKnob_IsNotPlanned()
    {
        var knob = PolicyCatalog.GetPolicy("Bitcoin").Knobs[K.BlockTargetSpacingSeconds];
        Assert.False(knob.Planned);
    }
}
