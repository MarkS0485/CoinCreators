using System.Text;
using CoinCreators.Algorithms;

namespace CoinCreators.Genesis;

/// <summary>
/// Builds the genesis coinbase transaction, merkle root and 80-byte header byte-for-byte the
/// way Bitcoin Core does, so the resulting hashes are identical to the generated daemon's.
/// </summary>
public static class GenesisBuilder
{
    private const byte OpCheckSig = 0xAC;

    /// <summary>Serializes the genesis coinbase transaction (legacy, no witness).</summary>
    public static byte[] BuildCoinbaseTransaction(GenesisParameters p)
    {
        ArgumentNullException.ThrowIfNull(p);

        byte[] scriptSig = BuildGenesisScriptSig(p.ScriptSigLeadValue, p.TimestampMessage);
        byte[] scriptPubKey = BuildGenesisScriptPubKey(p.OutputPubKey);

        using var ms = new MemoryStream();
        BitcoinWriter.WriteInt32LE(ms, 1);                 // tx nVersion
        BitcoinWriter.WriteVarInt(ms, 1);                  // vin count
        ms.Write(new byte[32]);                            // prevout hash (null)
        BitcoinWriter.WriteUInt32LE(ms, 0xFFFFFFFF);       // prevout index
        BitcoinWriter.WriteVarBytes(ms, scriptSig);        // coinbase scriptSig
        BitcoinWriter.WriteUInt32LE(ms, 0xFFFFFFFF);       // sequence
        BitcoinWriter.WriteVarInt(ms, 1);                  // vout count
        BitcoinWriter.WriteInt64LE(ms, p.RewardSatoshis);  // output value
        BitcoinWriter.WriteVarBytes(ms, scriptPubKey);     // output scriptPubKey
        BitcoinWriter.WriteUInt32LE(ms, 0);                // nLockTime
        return ms.ToArray();
    }

    /// <summary>The merkle root of a genesis block is just the coinbase txid (SHA-256d).</summary>
    public static byte[] ComputeMerkleRoot(GenesisParameters p) =>
        Sha256dAlgorithm.DoubleSha256(BuildCoinbaseTransaction(p));

    /// <summary>Serializes the 80-byte block header for a given nonce.</summary>
    public static byte[] BuildHeader(GenesisParameters p, ReadOnlySpan<byte> merkleRootInternal, uint nonce)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (merkleRootInternal.Length != 32)
        {
            throw new ArgumentException("merkle root must be 32 bytes", nameof(merkleRootInternal));
        }

        using var ms = new MemoryStream(80);
        BitcoinWriter.WriteInt32LE(ms, p.Version);     // nVersion
        ms.Write(new byte[32]);                        // hashPrevBlock (null)
        ms.Write(merkleRootInternal);                  // hashMerkleRoot (internal order)
        BitcoinWriter.WriteUInt32LE(ms, p.Time);       // nTime
        BitcoinWriter.WriteUInt32LE(ms, p.Bits);       // nBits
        BitcoinWriter.WriteUInt32LE(ms, nonce);        // nNonce
        return ms.ToArray();
    }

    /// <summary>
    /// Computes the genesis constants for a <i>known</i> nonce without mining — used to prove
    /// serialization against real chains' published genesis hashes.
    /// </summary>
    public static GenesisConstants Compute(GenesisParameters p, uint nonce)
    {
        ArgumentNullException.ThrowIfNull(p);
        byte[] merkle = ComputeMerkleRoot(p);
        byte[] header = BuildHeader(p, merkle, nonce);
        byte[] blockHash = Sha256dAlgorithm.DoubleSha256(header);
        return new GenesisConstants(ToDisplayHex(blockHash), ToDisplayHex(merkle), nonce, p.Time, p.Bits, p.Version);
    }

    /// <summary>Reverses internal byte order and renders lowercase hex (Bitcoin display order).</summary>
    public static string ToDisplayHex(ReadOnlySpan<byte> internalBytes)
    {
        Span<byte> rev = stackalloc byte[internalBytes.Length];
        for (int i = 0; i < internalBytes.Length; i++)
        {
            rev[internalBytes.Length - 1 - i] = internalBytes[i];
        }

        return Convert.ToHexStringLower(rev);
    }

    // CScript() << leadValue << CScriptNum(4) << bytes(pszTimestamp)
    private static byte[] BuildGenesisScriptSig(long leadValue, string message)
    {
        using var ms = new MemoryStream();
        BitcoinWriter.PushData(ms, EncodeScriptNum(leadValue));
        BitcoinWriter.PushData(ms, EncodeScriptNum(4));
        BitcoinWriter.PushData(ms, Encoding.ASCII.GetBytes(message));
        return ms.ToArray();
    }

    // CScript() << pubkey << OP_CHECKSIG
    private static byte[] BuildGenesisScriptPubKey(byte[] pubKey)
    {
        ArgumentNullException.ThrowIfNull(pubKey);
        using var ms = new MemoryStream();
        BitcoinWriter.PushData(ms, pubKey);
        ms.WriteByte(OpCheckSig);
        return ms.ToArray();
    }

    /// <summary>Minimal little-endian, sign-magnitude encoding of an integer (Bitcoin's CScriptNum).</summary>
    private static byte[] EncodeScriptNum(long value)
    {
        if (value == 0)
        {
            return [];
        }

        var result = new List<byte>();
        bool negative = value < 0;
        ulong abs = negative ? (ulong)(-value) : (ulong)value;

        while (abs != 0)
        {
            result.Add((byte)(abs & 0xFF));
            abs >>= 8;
        }

        if ((result[^1] & 0x80) != 0)
        {
            result.Add(negative ? (byte)0x80 : (byte)0x00);
        }
        else if (negative)
        {
            result[^1] |= 0x80;
        }

        return [.. result];
    }
}
