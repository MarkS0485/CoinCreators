using CoinCreators.Algorithms;

namespace CoinCreators.Core;

/// <summary>
/// Selects the matching <see cref="ICoinGenerator"/> for a recipe and runs it, after validating
/// the recipe and resolving its algorithm.
/// </summary>
public sealed class GenerationPipeline
{
    private readonly IReadOnlyList<ICoinGenerator> _generators;
    private readonly IAlgorithmCatalogue _algorithms;

    public GenerationPipeline(IEnumerable<ICoinGenerator> generators, IAlgorithmCatalogue algorithms)
    {
        ArgumentNullException.ThrowIfNull(generators);
        _generators = [.. generators];
        _algorithms = algorithms ?? throw new ArgumentNullException(nameof(algorithms));
    }

    /// <summary>
    /// Validates, resolves the algorithm and generator, and generates into <paramref name="outputPath"/>.
    /// On validation failure or no matching generator, returns an unsuccessful result with diagnostics
    /// (no files written).
    /// </summary>
    public GenerationResult Run(CoinSpec spec, string baseTreePath, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseTreePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        IReadOnlyList<Diagnostic> problems = RecipeValidator.Validate(spec);
        if (problems.Any(p => p.Severity == DiagnosticSeverity.Error))
        {
            return Fail(problems);
        }

        if (!_algorithms.Contains(spec.Algorithm))
        {
            return Fail([Diagnostic.Error("algorithm", $"unknown algorithm '{spec.Algorithm}'")]);
        }

        ICoinGenerator? generator = _generators.FirstOrDefault(g => g.Base == spec.Base && g.CanGenerate(spec));
        if (generator is null)
        {
            return Fail([Diagnostic.Error("generator", $"no generator for base '{spec.Base}'")]);
        }

        IHashAlgorithm algorithm = _algorithms.Resolve(spec.Algorithm);
        var context = new GenerationContext(baseTreePath, outputPath, algorithm);
        return generator.Generate(spec, context);
    }

    private static GenerationResult Fail(IReadOnlyList<Diagnostic> diagnostics) =>
        new(false, [], diagnostics, new Dictionary<string, Genesis.GenesisConstants>());
}
