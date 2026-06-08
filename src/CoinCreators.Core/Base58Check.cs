using System.Numerics;
using System.Security.Cryptography;

namespace CoinCreators.Core;

/// <summary>
/// Minimal Base58 and Base58Check (version byte + 4-byte double-SHA256 checksum) encoder — the
/// address encoding every Bitcoin-family chain uses. Used by <see cref="AddressPrefixSolver"/> to
/// work out which version byte makes a chain's addresses start with a chosen character.
/// </summary>
public static class Base58Check
{
    private const string Alphabet = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";

    /// <summary>Base58-encodes raw bytes (big-endian), preserving leading-zero bytes as leading '1's.</summary>
    public static string Encode(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);

        int zeros = 0;
        while (zeros < data.Length && data[zeros] == 0)
        {
            zeros++;
        }

        // BigInteger wants little-endian + a trailing 0x00 to force a positive sign.
        var le = new byte[data.Length + 1];
        for (int i = 0; i < data.Length; i++)
        {
            le[i] = data[data.Length - 1 - i];
        }

        var value = new BigInteger(le);
        var chars = new Stack<char>();
        while (value > 0)
        {
            value = BigInteger.DivRem(value, 58, out BigInteger rem);
            chars.Push(Alphabet[(int)rem]);
        }

        var sb = new System.Text.StringBuilder(zeros + chars.Count);
        for (int i = 0; i < zeros; i++)
        {
            sb.Append('1');
        }

        foreach (char c in chars)
        {
            sb.Append(c);
        }

        return sb.Length == 0 ? "1" : sb.ToString();
    }

    /// <summary>
    /// Base58Check-encodes <paramref name="payload"/> under <paramref name="versionByte"/>:
    /// prepends the version, appends the first four bytes of double-SHA256 as a checksum, Base58-encodes.
    /// </summary>
    public static string Encode(byte versionByte, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var data = new byte[1 + payload.Length + 4];
        data[0] = versionByte;
        Array.Copy(payload, 0, data, 1, payload.Length);

        Span<byte> h1 = stackalloc byte[32];
        Span<byte> h2 = stackalloc byte[32];
        SHA256.HashData(data.AsSpan(0, 1 + payload.Length), h1);
        SHA256.HashData(h1, h2);
        for (int i = 0; i < 4; i++)
        {
            data[1 + payload.Length + i] = h2[i];
        }

        return Encode(data);
    }
}
