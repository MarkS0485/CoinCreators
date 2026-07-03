namespace Forge.Core;

/// <summary>The consensus family a generated coin belongs to.</summary>
public enum CoinFamily
{
    Pow,
    Masternode,
    Pos,
    Token,
}

/// <summary>The upstream chain a coin is forked from.</summary>
public enum BaseChain
{
    Bitcoin,
    Litecoin,
    Dash,
    Pivx,
    Ravencoin,
    Elements,

    // Candidate bases  -  researched and pinned in templates/bases/manifest.json, with their
    // algorithm registered in AlgorithmCatalogue. The per-coin generator + compile verification
    // is pending on the build box; see docs/design/base-roadmap.md.
    Groestlcoin,
    Namecoin,
    DigiByte,
    Syscoin,
    Particl,
    Vertcoin,
    Monacoin,
    Dogecoin,
    Ecash,
    BitcoinGold,
    Feathercoin,
    Verge,
    Pepecoin,
    Peercoin,
    Florincoin,
    Komodo,
    Myriadcoin,

    // Exotic-coins expansion  -  Ravencoin-lineage ProgPoW forks (asset/token family).
    // Generator + compile verification pending on the build box (see base-roadmap.md).
    Meowcoin,
    Evrmore,

    // Exotic-coins expansion (Stage 2)  -  Dash-lineage masternode forks, one new algo bucket each.
    // Generator authored + locally verified (forge new + chainparams brace check); C++ compile and
    // regtest genesis proof are the remaining build-box step.
    Chaincoin,
    Kobocoin,
    Neoxa,
    Raptoreum,

    // Exotic-coins expansion (Stage 2-5)  -  GalaxyCash PoS-hybrid with nVersion-dispatched multi-algo
    // GetHash() (genesis uses nVersion=9 -> X12). Generator authored + locally verified; C++ compile
    // and regtest genesis proof on the build box.
    GalaxyCash,

    // Stage-4 SHA256d-genesis forks (genesis mines SHA256d via GenesisH0; live PoW differs).
    // Qtum: cmake kernel/chainparams + brace asserts (box build needs the evmone submodule).
    // Firo: cmake; PROVEN end-to-end on the box (regtest height 0). Veil: autotools; genesis mines but
    // ConnectBlock fails on Veil's zerocoin/RingCT genesis validation (deeper Veil-specific work).
    Qtum,
    Firo,
    Veil,

    // Masternode expansion (2026-06)  -  Dash/PIVX-lineage masternode forks, one new algo bucket each.
    // Generators authored from each coin's real chainparams.cpp anchors + locally compile-verified;
    // C++ compile + regtest genesis proof on the build box is the remaining step.
    // Tier 1 (modern Dash DIP3/LLMQ + BLS): GoByte, StakeCube, PacGlobal, Sparks, Ion, Absolute.
    GoByte,
    StakeCube,
    PacGlobal,
    Sparks,
    Ion,
    Absolute,

    // Tier 2 (legacy Dash 0.12 masternode list, no BLS): Terracoin, Bitcore, SmartCash, Crown, Blocknet, Bata, Vivo.
    Terracoin,
    Bitcore,
    SmartCash,
    Crown,
    Blocknet,
    Bata,
    Vivo,

    // Tier 3 (PIVX-lineage PoS + legacy masternodes; genesis is a PoW block mined by the daemon):
    // MonetaryUnit, Wagerr, Phore.
    MonetaryUnit,
    Wagerr,
    Phore,
}

/// <summary>Severity of a generation diagnostic.</summary>
public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}
