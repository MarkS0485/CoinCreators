using System.Text.Json.Nodes;
using CoinCreatorsWebsite.Models.Recipe;

namespace CoinCreatorsWebsite.Services.Recipe.Mappers;

/// <summary>
/// Owned by the Coin-types + branding feature.
///
/// Runs AFTER <see cref="RecipeAssembler"/> has written the core keys
/// (<c>base</c>/<c>baseVersion</c>/<c>algorithm</c> from the posted form). It re-derives those three
/// canonically so the emitted recipe is always internally consistent: when the customer picked a
/// build-proven base that is <see cref="BaseStatus.Available"/> for the chosen
/// <see cref="CoinFamily"/> (e.g. one of the PoW bases Bitcoin/Litecoin/Monacoin/Groestlcoin/
/// Namecoin/DigiByte), its pinned version + algorithm are used; otherwise it falls back to the
/// family DEFAULT from <see cref="CoinTypeCatalog"/> (preserving the original 4-base behaviour when
/// no/an invalid base is posted). It then layers on the optional <c>branding</c> block, including
/// only the non-empty fields with the exact camelCase keys the generator expects.
/// </summary>
public sealed class CoinTypeMapper : IRecipeSectionMapper
{
    public void Apply(CoinRecipeForm form, JsonObject recipe)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(recipe);

        // Resolve the canonical base for the chosen family. Honour the picked base only when it is
        // a build-proven (Available) base for that family; otherwise fall back to the family default.
        var family = form.CoinType.Family;
        if (BaseCatalog.IsAvailableFor(form.CoinType.Base, family)
            && BaseCatalog.Find(form.CoinType.Base) is { } picked)
        {
            recipe["base"] = picked.Name;
            recipe["baseVersion"] = picked.BaseVersion;
            recipe["algorithm"] = picked.Algorithm;
        }
        else
        {
            var defaults = CoinTypeCatalog.For(family);
            recipe["base"] = defaults.Base;
            recipe["baseVersion"] = defaults.BaseVersion;
            recipe["algorithm"] = defaults.Algorithm;
        }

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
