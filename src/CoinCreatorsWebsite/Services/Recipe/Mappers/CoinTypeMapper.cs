using System.Text.Json.Nodes;
using CoinCreatorsWebsite.Models.Recipe;

namespace CoinCreatorsWebsite.Services.Recipe.Mappers;

/// <summary>
/// Owned by the Coin-types + branding feature.
///
/// Runs AFTER <see cref="RecipeAssembler"/> has written the core keys
/// (<c>base</c>/<c>baseVersion</c>/<c>algorithm</c> from the posted form). It re-derives those three
/// from <see cref="CoinTypeCatalog"/> using the chosen <see cref="CoinFamily"/> so the emitted recipe
/// is always internally consistent with the selected family, regardless of what the (auto-filled)
/// form fields contained. It then layers on the optional <c>branding</c> block, including only the
/// non-empty fields with the exact camelCase keys the generator expects.
/// </summary>
public sealed class CoinTypeMapper : IRecipeSectionMapper
{
    public void Apply(CoinRecipeForm form, JsonObject recipe)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(recipe);

        // Keep base/baseVersion/algorithm canonical for the chosen family.
        var defaults = CoinTypeCatalog.For(form.CoinType.Family);
        recipe["base"] = defaults.Base;
        recipe["baseVersion"] = defaults.BaseVersion;
        recipe["algorithm"] = defaults.Algorithm;

        // Optional branding overrides: only emit fields the customer actually filled in.
        var branding = new JsonObject();
        AddIfPresent(branding, "binaryName", form.Branding.BinaryName);
        AddIfPresent(branding, "brandName", form.Branding.BrandName);
        AddIfPresent(branding, "confFileName", form.Branding.ConfFileName);
        AddIfPresent(branding, "dataDirUnix", form.Branding.DataDirUnix);
        AddIfPresent(branding, "dataDirOther", form.Branding.DataDirOther);

        if (branding.Count > 0)
        {
            recipe["branding"] = branding;
        }
    }

    private static void AddIfPresent(JsonObject target, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            target[key] = value.Trim();
        }
    }
}
