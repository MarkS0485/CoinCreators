using System.Text.Json.Nodes;
using CoinCreatorsWebsite.Models.Recipe;

namespace CoinCreatorsWebsite.Services.Recipe;

/// <summary>
/// Maps ONE optional section of a <see cref="CoinRecipeForm"/> onto the recipe JSON object.
///
/// CONTRACT: each feature owns exactly one implementation (parameterless constructor) under
/// <c>Services\Recipe\Mappers\</c>. <see cref="RecipeAssembler"/> discovers every implementation by
/// reflection and calls <see cref="Apply"/> after the core (identity/base/algorithm/networks) is
/// already populated. Mappers only ADD optional blocks (economics/difficulty/checkpointing/rewards/
/// branding); the coin-type mapper may overwrite base/baseVersion/algorithm from the catalog.
/// </summary>
public interface IRecipeSectionMapper
{
    /// <summary>Add this section's block to <paramref name="recipe"/> using <paramref name="form"/>.</summary>
    void Apply(CoinRecipeForm form, JsonObject recipe);
}
