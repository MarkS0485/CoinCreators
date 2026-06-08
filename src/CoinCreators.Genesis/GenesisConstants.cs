namespace CoinCreators.Genesis;

/// <summary>
/// The mined constants that must be written back into the generated coin's <c>chainparams.cpp</c>:
/// the genesis block hash and merkle root (in display / big-endian hex, as they appear in the
/// <c>assert(...)</c> lines and <c>consensus.hashGenesisBlock</c>), plus the header fields.
/// </summary>
/// <param name="BlockHashHex">Genesis block identifier hash — always SHA-256d of the header — in display order.</param>
/// <param name="MerkleRootHex">Genesis merkle root (single coinbase tx) in display order.</param>
/// <param name="Nonce">The <c>nNonce</c> that satisfies the PoW target.</param>
/// <param name="Time">Block <c>nTime</c>.</param>
/// <param name="Bits">Compact <c>nBits</c>.</param>
/// <param name="Version">Block <c>nVersion</c>.</param>
public sealed record GenesisConstants(
    string BlockHashHex,
    string MerkleRootHex,
    uint Nonce,
    uint Time,
    uint Bits,
    int Version);
