using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pos;

/// <summary>
/// Generates a Peercoin (PPC) clone — the first Proof-of-Stake coin (a PoW/PoS hybrid). Peercoin is
/// Bitcoin-derived; its genesis is a SHA-256d PoW block. Model on <see cref="PivxPosGenerator"/> and
/// <see cref="ParticlPosGenerator"/>: rewrite chain identity in chainparams.cpp per network and
/// self-mine the SHA-256d genesis (GenesisH0 / Monacoin-style loop) if it is PoW-checked at startup;
/// a managed-mine may also be possible. Determine the chainparams path, genesis approach, and any
/// minting/stake activation height on the box (pull it low so a fresh chain works).
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class PeercoinPosGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pos;

    public BaseChain Base => BaseChain.Peercoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Peercoin
            && string.Equals(spec.Algorithm, "sha256d", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "PeercoinPosGenerator is not yet implemented (first-PoS sha256d hybrid).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
