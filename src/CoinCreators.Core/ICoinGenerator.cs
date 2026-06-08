using CoinCreators.Algorithms;
using CoinCreators.Genesis;

namespace CoinCreators.Core;

/// <summary>Inputs a generator needs at run time.</summary>
public sealed record GenerationContext(string BaseTreePath, string OutputPath, IHashAlgorithm Algorithm);

/// <summary>A file the generator produced or modified, recorded by repo-relative path.</summary>
public sealed record GeneratedFile(string RelativePath, string Note);

/// <summary>The outcome of a generation run.</summary>
public sealed record GenerationResult(
    bool Success,
    IReadOnlyList<GeneratedFile> Files,
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyDictionary<string, GenesisConstants> Genesis);

/// <summary>
/// A coin generator: turns a validated <see cref="CoinSpec"/> into a buildable source tree for a
/// particular <see cref="BaseChain"/> and <see cref="CoinFamily"/>.
/// </summary>
public interface ICoinGenerator
{
    CoinFamily Family { get; }

    BaseChain Base { get; }

    bool CanGenerate(CoinSpec spec);

    GenerationResult Generate(CoinSpec spec, GenerationContext context);
}
