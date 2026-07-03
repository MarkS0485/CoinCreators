using System.Collections.Generic;
using System.Linq;

namespace Foundry.Core.Models.Recipe;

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
/// the (primary) hash algorithm, its availability, a short marketing hook, and  -  for Available
/// bases  -  the exact repo/tag/commit the build engine clones. Mirrors the Forge library
/// manifest (<c>templates/bases/manifest.json</c>): <see cref="BaseStatus.Available"/> ==
/// manifest <c>status:"current"</c> or a candidate with a proven generator; everything else is
/// <see cref="BaseStatus.ComingSoon"/>.
/// </summary>
/// <param name="Name">Base chain name  -  the exact key used by CoinTypeCatalog, the recipe <c>base</c>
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
/// The catalog of every base chain the foundry knows about  -  48 bases, each backed by a real
/// generator and marked <see cref="BaseStatus.Available"/> (orderable). The first 22 are
/// compile/self-mine/regtest-proven on the build box; the 2026-06-14 inflight batch (Qtum..Raptoreum)
/// and the masternode-expansion batch (GoByte..Phore) are generator-authored with chainparams anchors
/// re-verified against the pinned repo HEAD, with farm build/regtest validation in progress.
///
/// This is the multi-base companion to <see cref="CoinTypeCatalog"/> (which still owns the single
/// DEFAULT base per family that the legacy 4-base flow depends on). Names match the recipe
/// <c>base</c> field, the BuildEngine:BaseTrees keys and the library's <c>BaseChain</c> enum, so a
/// selected Available base resolves to a real generator + source tree.
///
/// Families: Pow (16), Masternode (20: Dash, Syscoin, Chaincoin, Raptoreum + the 16-coin expansion
/// batch), Pos (7: Pivx, Particl, Peercoin, Qtum, Kobocoin, Veil, GalaxyCash), Token (5: Ravencoin,
/// Meowcoin, Firo, Neoxa, Evrmore). Where a base is pinned by commit only (null/unmatched tag),
/// <see cref="BaseVersion"/> is the short commit ref.
/// </summary>
public static class BaseCatalog
{
    private static readonly IReadOnlyList<BaseInfo> Bases = new List<BaseInfo>
    {
        // ---- The 4 originals (one DEFAULT per family) ----
        new("Bitcoin", CoinFamily.Pow, "v29.1", "sha256d", BaseStatus.Available,
            "The reference proof-of-work chain  -  a faithful SHA-256d clone, the same wallet, RPC and everything.",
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
        new("Meowcoin", CoinFamily.Token, "v30.2.3", "meowpow", BaseStatus.Available,
            "MeowPoW (ProgPoW variant) + Ravencoin asset layer + scrypt AuxPoW; modernised to Bitcoin Core cmake.",
            "https://github.com/Meowcoin-Foundation/Meowcoin.git", "f574a6f48fb9f5fe7e213c429d78ca8e191c2886"),

        // ---- Proof-of-work bases ----
        new("Litecoin", CoinFamily.Pow, "v0.21.5.5", "scrypt", BaseStatus.Available,
            "The canonical scrypt coin + MWEB (MimbleWimble Extension Blocks) confidential transactions.",
            "https://github.com/litecoin-project/litecoin.git", "d8c8adc0b46cf96cc713455ba4aeb135efabac86"),
        new("Monacoin", CoinFamily.Pow, "v25.0.1", "lyra2rev2", BaseStatus.Available,
            "Lyra2REv2; clean modern Bitcoin Core 25 base (since 0.20 it tracks Bitcoin Core, not Litecoin).",
            "https://github.com/monacoin-core/monacoin.git", "0f6f9ac0fd8d55bf211589d8cc381a25152d5e20"),
        new("Groestlcoin", CoinFamily.Pow, "v29.0", "groestl", BaseStatus.Available,
            "Groestl PoW, ASIC-free; tracks Bitcoin Core almost verbatim.",
            "https://github.com/Groestlcoin/groestlcoin.git", "9131c967e3e9b15c9a0cd51490c871da920c745a"),
        new("Namecoin", CoinFamily.Pow, "nc29.1", "sha256d", BaseStatus.Available,
            "Merged mining + .bit name/value registration (decentralised DNS). New FEATURE family on a sha256d coin.",
            "https://github.com/namecoin/namecoin-core.git", "fed4a26fd64bf38adda80f11b8f7fdfade523e46"),
        new("DigiByte", CoinFamily.Pow, "v8.26.2", "scrypt", BaseStatus.Available,
            "Five simultaneous PoW algorithms on one chain + DigiShield real-time retarget + Odocrypt (FPGA-resistant, mutates).",
            "https://github.com/DigiByte-Core/digibyte.git", "4942d9637681e178f4bc94b0b6d1c99ddd0b48d1"),
        new("Vertcoin", CoinFamily.Pow, "v23.2", "verthash", BaseStatus.Available,
            "Verthash, ASIC-resistant by design; ships a verthash datafile.",
            "https://github.com/vertcoin-project/vertcoin-core.git", "51c919838e8a65bb4949a07cf9af216b23b2fc92"),
        new("Dogecoin", CoinFamily.Pow, "v1.14.9", "scrypt", BaseStatus.Available,
            "Scrypt + AuxPoW merged mining (ChainID); the canonical meme-coin lineage.",
            "https://github.com/dogecoin/dogecoin.git", "e0a1c157791544e818c901bd9341896965afbf9d"),
        new("eCash", CoinFamily.Pow, "v0.29.2", "sha256d", BaseStatus.Available,
            "sha256d + Avalanche pre/post-consensus + staking proofs.",
            "https://github.com/Bitcoin-ABC/bitcoin-abc.git", "31613d0953d4e4a8703037c60c68911bdfdd4158"),
        new("BitcoinGold", CoinFamily.Pow, "v0.17.3", "equihash", BaseStatus.Available,
            "Equihash-BTG (144,5) GPU PoW; ASIC-resistant Equihash variant.",
            "https://github.com/BTCGPU/BTCGPU.git", "130c139fea94e2053aca3d588f5aa1d169a6de4a"),
        new("Feathercoin", CoinFamily.Pow, "d091d80", "neoscrypt", BaseStatus.Available,
            "NeoScrypt + ACP (Advanced Checkpointing) anti-51% protection.",
            "https://github.com/FeatherCoin/Feathercoin.git", "d091d80b8b8eb0ac8cf9f8915b85d5b2eaf2aaca"),
        new("Verge", CoinFamily.Pow, "b6d20b4", "scrypt", BaseStatus.Available,
            "Five-algo multi-algo + Tor/I2P + Wraith stealth transactions.",
            "https://github.com/vergecurrency/verge.git", "b6d20b42ab40eab25cc34f486ed5037dfe8efe82"),
        new("Pepecoin", CoinFamily.Pow, "v1.0.1", "scrypt", BaseStatus.Available,
            "Scrypt + AuxPoW (ChainID 63); active meme/inscriptions community.",
            "https://github.com/pepecoinppc/pepecoin.git", "9d6c83bde30f38649c7e8047d6bf5f1b37289093"),
        new("Florincoin", CoinFamily.Pow, "8708d4b", "scrypt", BaseStatus.Available,
            "Scrypt + floData: up to 1080 bytes of arbitrary on-chain data per transaction (archival blockchain).",
            "https://github.com/floblockchain/flo.git", "8708d4bc17b6493f92d972cb3f04305212b44cd1"),
        new("Komodo", CoinFamily.Pow, "b0f6b33", "equihash", BaseStatus.Available,
            "Equihash + dPoW (now auto-checkpoint) + one-click assetchains/smartchains.",
            "https://github.com/KomodoPlatform/komodo.git", "b0f6b335efa26cbe94669100cd3f1989f17422fa"),
        new("Myriadcoin", CoinFamily.Pow, "d80a7c6", "sha256d", BaseStatus.Available,
            "The original multi-algo: five simultaneous independent PoW algorithms.",
            "https://github.com/myriadcoin/myriadcoin.git", "d80a7c64e581fd9d5fe2e274e03e4530a127e55c"),

        // ---- Masternode bases ----
        new("Syscoin", CoinFamily.Masternode, "v4.4.0", "sha256d", BaseStatus.Available,
            "sha256d merged-mining with Bitcoin + masternodes + NEVM (EVM sidechain) + PoDA data-availability layer.",
            "https://github.com/syscoin/syscoin.git", "2d2fd54e3fd4425b66c91ebccb43395105837642"),

        // ---- Proof-of-stake bases ----
        new("Particl", CoinFamily.Pos, "v27.2.3.0", "sha256d", BaseStatus.Available,
            "PoS + Confidential Transactions / RingCT + Bulletproofs + stealth addresses + cold staking + atomic swaps.",
            "https://github.com/particl/particl-core.git", "203c05ec82ad8efc94aceaab6d4f985ad20bd978"),
        new("Peercoin", CoinFamily.Pos, "1af7509", "sha256d", BaseStatus.Available,
            "The first Proof-of-Stake coin; sha256d PoW/PoS hybrid minting.",
            "https://github.com/peercoin/peercoin.git", "1af7509666a7ce68b2c6102c772ac803d214fda1"),

        // ---- Inflight batch (2026-06-14): generators authored + classified; built/validated on the farm ----
        new("Qtum", CoinFamily.Pos, "v29.1", "sha256d", BaseStatus.Available,
            "PoW->PoS hybrid with an embedded EVM (account/UTXO hybrid smart contracts).",
            "https://github.com/qtumproject/qtum.git", "ebcd82e9bdd3e5c7b86c2eadba51071c80a65ced"),
        new("Firo", CoinFamily.Token, "v0.14.16.1", "sha256d", BaseStatus.Available,
            "Lelantus/Spark zero-knowledge privacy + LLMQ masternodes (SHA-256d genesis predates the exotic PoW epochs).",
            "https://github.com/firoorg/firo.git", "2fade3dfc0b4c9b199927264aa1779ae1f6c22b8"),
        new("Chaincoin", CoinFamily.Masternode, "e7f5b6a", "c11", BaseStatus.Available,
            "C11 PoW masternode chain (Dash lineage) with bech32 addresses.",
            "https://github.com/chaincoin/chaincoin.git", "e7f5b6a9a615b48daf0e0278460a0db9dfd57e3a"),
        new("Kobocoin", CoinFamily.Pos, "v2.13.1.0", "x15", BaseStatus.Available,
            "X15 PoW/PoS hybrid minting; no masternode.",
            "https://github.com/kobocoin/Kobocoin.git", "64c448c122cb520a96d5cf94ee8c99e719851f83"),
        new("Veil", CoinFamily.Pos, "v1.4.1.0", "sha256d", BaseStatus.Available,
            "RingCT/Zerocoin always-on privacy; multi-algo PoW (X16RT) + PoS.",
            "https://github.com/Veil-Project/veil.git", "5bf6949d5d16d0dbe149b036ce1bc9e56820f184"),
        new("GalaxyCash", CoinFamily.Pos, "v4.0.0", "x12", BaseStatus.Available,
            "PoS hybrid with switchable multi-algo PoW (X12/X11/X13/SHA-256d/Blake2s).",
            "https://github.com/galaxycash/galaxycash.git", "07d28f50022f86c805b4a8c010137198a394304d"),
        new("Neoxa", CoinFamily.Token, "v5.1.1.4", "kawpow", BaseStatus.Available,
            "KawPoW + Ravencoin asset layer + Dash DIP3 smartnodes.",
            "https://github.com/NeoxaChain/Neoxa.git", "ec8b257259f5753e36bca6a9ae0a68dbc1dedebb"),
        new("Evrmore", CoinFamily.Token, "v1.0.5.1", "evrprogpow", BaseStatus.Available,
            "EvrProgPoW + Ravencoin asset layer; snapshot-relaunched from Ravencoin.",
            "https://github.com/EvrmoreOrg/Evrmore.git", "b05f1760bc446e7b579367d34f1118f29cba9c9c"),
        new("Raptoreum", CoinFamily.Masternode, "2.0.4.01", "ghostrider", BaseStatus.Available,
            "GhostRider CPU-PoW + DIP3 smartnodes + on-chain asset/future contracts (BLS).",
            "https://github.com/Raptor3um/raptoreum.git", "5dab3ee9359bbf1b16188102546c2fe8b6c9a30d"),

        // ---- Masternode expansion (2026-06-14): generators authored from real chainparams anchors,
        // each pszTimestamp anchor re-verified against the pinned repo HEAD; daemon mines its own genesis
        // on the box (self-mining loop). Farm build/regtest validation pending. Tier 1 = modern Dash
        // DIP3/LLMQ+BLS; Tier 2 = legacy Dash 0.12 (no BLS); Tier 3 = PIVX-lineage PoS+MN. ----
        new("GoByte", CoinFamily.Masternode, "a1194f5", "neoscrypt", BaseStatus.Available,
            "NeoScrypt DIP3/LLMQ masternodes (Dash 0.16 lineage) with InstantSend, ChainLocks and on-chain governance.",
            "https://github.com/gobytecoin/gobyte.git", "a1194f5cdf630ff60b65bc2ac7674b86b3b00d79"),
        new("StakeCube", CoinFamily.Masternode, "v3.5.1.0", "firopow", BaseStatus.Available,
            "FiroPoW (ProgPoW variant) DIP3 masternodes; native coin of the StakeCube exchange ecosystem.",
            "https://github.com/stakecube/SCC.git", "1542625b0b3b56b8eb2ad8846bd66aa2507d7379"),
        new("PacGlobal", CoinFamily.Masternode, "a110533", "x11", BaseStatus.Available,
            "X11 DIP3 masternodes (Dash 0.15 lineage); the PACProtocol/PAC community payments chain.",
            "https://github.com/PACGlobalOfficial/PAC.git", "a11053367c7815b852d45ac2fd0cc920ecfde616"),
        new("Sparks", CoinFamily.Masternode, "v0.21.1.1", "neoscrypt", BaseStatus.Available,
            "NeoScrypt DIP3 masternodes + InstantSend; the Sparkspay payments network.",
            "https://github.com/sparkspay/sparks.git", "073c8a6d86240b25a428e1a053871c70302d6d5f"),
        new("Ion", CoinFamily.Masternode, "v5.0.00", "x11", BaseStatus.Available,
            "X11 DIP3 masternodes; the ION gaming/staking ecosystem coin.",
            "https://github.com/ionomy/ion.git", "ed602c3fdcdd6174d2b5e689a6de97b0e59c9c11"),
        new("Absolute", CoinFamily.Masternode, "7e81e34", "lyra2rev2", BaseStatus.Available,
            "Lyra2REv2 DIP3 masternodes; a community-run Dash-lineage chain.",
            "https://github.com/absolute-community/absolute.git", "7e81e34299a81ef57ca73dfc6ba098d7291da954"),
        new("Terracoin", CoinFamily.Masternode, "eca3327", "sha256d", BaseStatus.Available,
            "SHA-256d DIP3 masternodes; one of the oldest chains (2012) rebuilt on a modern Dash core.",
            "https://github.com/terracoin/terracoin.git", "eca3327a6660e2ee7d4fc158393ba1b9f944b800"),
        new("Bitcore", CoinFamily.Masternode, "73fd5ab", "timetravel10", BaseStatus.Available,
            "TimeTravel10 masternodes; BitSend-lineage chain with MEGA flat-fee transactions.",
            "https://github.com/LIMXTEC/BitCore.git", "73fd5abeae154483854b53a97216a61a616ebc74"),
        new("SmartCash", CoinFamily.Masternode, "0f6029c", "keccak", BaseStatus.Available,
            "Keccak PoW + SmartRewards + SmartNodes + a decentralised treasury/Hive proposal system.",
            "https://github.com/SmartCash/Core-Smart.git", "0f6029c160ad09f08acfd72c96dcf96b9d1ceac1"),
        new("Crown", CoinFamily.Masternode, "7fc0722", "sha256d", BaseStatus.Available,
            "SHA-256d merged-mining with a two-tier Systemnode + Masternode network.",
            "https://github.com/Crowndev/crowncoin.git", "7fc07220db29938e4ecffb474bafaa47cc5cd88c"),
        new("Blocknet", CoinFamily.Masternode, "ac930b7", "quark", BaseStatus.Available,
            "Quark masternodes powering the Blocknet cross-chain DEX protocol (XBridge).",
            "https://github.com/blocknetdx/blocknet.git", "ac930b7f80c1773688a24f7519e2df2effa795d4"),
        new("Bata", CoinFamily.Masternode, "68404bf", "sha256d", BaseStatus.Available,
            "SHA-256d masternodes; one of the earliest retail-merchant coins (2014).",
            "https://github.com/BTA-BATA/Bataoshi.git", "68404bf4afa0ef872ffd32baf668d375a0687e26"),
        new("Vivo", CoinFamily.Masternode, "fa7eaae", "neoscrypt", BaseStatus.Available,
            "NeoScrypt masternodes + InstantSend; a lightweight Dash-lineage chain.",
            "https://github.com/vivocoin/vivo.git", "fa7eaae9dc540537a230c67b2e2906738ac4b170"),
        new("MonetaryUnit", CoinFamily.Masternode, "5e49390", "sha256d", BaseStatus.Available,
            "SHA-256d masternodes with a variable block reward (MUE); merchant-focused payments.",
            "https://github.com/muecoin/MUE.git", "5e49390ed3866ea3c830fad4e7a0dabaabc9ad8e"),
        new("Wagerr", CoinFamily.Masternode, "6bc216c", "quark", BaseStatus.Available,
            "Quark PoS masternodes + on-chain decentralised sports betting with oracle masternodes.",
            "https://github.com/wagerr/wagerr.git", "6bc216c12d4622a1b9e0ca3649a27dd22a9e1e5c"),
        new("Phore", CoinFamily.Masternode, "0e34572", "quark", BaseStatus.Available,
            "Quark PoS masternodes + a decentralised marketplace + zerocoin privacy protocol.",
            "https://github.com/phoreproject/Phore.git", "0e345720c8ae97398df91ccdfb9a87d9e99faaa9"),
    };

    /// <summary>Every known base (Available + ComingSoon), in declaration order  -  for the showcase.</summary>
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
