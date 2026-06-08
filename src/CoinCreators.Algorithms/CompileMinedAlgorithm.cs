namespace CoinCreators.Algorithms;

/// <summary>
/// A PoW algorithm that is deliberately NOT computed in managed code. Exotic algorithms (X11,
/// Quark, X16R, …) have no reliable C# implementation, so the generated coin's <i>own daemon</i>
/// mines its genesis via compile-and-mine (GenesisH0). This type exists so such algorithms are
/// first-class catalogue entries (recipes validate, the pipeline resolves them) while making it
/// explicit that <see cref="Hash"/> must never be called — it throws by design.
/// </summary>
public sealed class CompileMinedAlgorithm : IHashAlgorithm
{
    public CompileMinedAlgorithm(AlgoDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Descriptor = descriptor;
    }

    /// <inheritdoc/>
    public string Id => Descriptor.Id;

    /// <inheritdoc/>
    public AlgoDescriptor Descriptor { get; }

    /// <inheritdoc/>
    public byte[] Hash(ReadOnlySpan<byte> header) =>
        throw new NotSupportedException(
            $"'{Id}' is mined by the generated daemon (compile-and-mine), not in managed code.");
}
