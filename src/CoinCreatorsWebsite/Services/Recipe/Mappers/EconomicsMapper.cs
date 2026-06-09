using System.Text.Json.Nodes;
using CoinCreatorsWebsite.Models.Recipe;

namespace CoinCreatorsWebsite.Services.Recipe.Mappers;

/// <summary>
/// Owned by the Economics feature. Adds the optional <c>economics</c> block, containing ONLY the
/// fields the user set (null = keep the base chain's value). If every field is null the block is
/// omitted entirely. Keys are the exact camelCase names the <c>coincreators-recipe/v1</c> schema
/// expects: <c>blockTargetSpacingSeconds</c>, <c>subsidyHalvingIntervalBlocks</c>,
/// <c>initialBlockRewardSatoshis</c>, <c>maxMoneySatoshis</c>.
/// </summary>
public sealed class EconomicsMapper : IRecipeSectionMapper
{
    public void Apply(CoinRecipeForm form, JsonObject recipe)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(recipe);

        var economics = form.Economics;

        var block = new JsonObject();

        if (economics.BlockTargetSpacingSeconds is { } spacing)
        {
            block["blockTargetSpacingSeconds"] = spacing;
        }

        if (economics.SubsidyHalvingIntervalBlocks is { } halving)
        {
            block["subsidyHalvingIntervalBlocks"] = halving;
        }

        if (economics.InitialBlockRewardSatoshis is { } reward)
        {
            block["initialBlockRewardSatoshis"] = reward;
        }

        if (economics.MaxMoneySatoshis is { } maxMoney)
        {
            block["maxMoneySatoshis"] = maxMoney;
        }

        // All four optional → keep the base chain's economics; emit no block at all.
        if (block.Count == 0)
        {
            return;
        }

        recipe["economics"] = block;
    }
}
