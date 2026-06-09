using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates an eCash (Bitcoin ABC) clone. eCash is sha256d (merge-mineable) with Avalanche
/// pre/post-consensus (inherited). Bitcoin ABC's chainparams have DIVERGED from upstream Bitcoin Core
/// (its own layout, avalanche params, cashaddr), so anchors will NOT match the Bitcoin generator —
/// extract them from the real ABC source. Build system is CMake. The genesis is a sha256d PoW block,
/// so a compile-and-mine nonce grind (Monacoin/Bitcoin style) applies; verify on the box whether the
/// genesis is PoW-checked at startup and patch ABC's chainparams (params.cpp / chainparams.cpp).
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class EcashPowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Ecash;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Ecash
            && string.Equals(spec.Algorithm, "sha256d", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "EcashPowGenerator is not yet implemented (sha256d + Avalanche; ABC-diverged chainparams).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
