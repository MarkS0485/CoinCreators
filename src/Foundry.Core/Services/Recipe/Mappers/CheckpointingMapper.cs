using System.Text.Json.Nodes;
using Foundry.Core.Models.Recipe;

namespace Foundry.Core.Services.Recipe.Mappers;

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

        // Policy-aware: maxReorgDepth is only emitted when the engine applies it for the selected base
        // (capable only on the PoS family today). A value posted for a non-capable base is dropped; the
        // authoritative PolicyValidator has already rejected any tampered post up-front. Static
        // checkpoints are not a policy knob and are always honoured.
        var baseName = form.CoinType.Base ?? string.Empty;

        bool hasStatic = staticArray.Count > 0;
        bool hasReorgDepth = section.MaxReorgDepth is not null
            && PolicyCatalog.IsCapable(baseName, PolicyCatalog.Keys.MaxReorgDepth);

        // Auto-anchoring is a build-pipeline directive, not a chainparams patch: a brand-new coin has no
        // chain to checkpoint, so the build box mines the chain and bakes real checkpoints in. We emit the
        // directive whenever the user opted in; the count is clamped to the form's 1..3 contract.
        bool hasAutoAnchor = section.EnableAutoAnchor;
        int autoAnchorCount = Math.Clamp(section.AutoAnchorCount, 1, 3);

        // Nothing to add: leave the recipe untouched.
        if (!hasStatic && !hasReorgDepth && !hasAutoAnchor)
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

        if (hasAutoAnchor)
        {
            checkpointing["autoAnchor"] = true;
            checkpointing["autoAnchorCount"] = autoAnchorCount;
        }

        recipe["checkpointing"] = checkpointing;
    }
}
