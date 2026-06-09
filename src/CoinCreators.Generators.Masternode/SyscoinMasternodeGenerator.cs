using CoinCreators.Core;
using CoinCreators.Genesis;

namespace CoinCreators.Generators.Masternode;

/// <summary>
/// Generates a Syscoin (v4.4.0) Masternode clone. Syscoin is Bitcoin Core 0.21-0.22 lineage with a
/// Dash-style masternode layer (and NEVM/EVM + PoDA data-availability — inherited features, no genesis
/// work). Its PoW is SHA-256d (merge-mined with Bitcoin). Model on
/// <see cref="DashMasternodeGenerator"/>: rewrite chain identity in <c>src/chainparams.cpp</c> per
/// network and either managed-mine the sha256d genesis (if the daemon validates the genesis PoW with
/// plain SHA-256d) or inject the <c>GenesisH0</c> self-mining loop (compile-and-mine). Determine the
/// genesis approach + masternode-payment start height on the box.
///
/// STATUS: skeleton — implemented and proven on the build box. Until then returns a diagnostic.
/// </summary>
public sealed class SyscoinMasternodeGenerator : ICoinGenerator
{
    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Syscoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Syscoin
            && string.Equals(spec.Algorithm, "sha256d", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        return new GenerationResult(
            false,
            [],
            [Diagnostic.Error("generator", "SyscoinMasternodeGenerator is not yet implemented (sha256d masternode + NEVM + PoDA).")],
            new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
    }
}
