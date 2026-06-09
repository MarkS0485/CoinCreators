# Recipe reference — `coincreators-recipe/v1`

The complete reference for a CoinCreators recipe: every field, its type, whether it is
required, its constraints, and its meaning. Covers all four supported coin types (PoW,
Masternode, PoS, Token) and every optional block.

The canonical samples are the four files under `samples/`:

| Sample | Base | Type |
|--------|------|------|
| `samples/mvp-moon.json` | Bitcoin v29.1 | PoW / SHA-256d |
| `samples/mvp-moondash.json` | Dash v23.1.3 | Masternode / X11 |
| `samples/mvp-moonstake.json` | PIVX v5.6.1 | PoS / Quark |
| `samples/mvp-moontoken.json` | Ravencoin v4.6.1 | Token / X16R |

For the CLI commands that consume recipes see [`USING-COINCREATORS.md`](USING-COINCREATORS.md).
For a per-type narrative (genesis approach, binary names, runtime notes) see
[`coin-types.md`](coin-types.md).

The loader is lenient JSON: `//` comments are stripped before parsing and trailing commas are
allowed.

---

## Top-level fields

| Path | Type | Required | Constraints | Meaning |
|------|------|----------|-------------|---------|
| `schema` | string | no | informational | Conventionally `"coincreators-recipe/v1"`. Not parsed into the model. |
| `identity` | object | yes | see [Identity](#identity) | Coin name, ticker, genesis coinbase message, genesis output pubkey. |
| `branding` | object | no | see [Branding](#branding) | Optional overrides for binary names, conf file, data directory names. Anything omitted is derived from `identity.name`. |
| `base` | string (enum) | yes | `"Bitcoin"`, `"Dash"`, `"Pivx"`, `"Ravencoin"` (case-insensitive) | The chain to fork. Determines which generator runs. |
| `baseVersion` | string | no | informational | Pinned base version, e.g. `"v29.1"`. Recorded in `COIN.md`; the generator's anchors target the exact pinned version. |
| `algorithm` | string | yes | `"sha256d"` (Bitcoin), `"x11"` (Dash), `"quark"` (PIVX), `"x16r"` (Ravencoin) — case-insensitive | PoW algorithm id. See `coincreators algos`. |
| `genesisRewardSatoshis` | integer (int64) | yes | `> 0` | Genesis coinbase output value in satoshis. `5000000000` = 50 coins (8 decimal places). |
| `networks` | object | yes | must contain `main`, `testnet`, `regtest` | Per-network parameters. See [Networks](#networks). |
| `economics` | object | no | see [Economics](#economics) | Optional money/timing overrides. |
| `difficulty` | object | no | see [Difficulty](#difficulty) | Optional retarget/difficulty flag overrides. |
| `checkpointing` | object | no | see [Checkpointing](#checkpointing) | Optional static checkpoints and max-reorg depth. |
| `rewards` | object | no | see [Rewards](#rewards) | Reserved for Tier-2 extensions (lottery blocks, not yet implemented). |

---

## Identity

`identity.*` — values shared by the genesis block on every network.

| Path | Type | Required | Constraints | Meaning |
|------|------|----------|-------------|---------|
| `identity.name` | string | yes | non-empty / non-whitespace | Coin name (e.g. `"MoonCoin"`). Used in `COIN.md` and as the basis for derived branding. |
| `identity.ticker` | string | no | — | Ticker symbol (e.g. `"MOON"`). Recorded in `COIN.md`; not validated. |
| `identity.pszTimestamp` | string | yes | non-empty / non-whitespace | Genesis coinbase message. Replaces the base chain's original genesis message in the genesis block. |
| `identity.genesisPubKeyHex` | string | yes | exactly 130 hex chars, starts with `04` | Uncompressed 65-byte genesis output public key. The genesis output is unspendable, so it is **not** curve-validated — only its shape is checked. |

---

## Branding

The optional `branding` block overrides names for the coin's executables, config file, and data
directory. Anything left out is derived automatically from `identity.name`.

**Derivation rules** (applied when a field is absent or empty):

- `binaryName`: `identity.name` lowercased with every non-alphanumeric character removed.
  `"MoonCoin"` derives `"mooncoin"`.
- `brandName`: `identity.name` verbatim.
- `confFileName`: `binaryName + ".conf"`. `"mooncoin"` → `"mooncoin.conf"`.
- `dataDirUnix`: `"." + binaryName`. `"mooncoin"` → `".mooncoin"` (the `~/.mooncoin` data dir).
- `dataDirOther`: `brandName` (used for `%APPDATA%\<name>` on Windows and
  `~/Library/Application Support/<name>` on macOS).

| Path | Type | Required | Constraints | Meaning |
|------|------|----------|-------------|---------|
| `branding.binaryName` | string | no | lowercase alphanumeric with optional internal single hyphens (e.g. `mooncoin-masternode`); no leading/trailing/doubled hyphens | Stem for all output binary names. `mooncoin` produces `mooncoind`, `mooncoin-cli`, `mooncoin-qt`, etc. Autotools-safe: hyphens are valid in automake program names and are canonicalised to underscores in per-program variable names. |
| `branding.brandName` | string | no | non-empty if present | Human-readable brand name for data directory paths on Windows/macOS. |
| `branding.confFileName` | string | no | non-empty if present | Config filename the daemon reads at startup. |
| `branding.dataDirUnix` | string | no | — | Unix/Linux data directory name (dot-prefixed by convention, e.g. `.mooncoin`). |
| `branding.dataDirOther` | string | no | — | Windows/macOS data directory name (without dot). |

**Hyphen rules for `binaryName`:** A binary name with internal hyphens (e.g.
`mooncoin-masternode`) is autotools-safe. Leading hyphens, trailing hyphens, and doubled hyphens
(`mooncoin--node`) are rejected by the validator.

---

## Networks

`networks.<main|testnet|regtest>.*` — all three networks are required; each has the same
shape. Internally the keys map to each base's canonical network names (Bitcoin:
`main` / `testnet3` / `regtest`; the other bases follow analogous patterns).

| Path (per network) | Type | Required | Constraints | Meaning |
|--------------------|------|----------|-------------|---------|
| `nTime` | integer (uint32) | yes | valid uint32 | Genesis block timestamp (Unix seconds). Part of the mined header. |
| `nBits` | string | yes | `0x`-prefixed (or bare) hex parsing as uint32 | Compact difficulty target. Sets both the genesis mining target and `consensus.powLimit`. A larger value is an easier (lower-difficulty) target. |
| `magicBytes` | string | yes | exactly 8 hex chars (4 bytes) | P2P network magic (`pchMessageStart`), most-significant byte first. |
| `p2pPort` | integer | yes | `1..65535` | P2P listen port (`nDefaultPort`). |
| `rpcPort` | integer | yes | `1..65535` | JSON-RPC port. |
| `bech32Hrp` | string | yes | may be `""` for bases without bech32 | Bech32 human-readable prefix. For Bitcoin: `"moon"` gives `moon1q…` segwit addresses. For PIVX: the Sapling payment-address HRP. Dash and Ravencoin have no bech32 — set `""`. |
| `pubkeyAddressPrefix` | integer | yes (exclusive with `pubkeyLeadingChar`) | `0..255` | Base58 P2PKH version byte (`base58Prefixes[PUBKEY_ADDRESS]`). |
| `scriptAddressPrefix` | integer | yes | `0..255` | Base58 P2SH version byte (`base58Prefixes[SCRIPT_ADDRESS]`). |
| `secretKeyPrefix` | integer | yes | `0..255` | Base58 WIF private-key version byte (`base58Prefixes[SECRET_KEY]`). |
| `pubkeyLeadingChar` | string (1 char) | no | single stable base58 character | Ergonomic shorthand: resolved to `pubkeyAddressPrefix` by `AddressPrefixSolver`. See [Address leading characters](#address-leading-characters). |
| `scriptLeadingChar` | string (1 char) | no | single stable base58 character | Same, for `scriptAddressPrefix`. |
| `seedNodes` | array of strings | no | each is `host` or `host:port`; host is IPv4/DNS chars only | Seed nodes for this network. See [Seed nodes](#seed-nodes). |

`pubkeyLeadingChar` and `pubkeyAddressPrefix` are mutually exclusive for the same field: supply
one or the other. `pubkeyLeadingChar` takes precedence when present; if the character is not
chain-achievable, loading fails loudly.

### Seed nodes

`networks.<net>.seedNodes` is an optional array of seed hosts (each an IPv4 address or DNS name,
optionally with `:port`). It lets a freshly-forked chain bootstrap from known peers — for example
a build/test box that runs wallets.

- **When set** (on `main` and/or `testnet`), the generator drops the base chain's compiled-in
  *fixed* seeds **and** its *DNS* seeds, then emits `vSeeds.emplace_back("<host>")` for each
  configured seed (Bitcoin/Dash use the single-argument form; PIVX/Ravencoin the two-argument
  `("host", false)` form). Bitcoin-family daemons resolve each `vSeeds` entry through the system
  resolver, so a literal IP resolves to itself and works as a seed.
- **When omitted**, the base chain's seeds are left as the generator already handled them
  (Bitcoin clears the fixed seeds; the others leave the base seeds in place).
- **Scope:** seeds apply to `main` and `testnet` only. `regtest` (and Dash's `devnet`) are
  isolated networks that already clear their seeds, so any `seedNodes` set there are ignored.
- Each host is restricted to letters, digits, dots and hyphens (so the value is safe to emit into
  the generated C++); a `:port` must be in `1..65535`.

See `samples/seeded-moon.json` for a worked example using `149.36.0.45`.

### Address leading characters

A base58check address's first character is set entirely by the **version byte**. It is the same
for every address on the chain — a true chain parameter.

The `address-prefix` CLI command solves the byte for you:

```
coincreators address-prefix M
  Leading 'M'  ->  base58 version byte 50 (0x32)
  set as pubkeyAddressPrefix / scriptAddressPrefix in the recipe network(s).
  example address (zero hash): M...
```

Only the **first** character is chain-wide. Subsequent characters depend on the per-address hash;
fixing a multi-character prefix (e.g. every address starting with `M00n`) is not a chain parameter
— that is a wallet-time vanity grind. Characters `0`, `O`, `I`, `l` are absent from the base58
alphabet. Some characters only appear at unstable byte-boundary positions and are also rejected.

---

## Economics

The optional `economics` block overrides money and timing parameters. **Any field left out is a
no-op — the base's compiled-in value is kept.** Support varies by base; see the
[capability matrix](#capability-matrix) below.

| Field | Type | Meaning |
|-------|------|---------|
| `blockTargetSpacingSeconds` | integer | Target time between blocks in seconds. Maps to `consensus.nPowTargetSpacing` (Bitcoin, Dash, Ravencoin) or `consensus.nTargetSpacing` (PIVX). |
| `subsidyHalvingIntervalBlocks` | integer | Blocks between subsidy halvings. Maps to `consensus.nSubsidyHalvingInterval`. Not applicable to PIVX (waterfall emission — no single halving interval field). |
| `initialBlockRewardSatoshis` | integer (int64) | Base block reward in satoshis. Replaces the initial-reward literal in `GetBlockSubsidy` / `GetBlockValue`. Not applicable to Dash (smooth decay — no single initial-reward literal). |
| `maxMoneySatoshis` | integer (int64) | Maximum total supply in satoshis. Maps to `MAX_MONEY` in `src/consensus/amount.h` (Bitcoin) or `consensus.nMaxMoneyOut` (PIVX). Not applicable to Dash or Ravencoin. |

---

## Difficulty

The optional `difficulty` block overrides retargeting parameters. Any field omitted is a no-op.
Support varies by base; see the [capability matrix](#capability-matrix) below.

| Field | Type | Meaning |
|-------|------|---------|
| `powTargetTimespanSeconds` | integer | Retarget window in seconds. Maps to `consensus.nPowTargetTimespan`. Not applicable to PIVX (two competing timespan fields; not patched). |
| `allowMinDifficultyBlocks` | boolean | Allow easy-difficulty blocks when a block is overdue. Maps to `consensus.fPowAllowMinDifficultyBlocks`. |
| `noRetargeting` | boolean | Disable difficulty retargeting entirely (regtest-style). Maps to `consensus.fPowNoRetargeting`. |

---

## Checkpointing

The optional `checkpointing` block configures hardened checkpoints. Any field omitted is a no-op.
Support varies by base; see the [capability matrix](#capability-matrix) below.

| Field | Type | Meaning |
|-------|------|---------|
| `static` | array of `{"height": N, "hash": "..."}` | Hardcoded block checkpoints. Replaces the base's compiled-in checkpoint list. An empty array `[]` clears the base's checkpoints. |
| `maxReorgDepth` | integer | Maximum reorganisation depth: blocks deeper than this are treated as irreversible. Patches `DEFAULT_MAX_REORG_DEPTH` in `src/consensus/consensus.h` (PIVX only). |

---

## Rewards

The optional `rewards` block is reserved for Tier-2 extensions. The only defined sub-block is
`rewards.lottery`.

| Field | Type | Default | Meaning |
|-------|------|---------|---------|
| `rewards.lottery.enabled` | boolean | `false` | Whether lottery/bingo blocks are active. |
| `rewards.lottery.oneIn` | integer | `100` | Probability denominator: a block wins when `prevHash % oneIn == 0`. |
| `rewards.lottery.bonusMultiplier` | integer | `10` | Multiplier applied to the block subsidy for a winning block. |

**Status: lottery blocks are Tier-2 — planned, not yet implemented.** The fields are parsed and
stored in the model but no generator currently acts on them. Setting `enabled: true` has no effect
on the generated source. See [`docs/design/configurable-knobs.md`](design/configurable-knobs.md).

---

## Capability matrix

Whether an optional recipe knob is applied by a given generator. A dash (—) means the knob is
silently skipped for that base and the base's compiled-in value is kept.

| Knob | Bitcoin v29.1 | Dash v23.1.3 | PIVX v5.6.1 | Ravencoin v4.6.1 |
|------|:---:|:---:|:---:|:---:|
| `economics.blockTargetSpacingSeconds` | yes | yes | yes | yes |
| `economics.subsidyHalvingIntervalBlocks` | yes | yes | — | yes |
| `economics.initialBlockRewardSatoshis` | yes | — | yes | yes |
| `economics.maxMoneySatoshis` | yes | — | yes | — |
| `difficulty.powTargetTimespanSeconds` | yes | yes | — | yes |
| `difficulty.allowMinDifficultyBlocks` | yes | yes | yes | yes |
| `difficulty.noRetargeting` | yes | yes | yes | yes |
| `checkpointing.static` | yes | yes | yes (mainnet only) | yes (main/testnet only) |
| `checkpointing.maxReorgDepth` | — | — | yes | — |
| `rewards.lottery` | — | — | — | — (Tier-2, planned) |

**Notes:**

- **PIVX / `subsidyHalvingIntervalBlocks`:** PIVX uses a multi-threshold waterfall schedule in
  `GetBlockValue` — no `nSubsidyHalvingInterval` field. When `initialBlockRewardSatoshis` is set,
  the entire `GetBlockValue` body is replaced with a simplified single-reward function (premine at
  height 1 preserved).
- **Dash / `initialBlockRewardSatoshis`:** `GetBlockSubsidy` uses a difficulty-based smooth-decay
  function with no single initial-reward literal. Skipped.
- **Dash and Ravencoin / `maxMoneySatoshis`:** Both derive `MAX_MONEY` from compile-time constants
  unrelated to chainparams. Skipped.
- **PIVX / `powTargetTimespanSeconds`:** Two competing timespan fields; the neutral field is not
  mapped. Skipped.
- **Dash / `maxReorgDepth`:** `nMaxReorganizationDepth` does not exist in Dash v23.1.3. Skipped.
- **Ravencoin / `maxReorgDepth`:** Present on the chain-params object but inconsistently across
  networks. Not patched. Skipped.
- **`checkpointing.static` on regtest:** Ravencoin regtest always gets an empty checkpoint block.
  PIVX static checkpoints apply to the mainnet `mapCheckpoints` block only.

---

## Validation rules

`coincreators validate --recipe <f>` runs every rule below. Each problem is reported to stderr as
`SEVERITY code: message` (all errors here are `ERROR`). Validation is **exhaustive** — all
problems are returned, not just the first. The same rules gate `coincreators new` before any
files are written.

| Diagnostic code | Rule |
|-----------------|------|
| `identity.name` | must be non-empty / non-whitespace |
| `identity.pszTimestamp` | must be non-empty / non-whitespace |
| `identity.genesisPubKeyHex` | must be 130 hex chars starting with `04` |
| `genesisRewardSatoshis` | must be `> 0` |
| `networks` | each of `main` / `testnet` / `regtest` must be present |
| `networks.<name>.nBits` | must parse as a `0x` hex compact target (uint32) |
| `networks.<name>.magicBytes` | must be exactly 8 hex chars (4 bytes) |
| `networks.<name>.p2pPort` | must be in `1..65535` |
| `networks.<name>.rpcPort` | must be in `1..65535` |
| `networks.<name>.pubkeyAddressPrefix` | must be in `0..255` |
| `networks.<name>.scriptAddressPrefix` | must be in `0..255` |
| `networks.<name>.secretKeyPrefix` | must be in `0..255` |
| `branding.binaryName` | if present: lowercase alphanumeric with optional internal single hyphens; no leading/trailing/doubled hyphens |
| `branding.confFileName` | if present: must be non-empty |

Fields not listed (`ticker`, `baseVersion`, `schema`, `bech32Hrp`, and the optional blocks) are
not validated beyond basic type parsing. Beyond `validate`'s structural rules, `new` will also
fail if `algorithm` resolves to no registered algorithm (exit `2`), or if no generator matches
the `base`.

---

## Minimal valid recipe (Bitcoin/PoW)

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
