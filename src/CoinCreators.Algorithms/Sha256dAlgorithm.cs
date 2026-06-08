using System.Security.Cryptography;

namespace CoinCreators.Algorithms;

/// <summary>
/// Bitcoin's proof of work: double SHA-256. Managed and fast enough to mine genesis blocks
/// at low difficulty; identical byte-for-byte to what the generated daemon computes.
/// </summary>
public sealed class Sha256dAlgorithm : IHashAlgorithm
{
    /// <inheritdoc/>
    public string Id => "sha256d";

    /// <inheritdoc/>
    public AlgoDescriptor Descriptor { get; } = new(
        Id: "sha256d",
        DisplayName: "SHA-256d (double SHA-256)",
        Class: AlgoClass.ClassicGpu,
        Target: HardwareTarget.Asic,
        CMineModule: "crypto/sha256",
        MinerNotes: "Bitcoin's native PoW. ASIC-dominated; not suitable for a CPU-only coin.");

    /// <inheritdoc/>
    public byte[] Hash(ReadOnlySpan<byte> header) => DoubleSha256(header);

    /// <summary>SHA-256(SHA-256(data)), returning the 32-byte digest in natural order.</summary>
    public static byte[] DoubleSha256(ReadOnlySpan<byte> data)
    {
        byte[] first = SHA256.HashData(data);
        return SHA256.HashData(first);
    }
}
