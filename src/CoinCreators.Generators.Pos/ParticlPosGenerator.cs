using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pos;

/// <summary>
/// Generates a Particl (Core 26) PoS clone. Particl is a modern Bitcoin Core 26 base with
/// Proof-of-Stake + Confidential Transactions / RingCT privacy (inherited). Model on
/// <see cref="PivxPosGenerator"/>: rewrite chain identity in <c>chainparams.cpp</c> per network and
/// either managed-mine or compile-and-mine the genesis (determine the genesis PoW + the PoS
/// activation height on the box; pull staking activation low like PIVX so a fresh regtest chain
/// reaches genesis). Particl genesis is a PoW block (verify the algorithm) — a SHA-256d self-mine
/// likely suffices if the genesis isn't PoW-checked at startup.
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class ParticlPosGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pos;

    public BaseChain Base => BaseChain.Particl;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Particl
            && string.Equals(spec.Algorithm, "sha256d", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "ParticlPosGenerator is not yet implemented (PoS + RingCT).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
