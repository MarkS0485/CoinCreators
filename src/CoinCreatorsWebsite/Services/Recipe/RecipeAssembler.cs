using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoinCreatorsWebsite.Models.Recipe;

namespace CoinCreatorsWebsite.Services.Recipe;

/// <summary>
/// Builds the canonical <c>coincreators-recipe/v1</c> JSON from a <see cref="CoinRecipeForm"/>.
///
/// It first writes the CORE/required parts (schema, identity, base, baseVersion, algorithm,
/// genesisRewardSatoshis, networks) here, then discovers every <see cref="IRecipeSectionMapper"/> in
/// the executing assembly, instantiates each (parameterless ctor), and calls
/// <see cref="IRecipeSectionMapper.Apply"/> so each optional block is layered on. Returns a
/// pretty-printed JSON string.
/// </summary>
public sealed class RecipeAssembler
{
    private const string Schema = "coincreators-recipe/v1";

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly IReadOnlyList<IRecipeSectionMapper> _mappers;

    public RecipeAssembler()
    {
        _mappers = DiscoverMappers();
    }

    /// <summary>Assemble the recipe JSON for a form and return it pretty-printed.</summary>
    public string BuildJson(CoinRecipeForm form)
    {
        ArgumentNullException.ThrowIfNull(form);

        var recipe = BuildCore(form);

        foreach (var mapper in _mappers)
        {
            mapper.Apply(form, recipe);
        }

        return recipe.ToJsonString(WriteOptions);
    }

    /// <summary>The required core: schema, identity, base/version/algorithm, reward, networks.</summary>
    private static JsonObject BuildCore(CoinRecipeForm form)
    {
        return new JsonObject
        {
            ["schema"] = Schema,
            ["identity"] = new JsonObject
            {
                ["name"] = form.Identity.Name,
                ["ticker"] = form.Identity.Ticker,
                ["pszTimestamp"] = form.Identity.PszTimestamp,
                ["genesisPubKeyHex"] = form.Identity.GenesisPubKeyHex,
            },
            ["base"] = form.CoinType.Base,
            ["baseVersion"] = form.CoinType.BaseVersion,
            ["algorithm"] = form.CoinType.Algorithm,
            ["genesisRewardSatoshis"] = form.GenesisRewardSatoshis,
            ["networks"] = new JsonObject
            {
                ["main"] = Network(form.Networks.Main),
                ["testnet"] = Network(form.Networks.Testnet),
                ["regtest"] = Network(form.Networks.Regtest),
            },
        };
    }

    private static JsonObject Network(NetworkForm n) => new()
    {
        ["nTime"] = n.NTime,
        ["nBits"] = n.NBits,
        ["magicBytes"] = n.MagicBytes,
        ["p2pPort"] = n.P2pPort,
        ["rpcPort"] = n.RpcPort,
        ["bech32Hrp"] = n.Bech32Hrp,
        ["pubkeyAddressPrefix"] = n.PubkeyAddressPrefix,
        ["scriptAddressPrefix"] = n.ScriptAddressPrefix,
        ["secretKeyPrefix"] = n.SecretKeyPrefix,
    };

    private static List<IRecipeSectionMapper> DiscoverMappers()
    {
        var mapperType = typeof(IRecipeSectionMapper);
        return Assembly.GetExecutingAssembly()
            .GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false }
                        && mapperType.IsAssignableFrom(t)
                        && t.GetConstructor(Type.EmptyTypes) is not null)
            .Select(t => (IRecipeSectionMapper)Activator.CreateInstance(t)!)
            .OrderBy(m => m.GetType().Name, StringComparer.Ordinal)
            .ToList();
    }
}
