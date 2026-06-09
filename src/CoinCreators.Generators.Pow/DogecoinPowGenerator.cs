using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Dogecoin (v1.14.9) clone. Dogecoin is Bitcoin Core ~0.21 lineage (autotools,
/// <c>src/chainparams.cpp</c>, <c>src/Makefile.am</c> binary names) with Scrypt PoW + AuxPoW merged
/// mining (the AuxPoW layer is inherited, no genesis work). Scrypt cannot be mined in managed C#, so
/// the genesis is <b>compile-and-mine</b>, and — exactly like Litecoin — the self-mine loop must grind
/// the scrypt <c>GetPoWHash()</c> (NOT the SHA-256d header <c>GetHash()</c> the assert checks), then
/// pin <c>consensus.hashGenesisBlock = genesis.GetHash()</c>. Model on
/// <see cref="LitecoinPowGenerator"/>; verify Dogecoin's <c>CreateGenesisBlock</c> arg order and
/// whether AuxPoW affects the genesis nVersion (it should not).
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class DogecoinPowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Dogecoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Dogecoin
            && string.Equals(spec.Algorithm, "scrypt", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "DogecoinPowGenerator is not yet implemented (compile-and-mine scrypt + auxpow).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
