using System.Numerics;
using CoinCreators.Algorithms;

namespace CoinCreators.Genesis;

/// <summary>
/// Searches for a genesis nonce whose PoW hash meets the difficulty target. The single most
/// correctness-critical path in the foundry: the constants it returns are written into the
/// generated <c>chainparams.cpp</c>, and the daemon will <c>assert</c> on startup if they are
/// wrong by a single bit.
/// </summary>
public static class GenesisMiner
{
    /// <summary>
    /// Mines a genesis block. Increments the nonce from <paramref name="startNonce"/> until the
    /// algorithm's PoW hash is below the target implied by <see cref="GenesisParameters.Bits"/>.
    /// </summary>
    /// <param name="p">The genesis inputs (timestamp, pubkey, reward, time, bits, version).</param>
    /// <param name="algorithm">The PoW algorithm (e.g. SHA-256d).</param>
    /// <param name="startNonce">Nonce to start searching from (default 0).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The mined <see cref="GenesisConstants"/>.</returns>
    /// <exception cref="InvalidOperationException">No nonce in the 32-bit space satisfied the target.</exception>
    public static GenesisConstants Mine(
        GenesisParameters p,
        IHashAlgorithm algorithm,
        uint startNonce = 0,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(algorithm);

        byte[] merkle = GenesisBuilder.ComputeMerkleRoot(p);
        BigInteger target = CompactToTarget(p.Bits);

        // A zero (or negative) target is unsatisfiable: no 256-bit hash is <= 0, so mining would
        // spin the entire 32-bit nonce space and throw. Fail fast with a clear cause instead.
        if (target <= BigInteger.Zero)
        {
            throw new ArgumentException(
                $"the target expanded from nBits=0x{p.Bits:x8} is {target}; a non-positive target is " +
                "unsatisfiable. Raise nBits (powLimit).",
                nameof(p));
        }

        for (ulong i = startNonce; i <= uint.MaxValue; i++)
        {
            ct.ThrowIfCancellationRequested();

            uint nonce = (uint)i;
            byte[] header = GenesisBuilder.BuildHeader(p, merkle, nonce);
            byte[] powHash = algorithm.Hash(header);

            // Bitcoin interprets the 32-byte hash as a little-endian 256-bit integer.
            var value = new BigInteger(powHash, isUnsigned: true, isBigEndian: false);
            if (value <= target)
            {
                byte[] blockHash = Sha256dAlgorithm.DoubleSha256(header);
                return new GenesisConstants(
                    GenesisBuilder.ToDisplayHex(blockHash),
                    GenesisBuilder.ToDisplayHex(merkle),
                    nonce,
                    p.Time,
                    p.Bits,
                    p.Version);
            }
        }

        throw new InvalidOperationException(
            "exhausted the 32-bit nonce space without meeting the target; raise the powLimit (nBits) or adjust nTime.");
    }

    /// <summary>
    /// The largest compact-target exponent that still fits a 256-bit value. The exponent is the
    /// byte length of the target, so a 32-byte (256-bit) target has exponent 0x20; anything above
    /// 34 overflows uint256 in Bitcoin and is treated as malformed.
    /// </summary>
    private const int MaxCompactExponent = 34;

    /// <summary>Expands a compact <c>nBits</c> value into the full 256-bit target.</summary>
    /// <remarks>
    /// Guards a zero mantissa (which yields a zero, unsatisfiable target) and an out-of-range
    /// exponent (which would shift the mantissa into an absurdly large, non-256-bit integer).
    /// </remarks>
    public static BigInteger CompactToTarget(uint bits)
    {
        int exponent = (int)(bits >> 24);
        uint mantissa = bits & 0x007FFFFF;

        if (mantissa == 0)
        {
            throw new ArgumentException(
                $"nBits=0x{bits:x8} has a zero mantissa, which expands to a zero (unsatisfiable) target.",
                nameof(bits));
        }

        if (exponent > MaxCompactExponent)
        {
            throw new ArgumentException(
                $"nBits=0x{bits:x8} has exponent {exponent}, which overflows a 256-bit target " +
                $"(max {MaxCompactExponent}).",
                nameof(bits));
        }

        // exponent and (3 - exponent) / (exponent - 3) are now both in a small, safe range, so the
        // shift counts cannot be negative or absurd.
        BigInteger m = new(mantissa);
        return exponent <= 3
            ? m >> (8 * (3 - exponent))
            : m << (8 * (exponent - 3));
    }

    /// <summary>True if the algorithm's PoW hash of this header meets the target.</summary>
    public static bool MeetsTarget(GenesisParameters p, IHashAlgorithm algorithm, uint nonce)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(algorithm);

        byte[] merkle = GenesisBuilder.ComputeMerkleRoot(p);
        byte[] header = GenesisBuilder.BuildHeader(p, merkle, nonce);
        byte[] powHash = algorithm.Hash(header);
        var value = new BigInteger(powHash, isUnsigned: true, isBigEndian: false);
        return value <= CompactToTarget(p.Bits);
    }
}
