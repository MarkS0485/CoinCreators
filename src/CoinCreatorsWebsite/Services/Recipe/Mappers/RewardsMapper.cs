using System.Text.Json.Nodes;
using CoinCreatorsWebsite.Models.Recipe;

namespace CoinCreatorsWebsite.Services.Recipe.Mappers;

/// <summary>
/// Owned by the Rewards / lottery feature. Adds the optional <c>rewards</c> block ONLY when the user
/// enabled lottery blocks; otherwise the block is omitted entirely (the base chain's flat subsidy
/// schedule is kept). The emitted shape matches the <c>coincreators-recipe/v1</c> schema exactly:
/// <c>rewards.lottery</c> with camelCase keys <c>enabled</c>, <c>oneIn</c>, <c>bonusMultiplier</c>.
/// Semantics (see <c>CoinCreators.Core.LotterySpec</c>): a deterministic, consensus-safe bonus is
/// paid when <c>prevHash % oneIn == 0</c>, multiplying the block subsidy by <c>bonusMultiplier</c>.
/// </summary>
public sealed class RewardsMapper : IRecipeSectionMapper
{
    public void Apply(CoinRecipeForm form, JsonObject recipe)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(recipe);

        var lottery = form.Rewards.Lottery;

        // Opt-in: when lottery is off, emit no rewards block at all.
        if (!lottery.Enabled)
        {
            return;
        }

        recipe["rewards"] = new JsonObject
        {
            ["lottery"] = new JsonObject
            {
                ["enabled"] = true,
                ["oneIn"] = lottery.OneIn,
                ["bonusMultiplier"] = lottery.BonusMultiplier,
            },
        };
    }
}
