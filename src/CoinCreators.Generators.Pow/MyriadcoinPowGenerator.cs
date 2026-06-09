using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Myriadcoin clone — the original multi-algo chain (5 simultaneous PoW algorithms:
/// sha256d/scrypt/myr-groestl/argon2d/yescrypt). Myriadcoin is Bitcoin Core ~0.14 lineage (autotools,
/// <c>src/chainparams.cpp</c>), so it likely needs the ubuntu:20.04 container (very old toolchain).
/// The genesis is mined with one algorithm (verify which — likely SHA-256d). Model on
/// <see cref="LitecoinPowGenerator"/> (compile-and-mine) — if the genesis algo is sha256d and the
/// genesis is PoW-checked, grind that hash; determine the multi-algo block-version/algo selection on
/// the box (Myriadcoin encodes the algo in nVersion).
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class MyriadcoinPowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Myriadcoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Myriadcoin
            && string.Equals(spec.Algorithm, "sha256d", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "MyriadcoinPowGenerator is not yet implemented (original multi-algo).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
