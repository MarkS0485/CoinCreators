using CoinCreators.Algorithms;

namespace CoinCreators.Core;

/// <summary>Resolves a PoW algorithm by its recipe id.</summary>
public interface IAlgorithmCatalogue
{
    /// <summary>True if the id is known.</summary>
    bool Contains(string algorithmId);

    /// <summary>Resolves an algorithm, throwing if unknown.</summary>
    IHashAlgorithm Resolve(string algorithmId);

    /// <summary>All registered algorithm descriptors.</summary>
    IReadOnlyList<AlgoDescriptor> Descriptors { get; }
}

/// <summary>The built-in catalogue. For the MVP it knows only SHA-256d.</summary>
public sealed class AlgorithmCatalogue : IAlgorithmCatalogue
{
    private readonly Dictionary<string, IHashAlgorithm> _algorithms;

    public AlgorithmCatalogue()
    {
        _algorithms = new Dictionary<string, IHashAlgorithm>(StringComparer.OrdinalIgnoreCase)
        {
            ["sha256d"] = new Sha256dAlgorithm(),
        };
    }

    public bool Contains(string algorithmId)
    {
        ArgumentNullException.ThrowIfNull(algorithmId);
        return _algorithms.ContainsKey(algorithmId);
    }

    public IHashAlgorithm Resolve(string algorithmId)
    {
        ArgumentNullException.ThrowIfNull(algorithmId);
        if (!_algorithms.TryGetValue(algorithmId, out IHashAlgorithm? algo))
        {
            throw new KeyNotFoundException($"unknown algorithm '{algorithmId}'");
        }

        return algo;
    }

    public IReadOnlyList<AlgoDescriptor> Descriptors =>
        [.. _algorithms.Values.Select(a => a.Descriptor)];
}
