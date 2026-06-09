using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Pepecoin (v1.0.1) clone. Pepecoin is adapted from Dogecoin Core (autotools,
/// <c>src/chainparams.cpp</c>) with Scrypt PoW + AuxPoW (ChainID 63) — a Luckycoin/Dogecoin lineage.
/// Scrypt cannot be mined in managed C#, so the genesis is <b>compile-and-mine</b>, grinding the
/// scrypt <c>GetPoWHash()</c> then pinning <c>hashGenesisBlock = GetHash()</c>. Model closely on
/// <see cref="LitecoinPowGenerator"/> (and <see cref="DogecoinPowGenerator"/> once it lands — Pepecoin
/// shares Dogecoin's multi-era consensus structure if present).
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class PepecoinPowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Pepecoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Pepecoin
            && string.Equals(spec.Algorithm, "scrypt", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "PepecoinPowGenerator is not yet implemented (compile-and-mine scrypt + auxpow).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
