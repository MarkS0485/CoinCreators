using System.Text.Json.Nodes;
using Foundry.Core.Models.Recipe;

namespace Foundry.Core.Services.Recipe.Mappers;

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

        // Policy-aware: never emit a knob the engine does not apply for the selected base. A value
        // posted for a non-capable knob (e.g. via tampering) is dropped here so the engine never sees a
        // dead knob  -  the authoritative PolicyValidator has already rejected such posts up-front.
        var baseName = form.CoinType.Base ?? string.Empty;

        var block = new JsonObject();

        if (economics.BlockTargetSpacingSeconds is { } spacing
            && PolicyCatalog.IsCapable(baseName, PolicyCatalog.Keys.BlockTargetSpacingSeconds))
        {
            block["blockTargetSpacingSeconds"] = spacing;
        }

        if (economics.SubsidyHalvingIntervalBlocks is { } halving
            && PolicyCatalog.IsCapable(baseName, PolicyCatalog.Keys.SubsidyHalvingIntervalBlocks))
        {
            block["subsidyHalvingIntervalBlocks"] = halving;
        }

        if (economics.InitialBlockRewardSatoshis is { } reward
            && PolicyCatalog.IsCapable(baseName, PolicyCatalog.Keys.InitialBlockRewardSatoshis))
        {
            block["initialBlockRewardSatoshis"] = reward;
        }

        if (economics.MaxMoneySatoshis is { } maxMoney
            && PolicyCatalog.IsCapable(baseName, PolicyCatalog.Keys.MaxMoneySatoshis))
        {
            block["maxMoneySatoshis"] = maxMoney;
        }

        // All four optional -> keep the base chain's economics; emit no block at all.
        if (block.Count == 0)
        {
            return;
        }

        recipe["economics"] = block;
    }
}
