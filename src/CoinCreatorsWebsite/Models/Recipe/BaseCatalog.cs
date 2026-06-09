using System.Collections.Generic;
using System.Linq;

namespace CoinCreatorsWebsite.Models.Recipe;

/// <summary>
/// Availability of a base chain in the foundry.
/// </summary>
public enum BaseStatus
{
    /// <summary>Build-proven: a real generator exists and compile/mine/regtest passed. Selectable + orderable.</summary>
    Available,

    /// <summary>Researched and pinned but the per-coin generator/compile is still pending. Shown, NOT orderable.</summary>
    ComingSoon,
}

/// <summary>
/// One base chain the foundry can fork: which family it belongs to, the pinned upstream version,
/// the (primary) hash algorithm, its availability, a short marketing hook, and — for Available
/// bases — the exact repo/tag/commit the build engine clones. Mirrors the CoinCreators library
/// manifest (<c>templates/bases/manifest.json</c>): <see cref="BaseStatus.Available"/> ==
/// manifest <c>status:"current"</c> or a candidate with a proven generator; everything else is
/// <see cref="BaseStatus.ComingSoon"/>.
/// </summary>
/// <param name="Name">Base chain name — the exact key used by CoinTypeCatalog, the recipe <c>base</c>
/// field and the BuildEngine:BaseTrees config (e.g. <c>Bitcoin</c>, <c>Litecoin</c>, <c>DigiByte</c>).</param>
/// <param name="Family">The <see cref="CoinFamily"/> this base belongs to.</param>
/// <param name="BaseVersion">Pinned upstream version/tag, e.g. <c>v29.1</c>.</param>
/// <param name="Algorithm">Primary PoW hash algorithm, e.g. <c>sha256d</c>, <c>scrypt</c>, <c>groestl</c>.</param>
/// <param name="Status"><see cref="BaseStatus.Available"/> (orderable) or <see cref="BaseStatus.ComingSoon"/>.</param>
/// <param name="UniqueHook">A one-line marketing blurb describing what makes this base special.</param>
/// <param name="Repo">Upstream git repo (Available bases only; empty for coming-soon).</param>
/// <param name="Commit">Pinned commit (Available bases only; empty for coming-soon).</param>
public readonly record struct BaseInfo(
    string Name,
    CoinFamily Family,
    string BaseVersion,
    string Algorithm,
    BaseStatus Status,
    string UniqueHook,
    string Repo = "",
    string Commit = "")
{
    /// <summary>True when this base is build-proven and may be selected/ordered.</summary>
    public bool IsAvailable => Status == BaseStatus.Available;
}

/// <summary>
/// The catalog of every base chain the foundry knows about — the 4 originals plus the 5 newly
/// build-proven PoW bases (Litecoin, Monacoin, Groestlcoin, Namecoin, DigiByte) as
/// <see cref="BaseStatus.Available"/>, and the remaining researched bases as
/// <see cref="BaseStatus.ComingSoon"/> for the showcase.
///
/// This is the multi-base companion to <see cref="CoinTypeCatalog"/> (which still owns the single
/// DEFAULT base per family that the legacy 4-base flow depends on). Names match the recipe
/// <c>base</c> field, the BuildEngine:BaseTrees keys and the library's <c>BaseChain</c> enum, so a
/// selected Available base resolves to a real generator + source tree.
/// </summary>
public static class BaseCatalog
{
    private static readonly IReadOnlyList<BaseInfo> Bases = new List<BaseInfo>
    {
        // ---- Available: the 4 originals (one DEFAULT per family) ----
        new("Bitcoin", CoinFamily.Pow, "v29.1", "sha256d", BaseStatus.Available,
            "The reference proof-of-work chain — a faithful SHA-256d clone, the same wallet, RPC and everything.",
            "https://github.com/bitcoin/bitcoin.git", "fd784f277427aea7b25a8cdcd328b18a9fa64c0d"),
        new("Dash", CoinFamily.Masternode, "v23.1.3", "x11", BaseStatus.Available,
            "Collateral-backed masternode tier (DIP3/ProTx) for incentivised services and governance.",
            "https://github.com/dashpay/dash.git", ""),
        new("Pivx", CoinFamily.Pos, "v5.6.1", "quark", BaseStatus.Available,
            "Proof-of-Stake minting with Sapling shielded transactions.",
            "https://github.com/PIVX-Project/PIVX.git", ""),
        new("Ravencoin", CoinFamily.Token, "v4.6.1", "x16r", BaseStatus.Available,
            "Mine the base coin and issue your own named assets/tokens on top of it.",
            "https://github.com/RavenProject/Ravencoin.git", ""),

        // ---- Available: the 5 newly build-proven PoW bases ----
        new("Litecoin", CoinFamily.Pow, "v0.21.5.5", "scrypt", BaseStatus.Available,
            "The canonical scrypt coin + MWEB (MimbleWimble Extension Blocks) confidential transactions.",
            "https://github.com/litecoin-project/litecoin.git", "d8c8adc0b46cf96cc713455ba4aeb135efabac86"),
        new("Monacoin", CoinFamily.Pow, "v25.0.1", "lyra2rev2", BaseStatus.Available,
            "Lyra2REv2 on a clean, modern Bitcoin Core 25 base.",
            "https://github.com/monacoin-core/monacoin.git", "0f6f9ac0fd8d55bf211589d8cc381a25152d5e20"),
        new("Groestlcoin", CoinFamily.Pow, "v29.0", "groestl", BaseStatus.Available,
            "Groestl proof-of-work, ASIC-free; tracks Bitcoin Core almost verbatim.",
            "https://github.com/Groestlcoin/groestlcoin.git", "9131c967e3e9b15c9a0cd51490c871da920c745a"),
        new("Namecoin", CoinFamily.Pow, "nc29.1", "sha256d", BaseStatus.Available,
            "Merged mining + .bit name/value registration — decentralised DNS on a sha256d coin.",
            "https://github.com/namecoin/namecoin-core.git", "fed4a26fd64bf38adda80f11b8f7fdfade523e46"),
        new("DigiByte", CoinFamily.Pow, "v8.26.2", "scrypt", BaseStatus.Available,
            "Five simultaneous PoW algorithms on one chain + DigiShield real-time retarget + Odocrypt.",
            "https://github.com/DigiByte-Core/digibyte.git", "4942d9637681e178f4bc94b0b6d1c99ddd0b48d1"),

        // ---- Coming soon: researched + pinned, generator/compile pending ----
        new("Dogecoin", CoinFamily.Pow, "v1.14.9", "scrypt", BaseStatus.ComingSoon,
            "Scrypt + AuxPoW merged mining — the canonical meme-coin lineage."),
        new("Vertcoin", CoinFamily.Pow, "v23.2", "verthash", BaseStatus.ComingSoon,
            "Verthash, ASIC-resistant by design; ships its own verthash datafile."),
        new("Pepecoin", CoinFamily.Pow, "v1.0.1", "scrypt", BaseStatus.ComingSoon,
            "Scrypt + AuxPoW (ChainID 63); active meme/inscriptions community."),
        new("Florincoin", CoinFamily.Pow, "latest", "scrypt", BaseStatus.ComingSoon,
            "Scrypt + floData: up to 1080 bytes of arbitrary on-chain data per transaction."),
        new("Feathercoin", CoinFamily.Pow, "latest", "neoscrypt", BaseStatus.ComingSoon,
            "NeoScrypt + ACP (Advanced Checkpointing) anti-51% protection."),
        new("Verge", CoinFamily.Pow, "latest", "multi-algo", BaseStatus.ComingSoon,
            "Five-algo multi-algo + Tor/I2P routing + Wraith stealth transactions."),
        new("eCash", CoinFamily.Pow, "v0.29.2", "sha256d", BaseStatus.ComingSoon,
            "sha256d + Avalanche pre/post-consensus + staking proofs."),
        new("BitcoinGold", CoinFamily.Pow, "v0.17.3", "equihash", BaseStatus.ComingSoon,
            "Equihash-BTG (144,5) GPU PoW; an ASIC-resistant Equihash variant."),
        new("Komodo", CoinFamily.Pow, "latest", "equihash", BaseStatus.ComingSoon,
            "Equihash + dPoW + one-click assetchains/smartchains."),
        new("Myriadcoin", CoinFamily.Pow, "v0.14.2", "sha256d", BaseStatus.ComingSoon,
            "The original multi-algo: five simultaneous independent PoW algorithms."),
        new("Syscoin", CoinFamily.Masternode, "v4.4.0", "sha256d", BaseStatus.ComingSoon,
            "sha256d merged-mining + masternodes + NEVM (EVM sidechain) + PoDA data availability."),
        new("Particl", CoinFamily.Pos, "v27.2.3.0", "sha256d", BaseStatus.ComingSoon,
            "PoS + Confidential Transactions / RingCT + Bulletproofs + stealth addresses + cold staking."),
        new("Peercoin", CoinFamily.Pos, "latest", "sha256d", BaseStatus.ComingSoon,
            "The first Proof-of-Stake coin; sha256d PoW/PoS hybrid minting."),
    };

    /// <summary>Every known base (Available + ComingSoon), in declaration order — for the showcase.</summary>
    public static IReadOnlyList<BaseInfo> All => Bases;

    /// <summary>Look up a base by its (case-insensitive) name; null if unknown.</summary>
    public static BaseInfo? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        foreach (var b in Bases)
        {
            if (string.Equals(b.Name, name, System.StringComparison.OrdinalIgnoreCase))
            {
                return b;
            }
        }

        return null;
    }

    /// <summary>The Available (orderable) bases for a family, in declaration order.</summary>
    public static IReadOnlyList<BaseInfo> AvailableFor(CoinFamily family)
        => Bases.Where(b => b.Family == family && b.IsAvailable).ToList();

    /// <summary>True if <paramref name="name"/> is an Available base for <paramref name="family"/> (the orderable check).</summary>
    public static bool IsAvailableFor(string? name, CoinFamily family)
        => Find(name) is { } info && info.IsAvailable && info.Family == family;

    /// <summary>The family's DEFAULT base (from <see cref="CoinTypeCatalog"/>), so existing behaviour is unchanged.</summary>
    public static string DefaultFor(CoinFamily family) => CoinTypeCatalog.For(family).Base;
}
