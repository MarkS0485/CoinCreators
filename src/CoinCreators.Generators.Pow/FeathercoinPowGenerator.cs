using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Feathercoin clone. Feathercoin is a Bitcoin/Litecoin-derived autotools chain with the
/// <b>NeoScrypt</b> PoW (plus ACP advanced checkpointing — inherited). NeoScrypt cannot be mined in
/// managed C#, so the genesis is <b>compile-and-mine</b>: determine on the box whether the genesis
/// self-mine must grind a separate NeoScrypt <c>GetPoWHash()</c> (then pin
/// <c>hashGenesisBlock = GetHash()</c>) or whether the genesis path short-circuits the PoW check.
/// Model on <see cref="LitecoinPowGenerator"/> / <see cref="MonacoinPowGenerator"/>. Resolve the exact
/// release tag with <c>git ls-remote --tags</c> on the box.
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class FeathercoinPowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Feathercoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Feathercoin
            && string.Equals(spec.Algorithm, "neoscrypt", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "FeathercoinPowGenerator is not yet implemented (compile-and-mine neoscrypt).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
