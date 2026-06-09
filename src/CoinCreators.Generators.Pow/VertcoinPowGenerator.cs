using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Vertcoin (v23.2) clone. Vertcoin is Bitcoin Core 23 lineage (autotools,
/// <c>src/kernel/chainparams.cpp</c>) with the ASIC-resistant <b>Verthash</b> PoW, which cannot be
/// mined in managed C#, so the genesis is <b>compile-and-mine</b>. Determine on the box whether the
/// genesis self-mine must grind a separate Verthash <c>GetPoWHash()</c> (and whether the verthash
/// data file must be present at mine time) or whether the genesis path short-circuits the PoW check
/// (as Monacoin's did). Model on <see cref="MonacoinPowGenerator"/> (Core-23/25 kernel/chainparams).
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class VertcoinPowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Vertcoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Vertcoin
            && string.Equals(spec.Algorithm, "verthash", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "VertcoinPowGenerator is not yet implemented (compile-and-mine verthash).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
