using System.Text.Json.Nodes;
using Foundry.Core.Models.Recipe;

namespace Foundry.Core.Services.Recipe.Mappers;

/// <summary>
/// Owned by the Difficulty feature. Adds the optional <c>difficulty</c> block, including ONLY the
/// fields the user actually set. If every field is null the block is omitted entirely, so an
/// untouched section round-trips to "base chain default".
/// </summary>
public sealed class DifficultyMapper : IRecipeSectionMapper
{
    public void Apply(CoinRecipeForm form, JsonObject recipe)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(recipe);

        var section = form.Difficulty;

        // Policy-aware: never emit a knob the engine does not apply for the selected base (e.g.
        // powTargetTimespanSeconds is not capable on the PoS family). Non-capable values are dropped;
        // the authoritative PolicyValidator has already rejected any tampered post up-front.
        var baseName = form.CoinType.Base ?? string.Empty;

        var difficulty = new JsonObject();

        if (section.PowTargetTimespanSeconds is int timespan
            && PolicyCatalog.IsCapable(baseName, PolicyCatalog.Keys.PowTargetTimespanSeconds))
        {
            difficulty["powTargetTimespanSeconds"] = timespan;
        }

        if (section.AllowMinDifficultyBlocks is bool allowMin
            && PolicyCatalog.IsCapable(baseName, PolicyCatalog.Keys.AllowMinDifficultyBlocks))
        {
            difficulty["allowMinDifficultyBlocks"] = allowMin;
        }

        if (section.NoRetargeting is bool noRetargeting
            && PolicyCatalog.IsCapable(baseName, PolicyCatalog.Keys.NoRetargeting))
        {
            difficulty["noRetargeting"] = noRetargeting;
        }

        // All fields null/non-capable -> keep the base chain's difficulty; emit no block at all.
        if (difficulty.Count == 0)
        {
            return;
        }

        recipe["difficulty"] = difficulty;
    }
}
