using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Groestlcoin (v29.0) clone. Groestlcoin is Bitcoin Core v29 structure (CMake,
/// <c>src/kernel/chainparams.cpp</c>) but its PoW is Groestl, which cannot be mined in managed C#,
/// so the genesis is <b>compile-and-mine</b>: a self-mining loop is injected so the daemon mines its
/// own genesis on first start (like the Dash/PIVX/Raven generators via <c>GenesisH0</c>), and a
/// <c>genesis-mining.json</c> is written instead of <c>genesis.json</c>.
///
/// STATUS: skeleton — the compile-and-mine injection into a CMake/v29 tree is being implemented and
/// proven on the build box. Until then this returns a clear diagnostic rather than emitting a tree.
/// </summary>
public sealed class GroestlcoinPowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Groestlcoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Groestlcoin
            && string.Equals(spec.Algorithm, "groestl", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "GroestlcoinPowGenerator is not yet implemented (compile-and-mine groestl).")],
            new Dictionary<string, GenesisConstants>());
    }
}
