namespace CoinCreators.Core;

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
}

/// <summary>Severity of a generation diagnostic.</summary>
public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}
