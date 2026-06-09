using System.Text.Json.Nodes;
using CoinCreatorsWebsite.Models.Recipe;

namespace CoinCreatorsWebsite.Services.Recipe.Mappers;

/// <summary>
/// Owned by the Checkpointing feature. Adds the optional <c>checkpointing</c> block when there is
/// something to add: a list of static checkpoints (height pinned to a known hash) and/or a maximum
/// reorganisation depth beyond which blocks are treated as final (Dash/PIVX
/// <c>nMaxReorganizationDepth</c>).
/// </summary>
public sealed class CheckpointingMapper : IRecipeSectionMapper
{
    public void Apply(CoinRecipeForm form, JsonObject recipe)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(recipe);

        var section = form.Checkpointing;

        // Only rows with a non-empty hash (and a sensible height) become checkpoints.
        var staticArray = new JsonArray();
        foreach (var cp in section.Static)
        {
            if (cp is null || string.IsNullOrWhiteSpace(cp.Hash))
            {
                continue;
            }

            staticArray.Add(new JsonObject
            {
                ["height"] = cp.Height,
                ["hash"] = cp.Hash.Trim(),
            });
        }

        bool hasStatic = staticArray.Count > 0;
        bool hasReorgDepth = section.MaxReorgDepth is not null;

        // Nothing to add: leave the recipe untouched.
        if (!hasStatic && !hasReorgDepth)
        {
            return;
        }

        var checkpointing = new JsonObject();

        if (hasStatic)
        {
            checkpointing["static"] = staticArray;
        }

        if (hasReorgDepth)
        {
            checkpointing["maxReorgDepth"] = section.MaxReorgDepth!.Value;
        }

        recipe["checkpointing"] = checkpointing;
    }
}
