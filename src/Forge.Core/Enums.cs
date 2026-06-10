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

    // Candidate bases — researched and pinned in templates/bases/manifest.json, with their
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

    // Exotic-coins expansion — Ravencoin-lineage ProgPoW forks (asset/token family).
    // Generator + compile verification pending on the build box (see base-roadmap.md).
    Meowcoin,
    Evrmore,
}

/// <summary>Severity of a generation diagnostic.</summary>
public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}
