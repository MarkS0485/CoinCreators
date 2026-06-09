using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Verge (XVG) clone. Verge (formerly DogecoinDark) is a Bitcoin/Litecoin-derived
/// autotools chain (<c>src/chainparams.cpp</c>) — multi-algo (scrypt/x17/lyra2rev2/myr-groestl/blake2s)
/// with Tor/I2P + Wraith privacy (inherited). The genesis is mined with the first algorithm (Scrypt);
/// like Litecoin, determine on the box whether the genesis self-mine must grind a separate scrypt
/// <c>GetPoWHash()</c> then pin <c>hashGenesisBlock = GetHash()</c>, or whether the genesis path
/// short-circuits the PoW check. Model on <see cref="LitecoinPowGenerator"/>.
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class VergePowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Verge;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Verge
            && string.Equals(spec.Algorithm, "scrypt", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "VergePowGenerator is not yet implemented (compile-and-mine multi-algo scrypt + Tor).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
