using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Generates a Litecoin (v0.21.5.5) clone. Litecoin is Bitcoin Core 0.21 lineage (autotools,
/// <c>src/chainparams.cpp</c>, <c>src/Makefile.am</c> binary names) with the Scrypt PoW, which
/// cannot be mined in managed C#, so the genesis is <b>compile-and-mine</b> (self-mining loop
/// injected per the Dash/PIVX/Raven model via <see cref="Common.GenesisH0"/>; binaries renamed via
/// <c>MakefileProgramRenamer</c>). Litecoin also carries MWEB (the unique feature), inherited.
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class LitecoinPowGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Litecoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Litecoin
            && string.Equals(spec.Algorithm, "scrypt", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "LitecoinPowGenerator is not yet implemented (compile-and-mine scrypt).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
