# Recipe reference — `coincreators-recipe/v1`

The complete reference for a CoinCreators recipe: every field, its type, whether it is
required, its constraints, and its meaning; guidance on choosing values; and the full list
of validation rules with their exact diagnostic codes.

The canonical sample is [`samples/mvp-moon.json`](../samples/mvp-moon.json). For a guided
tour and the CLI commands that consume recipes, see
[`USING-COINCREATORS.md`](USING-COINCREATORS.md).

The loader is lenient JSON: `//` comments are skipped and trailing commas are allowed.

---

## Top-level fields

| Path | Type | Required | Constraints | Meaning |
|------|------|----------|-------------|---------|
| `schema` | string | no | informational | Schema marker; conventionally `"coincreators-recipe/v1"`. Not parsed into the model. |
| `identity` | object | yes | see [Identity](#identity) | Branding + genesis coinbase inputs shared across all networks. |
| `base` | string (enum) | yes | parses to a `BaseChain`; MVP supports `"Bitcoin"` | The chain to fork. Only `Bitcoin` has a generator today. Case-insensitive. |
| `baseVersion` | string | no¹ | match your `--base` tree | Pinned base version, e.g. `"v29.1"`. Recorded in `COIN.md`; the generator's anchors target v29.1. |
| `algorithm` | string | yes | MVP supports `"sha256d"` | PoW algorithm id (see [`coincreators algos`](USING-COINCREATORS.md#algos--list-algorithms)). Case-insensitive at the catalogue. |
| `genesisRewardSatoshis` | integer (int64) | yes | `> 0` | Genesis coinbase reward, in satoshis. `5000000000` = 50 coins. |
| `networks` | object | yes | must contain `main`, `testnet`, `regtest` | Per-network parameters; see [Networks](#networks). |

¹ `baseVersion` is read if present and defaults to empty if omitted; it is not validated,
but you should set it to `"v29.1"` to match the only supported base tree.

### Identity

`identity.*` — values shared by the genesis block on every network.

| Path | Type | Required | Constraints | Meaning |
|------|------|----------|-------------|---------|
| `identity.name` | string | yes | non-empty / non-whitespace | Coin name (e.g. `"MoonCoin"`). |
| `identity.ticker` | string | no | — | Ticker symbol (e.g. `"MOON"`). Recorded in `COIN.md`; not validated. |
| `identity.pszTimestamp` | string | yes | non-empty / non-whitespace | Genesis coinbase message embedded in the genesis block (the famous "Chancellor…" line in Bitcoin). |
| `identity.genesisPubKeyHex` | string | yes | exactly 130 hex chars, starts with `04` | Uncompressed (65-byte) genesis output public key. The genesis output is unspendable, so it is **not** curve-validated — only its shape is checked. |

### Networks

`networks.<main\|testnet\|regtest>.*` — all three networks are required; each has the same
shape. (Internally the keys map to Bitcoin's `main` / `testnet3` / `regtest`.)

| Path (per network) | Type | Required | Constraints | Meaning |
|--------------------|------|----------|-------------|---------|
| `nTime` | integer (uint32) | yes | valid uint32 | Genesis block timestamp (unix seconds). Part of the mined header. |
| `nBits` | string | yes | `0x`-prefixed (or bare) hex parsing as uint32 | Compact difficulty target. Sets both the genesis mining target and `consensus.powLimit`. |
| `magicBytes` | string | yes | exactly 8 hex characters (4 bytes) | P2P network magic (`pchMessageStart`), most-significant byte first. |
| `p2pPort` | integer | yes | `1..65535` | P2P listen port (`nDefaultPort`). |
| `rpcPort` | integer | yes | `1..65535` | JSON-RPC port (patched into `chainparamsbase.cpp`). |
| `bech32Hrp` | string | yes | non-empty / non-whitespace | Bech32 human-readable prefix (e.g. `moon` ⇒ `moon1…` addresses). |
| `pubkeyAddressPrefix` | integer | yes | `0..255` | Base58 P2PKH version byte (`base58Prefixes[PUBKEY_ADDRESS]`). |
| `scriptAddressPrefix` | integer | yes | `0..255` | Base58 P2SH version byte (`base58Prefixes[SCRIPT_ADDRESS]`). |
| `secretKeyPrefix` | integer | yes | `0..255` | Base58 WIF private-key version byte (`base58Prefixes[SECRET_KEY]`). |

---

## Choosing values

### `nBits`, difficulty, and the `powLimit` relationship

`nBits` is Bitcoin's compact encoding of a 256-bit target. The foundry sets
`consensus.powLimit == target(nBits)` for each network, and **mines genesis to satisfy that
same target**, so the daemon's `CheckProofOfWork` passes on first startup.

The target and the difficulty are inverses: a **larger** target is **easier** (fewer
leading zero bits required), so genesis is mined in fewer nonces.

| `nBits` | Target | Mining cost | Use |
|---------|--------|-------------|-----|
| `0x207fffff` | maximal (regtest) | a couple of nonces | regtest; instant genesis |
| `0x1e0ffff0` | easy | fast (seconds) | demo main/testnet (the sample uses this) |
| `0x1d00ffff` | Bitcoin mainnet | ~billions of hashes, minutes-to-far-longer | realistic difficulty; slow to mine |

For demonstrations keep an easy target. If no nonce in the 32-bit space meets the target,
mining fails with *"exhausted the 32-bit nonce space…"* — raise `powLimit` (use a
larger/easier `nBits`) or change `nTime`. See
[Troubleshooting](USING-COINCREATORS.md#7-troubleshooting).

### `magicBytes`

Four bytes (8 hex chars) that prefix every P2P message; they keep your network's peers from
talking to other networks. Choose four bytes unlikely to collide with existing coins. In
the sample, `4d4f4e` is ASCII `MON` and the last byte distinguishes the network
(`41`=`A`/main, `54`=`T`/testnet, `52`=`R`/regtest).

### Ports

Pick `p2pPort` / `rpcPort` pairs in `1..65535` that don't clash with software you run.
Convention is distinct ports per network (the sample uses `9333/9332` main, `19333/19332`
testnet, `19444/19443` regtest). Avoid Bitcoin's own defaults (`8333/8332`,
`18333/18332`, `18444/18443`) to prevent confusion.

### Address prefixes

`pubkeyAddressPrefix`, `scriptAddressPrefix` and `secretKeyPrefix` are single bytes
(`0..255`) that determine the leading character(s) of base58 addresses and WIF keys. They
control the *look* of your addresses; pick values consistent across your networks (Bitcoin
mainnet uses `0`/`5`/`128`; testnet/regtest use `111`/`196`/`239`, as the sample mirrors).

### Bech32 HRP

The human-readable prefix for native segwit addresses (e.g. `bech32Hrp: "moon"` ⇒
`moon1q…`). Keep it short, lowercase, and distinct per network (the sample uses `moon`,
`tmoon`, `rmoon`).

---

## Validation rules

`coincreators validate --recipe <f>` runs every rule below. Each problem is reported to
stderr as `SEVERITY code: message` (all errors here are `ERROR`), and the same rules gate
`coincreators new` before any files are written. The `code` is the exact field path.

| Diagnostic code | Rule | Message |
|-----------------|------|---------|
| `identity.name` | name must be non-empty | `coin name is required` |
| `identity.pszTimestamp` | coinbase message must be non-empty | `genesis coinbase message is required` |
| `identity.genesisPubKeyHex` | 130 hex chars, starts with `04`, all hex | `must be a 130-hex-char uncompressed public key starting with '04'` |
| `genesisRewardSatoshis` | reward `> 0` | `reward must be positive` |
| `networks` | each of `main`/`testnet`/`regtest` must be present | `missing required network '<name>'` (one per missing network) |
| `networks.<name>.nBits` | parses as a `0x` hex compact target (uint32) | `'<value>' is not a valid 0x hex compact target` |
| `networks.<name>.magicBytes` | exactly 8 hex characters | `must be exactly 8 hex characters (4 bytes)` |
| `networks.<name>.p2pPort` | `1..65535` | `port <n> is out of range (1..65535)` |
| `networks.<name>.rpcPort` | `1..65535` | `port <n> is out of range (1..65535)` |
| `networks.<name>.pubkeyAddressPrefix` | `0..255` | `address prefix <n> is out of range (0..255)` |
| `networks.<name>.scriptAddressPrefix` | `0..255` | `address prefix <n> is out of range (0..255)` |
| `networks.<name>.secretKeyPrefix` | `0..255` | `address prefix <n> is out of range (0..255)` |
| `networks.<name>.bech32Hrp` | non-empty / non-whitespace | `bech32 HRP is required` |

Notes:

- Validation is exhaustive — it returns **all** problems found, not just the first.
- `ticker`, `baseVersion`, and `schema` are not validated.
- Beyond `validate`'s structural rules, `new` will also fail if `algorithm` resolves to no
  registered algorithm (exit `2`, `error: unknown algorithm '<id>'`) or if no generator
  matches the `base` — for the MVP, use `base: "Bitcoin"` and `algorithm: "sha256d"`.

---

## Minimal valid recipe

The smallest recipe that validates and generates (mirrors the required fields of the
sample):

```json
{
  "identity": {
    "name": "MoonCoin",
    "pszTimestamp": "MoonCoin genesis",
    "genesisPubKeyHex": "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f"
  },
  "base": "Bitcoin",
  "baseVersion": "v29.1",
  "algorithm": "sha256d",
  "genesisRewardSatoshis": 5000000000,
  "networks": {
    "main":    { "nTime": 1733904000, "nBits": "0x1e0ffff0", "magicBytes": "4d4f4e41", "p2pPort": 9333,  "rpcPort": 9332,  "bech32Hrp": "moon",  "pubkeyAddressPrefix": 50,  "scriptAddressPrefix": 5,   "secretKeyPrefix": 178 },
    "testnet": { "nTime": 1733904000, "nBits": "0x1e0ffff0", "magicBytes": "4d4f4e54", "p2pPort": 19333, "rpcPort": 19332, "bech32Hrp": "tmoon", "pubkeyAddressPrefix": 111, "scriptAddressPrefix": 196, "secretKeyPrefix": 239 },
    "regtest": { "nTime": 1733904000, "nBits": "0x207fffff", "magicBytes": "4d4f4e52", "p2pPort": 19444, "rpcPort": 19443, "bech32Hrp": "rmoon", "pubkeyAddressPrefix": 111, "scriptAddressPrefix": 196, "secretKeyPrefix": 239 }
  }
}
```
