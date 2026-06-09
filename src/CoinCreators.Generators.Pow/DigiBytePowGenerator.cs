using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a DigiByte (v8.26.2) clone. DigiByte is Bitcoin Core 26 lineage (autotools), a
/// MULTI-ALGO chain (sha256d/scrypt/skein/qubit/odocrypt) whose genesis is mined with Scrypt; Scrypt
/// cannot be mined in managed C#, so the genesis is <b>compile-and-mine</b> (self-mining loop injected
/// per the Litecoin/Monacoin model). Like Litecoin, DigiByte's PoW check uses a separate
/// <c>GetPoWHash()</c> distinct from the SHA-256d header <c>GetHash()</c> — verify on the box whether
/// the genesis self-mine must grind the PoW hash (scrypt) or the header hash, and whether DigiShield/
/// multi-algo activation needs any preamble.
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class DigiBytePowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.DigiByte;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.DigiByte
            && string.Equals(spec.Algorithm, "scrypt", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "DigiBytePowGenerator is not yet implemented (compile-and-mine scrypt multi-algo).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
