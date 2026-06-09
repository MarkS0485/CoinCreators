using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Komodo (KMD) clone. Komodo is <b>Zcash-derived</b> (not vanilla Bitcoin Core): Equihash
/// (200,9) PoW, dPoW/auto-checkpoint, assetchains, GPL-3.0. Its chainparams + genesis live in a Zcash
/// layout (<c>src/chainparams.cpp</c> with <c>CMutableTransaction</c> genesis builders, <c>nSolution</c>
/// equihash blocks from genesis). This is the HARDEST base:
///   - The genesis is a real Equihash block (nSolution from the solver) — no legacy/pre-fork escape
///     hatch like Bitcoin Gold, so genesis self-mine needs the Equihash solver (or Komodo's own
///     genesis-mining code path, often a <c>#define MINE_FOR_GENESIS</c> / runtime mine-on-mismatch).
///   - The build is heavy (Zcash deps: libsodium, fetch-params, custom depends/ tree).
/// Investigate on the box; an honest blocker here is an acceptable outcome.
///
/// STATUS: skeleton — implementation + proof pending on the build box (Zcash equihash genesis + build).
/// </summary>
public sealed class KomodoPowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Komodo;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Komodo
            && string.Equals(spec.Algorithm, "equihash", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "KomodoPowGenerator is not yet implemented (Zcash-derived equihash genesis + heavy build).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
