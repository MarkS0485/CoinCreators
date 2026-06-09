using System.Text.Json.Nodes;
using CoinCreatorsWebsite.Models.Recipe;

namespace CoinCreatorsWebsite.Services.Recipe.Mappers;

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

        if (section.PowTargetTimespanSeconds is null
            && section.AllowMinDifficultyBlocks is null
            && section.NoRetargeting is null)
        {
            return;
        }

        var difficulty = new JsonObject();

        if (section.PowTargetTimespanSeconds is int timespan)
        {
            difficulty["powTargetTimespanSeconds"] = timespan;
        }

        if (section.AllowMinDifficultyBlocks is bool allowMin)
        {
            difficulty["allowMinDifficultyBlocks"] = allowMin;
        }

        if (section.NoRetargeting is bool noRetargeting)
        {
            difficulty["noRetargeting"] = noRetargeting;
        }

        recipe["difficulty"] = difficulty;
    }
}
