using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Monacoin (Core 25) clone. Monacoin tracks Bitcoin Core 25 (autotools) with the
/// Lyra2REv2 PoW, which cannot be mined in managed C#, so the genesis is <b>compile-and-mine</b>
/// (self-mining loop injected per the Dash/PIVX/Raven model via <see cref="Common.GenesisH0"/>).
/// Verify whether Core 25 uses <c>src/kernel/chainparams.cpp</c> or <c>src/chainparams.cpp</c> and
/// whether binaries are renamed via CMake or <c>src/Makefile.am</c> on the box.
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class MonacoinPowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Monacoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Monacoin
            && string.Equals(spec.Algorithm, "lyra2rev2", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "MonacoinPowGenerator is not yet implemented (compile-and-mine lyra2rev2).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
