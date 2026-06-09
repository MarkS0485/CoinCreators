using System.Text;

namespace CoinCreators.Generators.Common;

/// <summary>
/// Builds the C++ that replaces a base chain's compiled-in <c>vFixedSeeds = …;</c> assignment with
/// the recipe's configured seed nodes. Used by the Dash / PIVX / Ravencoin generators (the Bitcoin
/// generator inlines the same shape). When a network configures no seeds the generators leave the
/// base seeds untouched and never call this.
/// </summary>
public static class SeedNodes
{
    /// <summary>
    /// Returns the replacement for a <c>vFixedSeeds = …;</c> line: clear the compiled fixed seeds,
    /// clear the base DNS seeds, then emplace each configured seed. A seed string is emitted verbatim
    /// (the recipe validator restricts it to an IPv4/DNS charset, so it is injection-safe). Bitcoin
    /// resolves each <c>vSeeds</c> entry through the system resolver, so a literal IP resolves to
    /// itself and works as a seed.
    /// </summary>
    /// <param name="seeds">Configured seed hosts (host or host:port).</param>
    /// <param name="twoArg">True to emit the <c>emplace_back("host", false)</c> form used by PIVX and
    /// Ravencoin; false for the single-argument <c>emplace_back("host")</c> form used by Bitcoin/Dash.</param>
    /// <param name="indent">Leading whitespace applied to the added lines.</param>
    public static string ReplacementForFixedSeeds(IReadOnlyList<string> seeds, bool twoArg, string indent = "        ")
    {
        ArgumentNullException.ThrowIfNull(seeds);

        var sb = new StringBuilder("vFixedSeeds.clear();");
        sb.Append('\n').Append(indent).Append("vSeeds.clear();");
        foreach (string seed in seeds)
        {
            sb.Append('\n').Append(indent).Append("vSeeds.emplace_back(\"").Append(seed).Append('"');
            if (twoArg)
            {
                sb.Append(", false");
            }

            sb.Append(");");
        }

        return sb.ToString();
    }
}
