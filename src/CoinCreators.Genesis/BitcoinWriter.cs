namespace CoinCreators.Genesis;

/// <summary>
/// Minimal Bitcoin wire-format writer: little-endian integers, CompactSize varints, and
/// length-prefixed byte vectors. Byte-exact with Bitcoin Core's serialization — the genesis
/// block we build here must hash identically to the one the generated daemon computes.
/// </summary>
internal static class BitcoinWriter
{
    // Note: the codebase compiles with CheckForOverflowUnderflow, so each byte must be masked
    // (& 0xFF) before the cast — truncating a wider value straight to byte would throw.
    public static void WriteUInt16LE(Stream s, ushort v)
    {
        ArgumentNullException.ThrowIfNull(s);
        s.WriteByte((byte)(v & 0xFF));
        s.WriteByte((byte)((v >> 8) & 0xFF));
    }

    public static void WriteUInt32LE(Stream s, uint v)
    {
        ArgumentNullException.ThrowIfNull(s);
        for (int i = 0; i < 4; i++)
        {
            s.WriteByte((byte)((v >> (8 * i)) & 0xFFu));
        }
    }

    public static void WriteInt32LE(Stream s, int v) => WriteUInt32LE(s, unchecked((uint)v));

    public static void WriteUInt64LE(Stream s, ulong v)
    {
        ArgumentNullException.ThrowIfNull(s);
        for (int i = 0; i < 8; i++)
        {
            s.WriteByte((byte)((v >> (8 * i)) & 0xFFul));
        }
    }

    public static void WriteInt64LE(Stream s, long v) => WriteUInt64LE(s, unchecked((ulong)v));

    /// <summary>CompactSize varint (Bitcoin's variable-length integer).</summary>
    public static void WriteVarInt(Stream s, ulong n)
    {
        ArgumentNullException.ThrowIfNull(s);

        // Each branch's range check (n < 0xFD, <= 0xFFFF, <= 0xFFFFFFFF) is what makes the
        // narrowing cast below safe under CheckForOverflowUnderflow: the value provably fits the
        // smaller type before it is cast, so no checked-cast overflow can fire.
        if (n < 0xFD)
        {
            s.WriteByte((byte)n);
        }
        else if (n <= 0xFFFF)
        {
            s.WriteByte(0xFD);
            WriteUInt16LE(s, (ushort)n);
        }
        else if (n <= 0xFFFFFFFF)
        {
            s.WriteByte(0xFE);
            WriteUInt32LE(s, (uint)n);
        }
        else
        {
            s.WriteByte(0xFF);
            WriteUInt64LE(s, n);
        }
    }

    /// <summary>Length-prefixed (CompactSize) byte vector, as used for scripts.</summary>
    public static void WriteVarBytes(Stream s, ReadOnlySpan<byte> b)
    {
        ArgumentNullException.ThrowIfNull(s);
        // b.Length is a non-negative span length, so the cast to ulong is always well-defined.
        WriteVarInt(s, (ulong)b.Length);
        s.Write(b);
    }

    /// <summary>
    /// Pushes <paramref name="data"/> onto a script using the minimal canonical push opcode,
    /// matching Bitcoin's <c>CScript::operator&lt;&lt;(std::vector&lt;unsigned char&gt;)</c>.
    /// </summary>
    public static void PushData(Stream s, ReadOnlySpan<byte> data)
    {
        ArgumentNullException.ThrowIfNull(s);

        // data.Length is a non-negative span length; each branch's bound (< 0x4C, <= 0xFF,
        // <= 0xFFFF) guarantees the value fits the narrower type the cast targets, so the
        // checked casts below cannot overflow.
        int len = data.Length;
        const int OP_PUSHDATA1 = 0x4C;
        const int OP_PUSHDATA2 = 0x4D;
        const int OP_PUSHDATA4 = 0x4E;

        if (len < OP_PUSHDATA1)
        {
            s.WriteByte((byte)len);
        }
        else if (len <= 0xFF)
        {
            s.WriteByte(OP_PUSHDATA1);
            s.WriteByte((byte)len);
        }
        else if (len <= 0xFFFF)
        {
            s.WriteByte(OP_PUSHDATA2);
            WriteUInt16LE(s, (ushort)len);
        }
        else
        {
            s.WriteByte(OP_PUSHDATA4);
            WriteUInt32LE(s, (uint)len);
        }

        s.Write(data);
    }
}
