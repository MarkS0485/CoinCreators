using System.Numerics;
using CoinCreators.Genesis;

namespace CoinCreators.Templates;

/// <summary>
/// Renders a compact <c>nBits</c> value as the 64-hex-char (32-byte, big-endian) uint256 literal
/// Bitcoin Core expects for <c>consensus.powLimit</c>. The foundry sets <c>powLimit == target(nBits)</c>
/// so a freshly-mined genesis (mined to that same target) passes <c>CheckProofOfWork</c> on startup.
/// </summary>
public static class PowLimitFormatter
{
    /// <summary>Big-endian 64-char lowercase hex of the target implied by <paramref name="nBits"/>.</summary>
    public static string ToUint256Hex(uint nBits)
    {
        BigInteger target = GenesisMiner.CompactToTarget(nBits);
        if (target < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(nBits), "target must be non-negative");
        }

        byte[] be = target.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (be.Length > 32)
        {
            throw new ArgumentOutOfRangeException(nameof(nBits), "target exceeds 256 bits");
        }

        Span<byte> padded = stackalloc byte[32];
        be.CopyTo(padded[(32 - be.Length)..]);
        return Convert.ToHexStringLower(padded);
    }
}
