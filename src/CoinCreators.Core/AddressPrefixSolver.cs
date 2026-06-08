namespace CoinCreators.Core;

/// <summary>
/// Solves the base58 <i>version byte</i> that makes a Bitcoin-family chain's P2PKH/P2SH addresses
/// start with a chosen character. The first character of a base58check address is a function of the
/// version byte alone (it is identical for every address on the chain), so a single leading character
/// is a true chain parameter — whereas the following characters depend on the per-address hash and
/// therefore cannot be fixed chain-wide (a multi-character vanity prefix is a wallet-time grind, not a
/// chain setting). This solver brute-forces all 256 version bytes over a spread of sample hashes and
/// returns the byte whose leading character is the requested one for <i>every</i> sample (i.e. stable).
/// </summary>
public static class AddressPrefixSolver
{
    // A 20-byte payload is the hash160 used by P2PKH and P2SH. The samples span the value range so we
    // only accept a version byte whose leading char does not flip near a base58 digit boundary.
    private static readonly byte[][] SampleHashes = BuildSamples();

    /// <summary>The result of solving (or failing to solve) for a leading character.</summary>
    /// <param name="VersionByte">The byte to use as the base58 prefix, when <paramref name="Found"/>.</param>
    /// <param name="Found">True if a stable version byte yields the requested leading character.</param>
    /// <param name="Stable">
    /// True if that byte's leading character never varies across the sampled hash range. A solver only
    /// returns <c>Found=true</c> with <c>Stable=true</c>; <c>Found=false</c> means no byte is stable for
    /// the character (it only ever appears as an unstable boundary case).
    /// </param>
    public readonly record struct Solution(byte VersionByte, bool Found, bool Stable);

    /// <summary>
    /// Returns the version byte whose P2PKH/P2SH addresses start with <paramref name="leading"/> for
    /// every sampled hash, or <see cref="Solution.Found"/> = false if none is stable.
    /// </summary>
    public static Solution Solve(char leading)
    {
        for (int v = 0; v <= 255; v++)
        {
            char? stable = StableLeadingChar((byte)v);
            if (stable == leading)
            {
                return new Solution((byte)v, Found: true, Stable: true);
            }
        }

        return new Solution(0, Found: false, Stable: false);
    }

    /// <summary>
    /// The leading character a given version byte produces if (and only if) it is the same across every
    /// sampled hash; otherwise <c>null</c> (the byte sits on a base58 digit boundary and is unstable).
    /// </summary>
    public static char? StableLeadingChar(byte versionByte)
    {
        char first = Base58Check.Encode(versionByte, SampleHashes[0])[0];
        for (int i = 1; i < SampleHashes.Length; i++)
        {
            if (Base58Check.Encode(versionByte, SampleHashes[i])[0] != first)
            {
                return null;
            }
        }

        return first;
    }

    private static byte[][] BuildSamples()
    {
        var samples = new List<byte[]>
        {
            Fill(0x00), Fill(0xFF), Fill(0x01), Fill(0x80), Fill(0x7F), Fill(0xAA), Fill(0x55),
        };

        // A handful of deterministic "random-looking" hashes (no RNG — reproducible across runs).
        for (int s = 1; s <= 6; s++)
        {
            var h = new byte[20];
            for (int i = 0; i < 20; i++)
            {
                h[i] = (byte)((s * 131 + i * 197 + 7) & 0xFF);
            }

            samples.Add(h);
        }

        return [.. samples];
    }

    private static byte[] Fill(byte b)
    {
        var h = new byte[20];
        Array.Fill(h, b);
        return h;
    }
}
