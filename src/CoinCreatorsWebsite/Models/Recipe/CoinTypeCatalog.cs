using System.Collections.Generic;

namespace CoinCreatorsWebsite.Models.Recipe;

/// <summary>
/// The known base chain for each <see cref="CoinFamily"/>: which chain it forks, the pinned base
/// version, the hash algorithm, and a sensible default genesis reward (satoshis).
/// </summary>
/// <param name="Base">Base chain name (Bitcoin|Litecoin|Dash|Pivx|Ravencoin|Elements).</param>
/// <param name="BaseVersion">Pinned upstream version string, e.g. <c>v29.1</c>.</param>
/// <param name="Algorithm">Hash algorithm: sha256d|x11|quark|x16r.</param>
/// <param name="DefaultGenesisRewardSatoshis">Default genesis coinbase reward in satoshis.</param>
public readonly record struct CoinTypeDefaults(
    string Base,
    string BaseVersion,
    string Algorithm,
    long DefaultGenesisRewardSatoshis);

/// <summary>
/// Static map of <see cref="CoinFamily"/> to its default base/version/algorithm/reward, seeded from
/// the four canonical samples (<c>D:\Claude\CoinCreators\samples\</c>). The coin-type feature owns
/// this file. The assembler/spine call <see cref="For"/> and <see cref="Contains"/>; those signatures
/// are stable. The Razor section additionally uses <see cref="All"/> to render the family selector
/// without hard-coding base/version/algorithm in the view.
/// </summary>
public static class CoinTypeCatalog
{
    private static readonly IReadOnlyDictionary<CoinFamily, CoinTypeDefaults> Map =
        new Dictionary<CoinFamily, CoinTypeDefaults>
        {
            // mvp-moon.json     — classic proof-of-work
            [CoinFamily.Pow] = new("Bitcoin", "v29.1", "sha256d", 5_000_000_000),
            // mvp-moondash.json — masternode coin
            [CoinFamily.Masternode] = new("Dash", "v23.1.3", "x11", 5_000_000_000),
            // mvp-moonstake.json — proof-of-stake coin
            [CoinFamily.Pos] = new("Pivx", "v5.6.1", "quark", 25_000_000_000),
            // mvp-moontoken.json — asset/token-layer coin
            [CoinFamily.Token] = new("Ravencoin", "v4.6.1", "x16r", 500_000_000_000),
        };

    /// <summary>Defaults for a family, falling back to the PoW/Bitcoin baseline.</summary>
    public static CoinTypeDefaults For(CoinFamily family)
        => Map.TryGetValue(family, out var defaults) ? defaults : Map[CoinFamily.Pow];

    /// <summary>True if the family has an explicit entry in the catalog.</summary>
    public static bool Contains(CoinFamily family) => Map.ContainsKey(family);

    /// <summary>Every family with its defaults, in declaration order — for rendering the selector.</summary>
    public static IReadOnlyDictionary<CoinFamily, CoinTypeDefaults> All => Map;
}
