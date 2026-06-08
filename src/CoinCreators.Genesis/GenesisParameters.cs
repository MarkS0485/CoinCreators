namespace CoinCreators.Genesis;

/// <summary>
/// The inputs needed to construct (and mine) a coin's genesis block. These mirror the values
/// a Bitcoin-family <c>CreateGenesisBlock(...)</c> call takes in <c>chainparams.cpp</c>.
/// </summary>
/// <param name="TimestampMessage">
/// The coinbase <c>pszTimestamp</c> — a human-readable string embedded in the genesis coinbase
/// scriptSig (Bitcoin's was the famous Times headline).
/// </param>
/// <param name="OutputPubKey">
/// The 65-byte uncompressed public key paid by the genesis coinbase output (wrapped as
/// <c>&lt;pubkey&gt; OP_CHECKSIG</c>). The genesis reward is famously unspendable.
/// </param>
/// <param name="RewardSatoshis">Genesis coinbase output value, in satoshis.</param>
/// <param name="Time">Block <c>nTime</c> (Unix seconds).</param>
/// <param name="Bits">Compact difficulty target <c>nBits</c> (e.g. <c>0x1d00ffff</c>).</param>
/// <param name="Version">Block <c>nVersion</c> (1 for a classic genesis).</param>
/// <param name="ScriptSigLeadValue">
/// The leading integer pushed into the genesis coinbase scriptSig. Bitcoin and virtually all
/// forks use <c>486604799</c> (0x1d00ffff) as a historical constant, independent of <see cref="Bits"/>.
/// </param>
public sealed record GenesisParameters(
    string TimestampMessage,
    byte[] OutputPubKey,
    long RewardSatoshis,
    uint Time,
    uint Bits,
    int Version,
    long ScriptSigLeadValue = 486604799L);
