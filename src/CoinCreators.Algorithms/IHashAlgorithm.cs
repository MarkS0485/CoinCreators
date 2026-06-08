namespace CoinCreators.Algorithms;

/// <summary>
/// A proof-of-work hash function. <see cref="Hash"/> takes a serialized 80-byte block
/// header and returns the 32-byte PoW digest in Bitcoin's internal (little-endian) byte
/// order — the value that is compared against the difficulty target.
/// </summary>
/// <remarks>
/// Note the distinction the foundry relies on: a block's <i>identifier</i> hash
/// (<c>hashGenesisBlock</c>) is always SHA-256d of the header, whereas its <i>PoW</i> hash
/// is whatever this algorithm computes. For SHA-256d coins they coincide; for Scrypt/X16R/
/// RandomX coins they differ, and only the PoW hash feeds the target comparison.
/// </remarks>
public interface IHashAlgorithm
{
    /// <summary>Stable lowercase identifier, e.g. <c>"sha256d"</c>.</summary>
    string Id { get; }

    /// <summary>Static metadata describing the algorithm and its hardware class.</summary>
    AlgoDescriptor Descriptor { get; }

    /// <summary>Computes the PoW digest of a block header (internal byte order).</summary>
    byte[] Hash(ReadOnlySpan<byte> header);
}
