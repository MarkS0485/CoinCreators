using System.Text.Json;
using Foundry.Core.Models;
using Foundry.Core.Models.Recipe;
using Foundry.Core.Services.Recipe;

namespace Foundry.Core.Tests;

/// <summary>
/// Stage 4: the assembler must never emit dead (non-capable) knobs for the selected base, and must map
/// an explicit, non-default masternode reward split into the exact engine JSON shape
/// (<c>masternode.rewardSplit</c> with camelCase int <c>minerPercent</c>/<c>governancePercent</c>/
/// <c>masternodePercent</c>). A base-default split (20/20/60) and non-masternode bases emit no block.
/// </summary>
public class RecipeAssemblerPolicyTests
{
    private readonly RecipeAssembler _assembler = new();

    private static CoinRecipeForm DashForm()
    {
        var form = new CoinRecipeForm();
        form.CoinType.Family = CoinFamily.Masternode;
        form.CoinType.Base = "Dash";
        form.Identity.Name = "Test";
        form.Identity.Ticker = "TST";
        form.Masternode.MinerRewardPercent = null;
        form.Masternode.GovernanceRewardPercent = null;
        form.Masternode.MasternodeRewardPercent = null;
        return form;
    }

    private static CoinRecipeForm PowForm()
    {
        var form = new CoinRecipeForm();
        form.CoinType.Family = CoinFamily.Pow;
        form.CoinType.Base = "Bitcoin";
        form.Identity.Name = "Test";
        form.Identity.Ticker = "TST";
        form.Masternode.MinerRewardPercent = null;
        form.Masternode.GovernanceRewardPercent = null;
        form.Masternode.MasternodeRewardPercent = null;
        return form;
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void NonCapableEconomicsKnob_OnDash_IsNotEmitted()
    {
        // maxMoneySatoshis is not capable on Dash; even if posted, it must NOT appear in the recipe.
        var form = DashForm();
        form.Economics.MaxMoneySatoshis = 2_100_000_000_000_000;
        form.Economics.BlockTargetSpacingSeconds = 120; // capable on Dash -> should appear

        var root = Parse(_assembler.BuildJson(form));

        Assert.True(root.TryGetProperty("economics", out var econ));
        Assert.False(econ.TryGetProperty("maxMoneySatoshis", out _));
        Assert.True(econ.TryGetProperty("blockTargetSpacingSeconds", out _));
    }

    [Fact]
    public void RewardSplit_NonDefaultOnDash_EmitsExactBlock()
    {
        var form = DashForm();
        form.Masternode.MinerRewardPercent = 25;
        form.Masternode.GovernanceRewardPercent = 15;
        form.Masternode.MasternodeRewardPercent = 60;

        var root = Parse(_assembler.BuildJson(form));

        Assert.True(root.TryGetProperty("masternode", out var mn));
        Assert.True(mn.TryGetProperty("rewardSplit", out var split));
        Assert.Equal(25, split.GetProperty("minerPercent").GetInt32());
        Assert.Equal(15, split.GetProperty("governancePercent").GetInt32());
        Assert.Equal(60, split.GetProperty("masternodePercent").GetInt32());
    }

    [Fact]
    public void RewardSplit_DashDefault_EmitsNoMasternodeBlock()
    {
        var form = DashForm();
        form.Masternode.MinerRewardPercent = 20;
        form.Masternode.GovernanceRewardPercent = 20;
        form.Masternode.MasternodeRewardPercent = 60;

        var root = Parse(_assembler.BuildJson(form));

        Assert.False(root.TryGetProperty("masternode", out _));
    }

    [Fact]
    public void PowForm_WithRewardSplitValues_EmitsNoMasternodeBlock()
    {
        // A PoW base is not capable for the split; even non-default values must not emit the block.
        var form = PowForm();
        form.Masternode.MinerRewardPercent = 25;
        form.Masternode.GovernanceRewardPercent = 15;
        form.Masternode.MasternodeRewardPercent = 60;

        var root = Parse(_assembler.BuildJson(form));

        Assert.False(root.TryGetProperty("masternode", out _));
    }
}
