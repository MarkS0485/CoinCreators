using System.Text;

namespace Forge.Genesis;

/// <summary>
/// The inputs needed to construct (and mine) a coin's genesis block. These mirror the values
/// a Bitcoin-family <c>CreateGenesisBlock(...)</c> call takes in <c>chainparams.cpp</c>.
/// </summary>
/// <param name="TimestampMessage">
/// The coinbase <c>pszTimestamp</c>  -  a human-readable string embedded in the genesis coinbase
/// scriptSig (Bitcoin's was the famous Times headline).
/// </param>
/// <param name="OutputPubKey">
/// The 65-byte uncompressed (or 33-byte compressed) public key paid by the genesis coinbase
/// output (wrapped as <c>&lt;pubkey&gt; OP_CHECKSIG</c>). The genesis reward is famously unspendable.
/// </param>
/// <param name="RewardSatoshis">Genesis coinbase output value, in satoshis.</param>
/// <param name="Time">Block <c>nTime</c> (Unix seconds).</param>
/// <param name="Bits">Compact difficulty target <c>nBits</c> (e.g. <c>0x1d00ffff</c>).</param>
/// <param name="Version">Block <c>nVersion</c> (1 for a classic genesis).</param>
/// <param name="ScriptSigLeadValue">
/// The leading integer pushed into the genesis coinbase scriptSig. Bitcoin and virtually all
/// forks use <c>486604799</c> (0x1d00ffff) as a historical constant, independent of <see cref="Bits"/>.
/// </param>
/// <remarks>
/// Each field is validated in its <c>init</c> setter, so a malformed recipe fails fast and loudly
///  -  at direct construction <i>and</i> through <c>with</c> copies  -  rather than producing a subtly
/// wrong genesis block whose daemon aborts at startup. All correct-path values (real Bitcoin-style
/// genesis parameters) pass unchanged; the golden-vector tests prove the byte output is untouched.
/// </remarks>
public sealed record GenesisParameters
{
    /// <summary>
    /// Maximum length of the embedded <c>pszTimestamp</c>. Bitcoin's coinbase scriptSig has a
    /// ~100-byte consensus ceiling and must also hold the two leading pushes (lead value +
    /// CScriptNum(4)) and their push opcodes; 90 bytes leaves comfortable headroom while still
    /// rejecting anything that could overflow the scriptSig limit.
    /// </summary>
    public const int MaxTimestampMessageBytes = 90;

    /// <summary>
    /// Sane pubkey lengths for a genesis output script: 33 bytes (compressed) or 65 bytes
    /// (uncompressed, as Bitcoin's own genesis uses). Anything else cannot be a valid pubkey.
    /// </summary>
    public const int CompressedPubKeyBytes = 33;

    /// <inheritdoc cref="CompressedPubKeyBytes"/>
    public const int UncompressedPubKeyBytes = 65;

    /// <summary>
    /// MAX_MONEY: Bitcoin's consensus money-supply ceiling, 21,000,000 * COIN (100,000,000
    /// satoshis). A single output cannot legally exceed this; we reject rewards above it as a
    /// generous sanity cap (forks with a larger supply would raise this constant deliberately).
    /// </summary>
    public const long MaxMoneySatoshis = 21_000_000L * 100_000_000L;

    /// <summary>Initializes and validates a set of genesis parameters.</summary>
    public GenesisParameters(
        string TimestampMessage,
        byte[] OutputPubKey,
        long RewardSatoshis,
        uint Time,
        uint Bits,
        int Version,
        long ScriptSigLeadValue = 486604799L)
    {
        this.TimestampMessage = TimestampMessage;
        this.OutputPubKey = OutputPubKey;
        this.RewardSatoshis = RewardSatoshis;
        this.Time = Time;
        this.Bits = Bits;
        this.Version = Version;
        this.ScriptSigLeadValue = ScriptSigLeadValue;
    }

    private readonly string _timestampMessage = null!;
    private readonly byte[] _outputPubKey = null!;
    private readonly long _rewardSatoshis;
    private readonly uint _bits;

    /// <summary>
    /// The coinbase <c>pszTimestamp</c>. Validated on set so direct construction and
    /// <c>with</c> copies alike reject a null/empty or oversized message.
    /// </summary>
    public string TimestampMessage
    {
        get => _timestampMessage;
        init
        {
            ArgumentException.ThrowIfNullOrEmpty(value);

            // pszTimestamp is embedded verbatim (ASCII) into the coinbase scriptSig; a string that
            // does not fit the ~100-byte scriptSig ceiling would make the coinbase oversized.
            int messageBytes = Encoding.ASCII.GetByteCount(value);
            if (messageBytes > MaxTimestampMessageBytes)
            {
                throw new ArgumentException(
                    $"TimestampMessage is {messageBytes} bytes; the genesis coinbase scriptSig cannot " +
                    $"hold more than {MaxTimestampMessageBytes} bytes (Bitcoin's ~100-byte limit).",
                    nameof(TimestampMessage));
            }

            _timestampMessage = value;
        }
    }

    /// <summary>The genesis coinbase output public key (33 or 65 bytes). Validated on set.</summary>
    public byte[] OutputPubKey
    {
        get => _outputPubKey;
        init
        {
            ArgumentNullException.ThrowIfNull(value, nameof(OutputPubKey));
            if (value.Length is not (CompressedPubKeyBytes or UncompressedPubKeyBytes))
            {
                throw new ArgumentException(
                    $"OutputPubKey is {value.Length} bytes; a genesis output pubkey must be " +
                    $"{CompressedPubKeyBytes} (compressed) or {UncompressedPubKeyBytes} (uncompressed) bytes.",
                    nameof(OutputPubKey));
            }

            _outputPubKey = value;
        }
    }

    /// <summary>Genesis coinbase output value, in satoshis. Validated on set.</summary>
    public long RewardSatoshis
    {
        get => _rewardSatoshis;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value, nameof(RewardSatoshis));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxMoneySatoshis, nameof(RewardSatoshis));
            _rewardSatoshis = value;
        }
    }

    /// <summary>Block <c>nTime</c> (Unix seconds).</summary>
    public uint Time { get; init; }

    /// <summary>Compact difficulty target <c>nBits</c>. Validated on set (must be non-zero).</summary>
    public uint Bits
    {
        get => _bits;
        init
        {
            // nBits == 0 expands to a zero target, which no hash can meet  -  the miner would spin
            // the whole nonce space and throw. Reject it here with a field-specific message.
            if (value == 0)
            {
                throw new ArgumentException(
                    "Bits (nBits) must be non-zero; a zero target is unsatisfiable.",
                    nameof(Bits));
            }

            _bits = value;
        }
    }

    /// <summary>Block <c>nVersion</c>.</summary>
    public int Version { get; init; }

    /// <summary>The leading integer pushed into the genesis coinbase scriptSig.</summary>
    public long ScriptSigLeadValue { get; init; }
}
