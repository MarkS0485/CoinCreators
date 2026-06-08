namespace CoinCreators.Core;

/// <summary>A structured generation/validation message.</summary>
public sealed record Diagnostic(DiagnosticSeverity Severity, string Code, string Message)
{
    public static Diagnostic Error(string code, string message) => new(DiagnosticSeverity.Error, code, message);

    public static Diagnostic Warning(string code, string message) => new(DiagnosticSeverity.Warning, code, message);

    public static Diagnostic Info(string code, string message) => new(DiagnosticSeverity.Info, code, message);

    public override string ToString() => $"{Severity.ToString().ToUpperInvariant()} {Code}: {Message}";
}
