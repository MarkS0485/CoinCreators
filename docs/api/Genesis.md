# API  -  `Forge.Genesis`

Byte-exact genesis-block construction and mining, with no external crypto dependency  -  the most
correctness-critical code in the foundry (the daemon `assert`s on these constants at startup).
Namespace `Forge.Genesis`. Source: `src/Forge.Genesis/`.

Back to the [API index](../API-REFERENCE.md).

---

## `GenesisParameters` (`GenesisParameters.cs`)

The validated inputs to construct (and mine) a genesis block. Every field is validated on `init`
(direct construction **and** `with` copies), so a malformed recipe fails fast.

```csharp
public sealed record GenesisParameters
{
    public GenesisParameters(string TimestampMessage, byte[] OutputPubKey, long RewardSatoshis,
        uint Time, uint Bits, int Version, long ScriptSigLeadValue = 486604799L);

    public string TimestampMessage { get; init; }  // non-empty; <= 90 ASCII bytes
    public byte[] OutputPubKey   { get; init; }      // 33 (compressed) or 65 (uncompressed) bytes
    public long RewardSatoshis   { get; init; }      // 0 .. MaxMoneySatoshis
    public uint Time             { get; init; }      // nTime
    public uint Bits             { get; init; }      // nBits, must be non-zero
    public int  Version          { get; init; }      // nVersion
    public long ScriptSigLeadValue { get; init; }    // default 486604799 (0x1d00ffff)
}
```

Constants: `MaxTimestampMessageBytes = 90`, `CompressedPubKeyBytes = 33`,
`UncompressedPubKeyBytes = 65`, `MaxMoneySatoshis = 21_000_000 * 100_000_000`.

---

## `GenesisBuilder` (`GenesisBuilder.cs`)

Builds the coinbase tx, merkle root, and 80-byte header byte-for-byte the way Bitcoin Core does.

```csharp
public static byte[] BuildCoinbaseTransaction(GenesisParameters p);  // legacy, no witness
public static byte[] ComputeMerkleRoot(GenesisParameters p);          // = coinbase txid (SHA-256d)
public static byte[] BuildHeader(GenesisParameters p, ReadOnlySpan<byte> merkleRootInternal, uint nonce); // 80 bytes
public static GenesisConstants Compute(GenesisParameters p, uint nonce);  // constants for a KNOWN nonce (no mining)
public static string ToDisplayHex(ReadOnlySpan<byte> internalBytes);       // 32-byte digest -> reversed lowercase hex
```

Enforces the consensus limits `MaxCoinbaseScriptSigSize = 100` and `MaxScriptSize = 10000`, throwing
`ArgumentException` if the serialized scripts exceed them. `Compute` is used to prove serialisation
against real chains' published genesis hashes.

---

## `GenesisMiner` (`GenesisMiner.cs`)

Searches for a nonce whose PoW hash meets the target.

```csharp
public static GenesisConstants Mine(GenesisParameters p, IHashAlgorithm algorithm,
    uint startNonce = 0, CancellationToken ct = default);
public static BigInteger CompactToTarget(uint bits);   // expand compact nBits -> 256-bit target
public static bool MeetsTarget(GenesisParameters p, IHashAlgorithm algorithm, uint nonce);
```

- `Mine` increments the nonce from `startNonce` until `algorithm.Hash(header)` (read little-endian)
  <= the target. Throws `InvalidOperationException` if the whole 32-bit nonce space is exhausted
  ("raise the powLimit (nBits) or adjust nTime"), and `ArgumentException` for a non-positive target.
- `CompactToTarget` guards a zero mantissa (unsatisfiable) and an exponent > 34 (overflows uint256).
- Only meaningful for managed-mineable algorithms (`Sha256dAlgorithm`); a `CompileMinedAlgorithm`
  throws from `Hash`.

---

## `GenesisConstants` (`GenesisConstants.cs`)

The mined constants written into `chainparams.cpp` and `genesis.json`.

```csharp
public sealed record GenesisConstants(
    string BlockHashHex,   // genesis block id (SHA-256d of header), display order
    string MerkleRootHex,  // display order
    uint Nonce, uint Time, uint Bits, int Version);
```

---

## `BitcoinWriter` (`BitcoinWriter.cs`)

Minimal, byte-exact Bitcoin wire-format writer (internal helper, `internal static`): little-endian
integer writers (`WriteUInt16LE`/`WriteUInt32LE`/`WriteInt32LE`/`WriteUInt64LE`/`WriteInt64LE`),
the CompactSize varint (`WriteVarInt`), length-prefixed byte vectors (`WriteVarBytes`), and minimal
canonical script pushes (`PushData`). Each byte is masked before narrowing because the project
compiles with checked arithmetic.
