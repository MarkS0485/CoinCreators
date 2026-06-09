using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Florincoin / FLO clone. FLO is a Litecoin-derived chain (autotools,
/// <c>src/chainparams.cpp</c>) with Scrypt PoW plus <b>floData</b> (up to 1080 bytes of arbitrary
/// on-chain data per transaction) — the floData layer is inherited, no genesis work. Scrypt cannot be
/// mined in managed C#, so the genesis is <b>compile-and-mine</b>: grind the scrypt
/// <c>GetPoWHash()</c> (NOT the SHA-256d header <c>GetHash()</c>) then pin
/// <c>consensus.hashGenesisBlock = genesis.GetHash()</c>. Model closely on
/// <see cref="LitecoinPowGenerator"/>.
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class FlorincoinPowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Florincoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Florincoin
            && string.Equals(spec.Algorithm, "scrypt", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "FlorincoinPowGenerator is not yet implemented (compile-and-mine scrypt + floData).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
