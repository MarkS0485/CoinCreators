using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Bitcoin Gold (BTG) clone. BTG is Bitcoin Core 0.17 lineage (autotools) with the
/// <b>Equihash-BTG (144,5)</b> PoW. Equihash is the HARD case for compile-and-mine: a block carries an
/// <c>nSolution</c> that must be a valid Equihash solution for (header, nNonce) — you cannot simply
/// increment a nonce, you must run the Equihash SOLVER for each candidate. The genesis self-mine
/// therefore needs the daemon's solver (or BTG's own genesis-mining path). Investigate on the box: BTG
/// may expose a `-mine-genesis`/`mineGenesisBlock` helper, or the regtest Equihash params (small N,k)
/// solve instantly. Determine the genesis hash function (`GetHash()` vs Equihash) the daemon checks at
/// startup and whether the genesis is PoW-checked.
///
/// STATUS: skeleton — implementation + proof pending on the build box (equihash genesis is non-trivial).
/// </summary>
public sealed class BitcoinGoldPowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.BitcoinGold;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.BitcoinGold
            && string.Equals(spec.Algorithm, "equihash", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "BitcoinGoldPowGenerator is not yet implemented (equihash genesis needs a solver).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
