# Recipe reference  -  `coincreators-recipe/v1`

The complete reference for a Forge recipe: every field, its type, whether it is required, its
constraints, the C++ identifier it maps to, and its meaning. The schema id `coincreators-recipe/v1`
is **frozen**  -  keep that literal string in the recipe's `schema` field.

A recipe is loaded by `RecipeLoader` (`src/Forge.Core/RecipeLoader.cs`) into a `CoinSpec`
(`CoinSpec.cs`) and checked by `RecipeValidator` (`RecipeValidator.cs`). The loader is **lenient
JSON**: `//` and `/* */` comments are stripped before parsing and trailing commas are allowed.

The canonical samples live in `samples/` (one per base) and `recipes/` (knob-by-knob variants for
all four families). Worked examples:

| Sample | Base | Family |
|--------|------|--------|
| `samples/mvp-moon.json` | Bitcoin v29.1 | PoW / SHA-256d |
| `samples/mvp-moondash.json` | Dash v23.1.3 | Masternode / X11 |
| `samples/mvp-moonstake.json` | PIVX v5.6.1 | PoS / Quark |
| `samples/mvp-moontoken.json` | Ravencoin v4.6.1 | Token / X16R |
| `samples/seeded-moon.json` | Bitcoin v29.1 | PoW with `seedNodes` |

For the generators that consume each `base` see [coin-types.md](coin-types.md).

---

## Top-level fields

| Path | Type | Required | Constraints | Meaning |
|------|------|----------|-------------|---------|
| `schema` | string | no (conventional) | keep literal `"coincreators-recipe/v1"` | Schema id. Not parsed into the model, but **frozen**  -  do not rebrand it. |
| `identity` | object | yes | see [Identity](#identity) | Coin name, ticker, genesis coinbase message, genesis output pubkey. |
| `base` | string (enum) | yes | a `BaseChain` name, case-insensitive | The chain to fork; selects the generator. See [valid bases](#valid-bases). |
| `baseVersion` | string | no | informational | Pinned base version (e.g. `"v29.1"`); recorded in `COIN.md`. The generator's anchors target the exact pinned tag. |
| `algorithm` | string | yes | an id in the algorithm catalogue, case-insensitive | PoW algorithm id; must match the base. See `forge algos` and [coin-types.md](coin-types.md#algorithm-catalogue). |
| `genesisRewardSatoshis` | integer (int64) | yes | `> 0`, `<= MAX_MONEY` (2.1e15) | Genesis coinbase output value in satoshis. `5000000000` = 50 coins. |
| `networks` | object | yes | must contain `main`, `testnet`, `regtest` | Per-network parameters. See [Networks](#networks). |
| `branding` | object | no | see [Branding](#branding) | Override binary/conf/data-dir names; otherwise derived from `identity.name`. |
| `economics` | object | no | see [Economics](#economics) | Optional money/timing overrides. |
| `difficulty` | object | no | see [Difficulty](#difficulty) | Optional retarget/difficulty flag overrides. |
| `checkpointing` | object | no | see [Checkpointing](#checkpointing) | Optional static checkpoints and max-reorg depth. |
| `rewards` | object | no | see [Rewards](#rewards) | Tier-2 lottery blocks. |

### Valid bases

`base` parses (case-insensitive) into the `BaseChain` enum (`Enums.cs`). The values with a wired
generator: `Bitcoin`, `Litecoin`, `Dash`, `Pivx`, `Ravencoin`, `Groestlcoin`, `Namecoin`,
`DigiByte`, `Syscoin`, `Particl`, `Vertcoin`, `Monacoin`, `Dogecoin`, `Ecash`, `BitcoinGold`,
`Feathercoin`, `Verge`, `Pepecoin`, `Peercoin`, `Florincoin`, `Komodo`, `Myriadcoin`. (`Elements`
is declared in the enum but has no generator yet.) See [coin-types.md](coin-types.md) for the
algorithm and pinned tag each base requires.

---

## Identity

`identity.*`  -  values shared by the genesis block on every network.

| Path | Type | Required | Constraints | Meaning |
|------|------|----------|-------------|---------|
| `identity.name` | string | yes | non-empty / non-whitespace | Coin name (e.g. `"MoonCoin"`); basis for derived branding. |
| `identity.ticker` | string | no |  -  | Ticker (e.g. `"MOON"`); recorded in `COIN.md`, not validated. |
| `identity.pszTimestamp` | string | yes | non-empty; <= 90 ASCII bytes | Genesis coinbase message. Embedded verbatim in the genesis coinbase scriptSig (the 90-byte cap leaves headroom under Bitcoin's ~100-byte scriptSig limit). |
| `identity.genesisPubKeyHex` | string | yes | exactly 130 hex chars, starts with `04` | Uncompressed 65-byte genesis output pubkey (`<pubkey> OP_CHECKSIG`). The genesis output is unspendable, so it is **not** curve-validated  -  only its shape. |

---

## Networks

`networks.<main|testnet|regtest>.*`  -  all three are required; each has the same shape. Internally
the keys map to each base's canonical network names (e.g. Bitcoin `main` / `testnet3` / `regtest`).

| Path (per network) | Type | Required | Constraints | C++ identifier | Meaning |
|--------------------|------|----------|-------------|----------------|---------|
| `nTime` | integer (uint32) | yes | valid uint32 | `CreateGenesisBlock(nTime, ...)` | Genesis block timestamp (Unix seconds). Part of the mined header. |
| `nBits` | string | yes | `0x`-prefixed (or bare) hex -> uint32 | `CreateGenesisBlock(..., nBits, ...)` + `consensus.powLimit` | Compact difficulty target. Sets the genesis mining target and `powLimit`. Larger = easier. |
| `magicBytes` | string | yes | exactly 8 hex chars (4 bytes) | `pchMessageStart[0..3]` | P2P network magic, most-significant byte first. |
| `p2pPort` | integer | yes | `1..65535` | `nDefaultPort` | P2P listen port. |
| `rpcPort` | integer | yes | `1..65535` | `chainparamsbase.cpp` RPC base | JSON-RPC port. |
| `bech32Hrp` | string | yes (may be `""`) |  -  | `bech32_hrp` (Bitcoin) / `bech32HRPs[SAPLING_PAYMENT_ADDRESS]` (PIVX) | Bech32 HRP. Bitcoin SegWit prefix; PIVX Sapling HRP. Dash/Ravencoin have no bech32  -  set `""`. |
| `pubkeyAddressPrefix` | integer | yes^1 | `0..255` | `base58Prefixes[PUBKEY_ADDRESS]` | Base58 P2PKH version byte. |
| `scriptAddressPrefix` | integer | yes^2 | `0..255` | `base58Prefixes[SCRIPT_ADDRESS]` | Base58 P2SH version byte. |
| `secretKeyPrefix` | integer | yes | `0..255` | `base58Prefixes[SECRET_KEY]` | Base58 WIF private-key version byte. |
| `pubkeyLeadingChar` | string (1 char) | no^1 | a stable base58 character | (resolved -> `pubkeyAddressPrefix`) | Ergonomic alias: the loader solves the version byte via `AddressPrefixSolver`. |
| `scriptLeadingChar` | string (1 char) | no^2 | a stable base58 character | (resolved -> `scriptAddressPrefix`) | Same, for the script prefix. |
| `seedNodes` | string[] | no | each `host` or `host:port`; IPv4/DNS chars only | `vSeeds` / `vFixedSeeds` | Bootstrap seed nodes. See [Seed nodes](#seed-nodes). |

^1 Supply **either** `pubkeyAddressPrefix` **or** `pubkeyLeadingChar` (the char form takes
precedence and fails loudly if not chain-achievable). ^2 Likewise for `scriptAddressPrefix` /
`scriptLeadingChar`.

### Seed nodes

`networks.<net>.seedNodes` lets a freshly-forked chain bootstrap from known peers (e.g. a build box
running wallets).

- **When set** (typically on `main`/`testnet`), the generator drops the base's compiled-in *fixed*
  seeds **and** its *DNS* seeds, then emits `vSeeds.emplace_back("<host>")` for each configured
  seed (Bitcoin/Dash use the one-arg form; PIVX/Ravencoin the two-arg `("host", false)` form).
  Bitcoin-family daemons resolve each `vSeeds` entry through the system resolver, so a literal IP
  resolves to itself and works as a seed.
- **When omitted**, the base's seeds are left as the generator already handled them.
- **Scope:** `regtest` (and Dash's `devnet`) are isolated and already clear their seeds, so any
  `seedNodes` set there are ignored.
- Each host may contain only letters, digits, dots and hyphens (safe to emit into C++); a `:port`
  must be in `1..65535`.

See `samples/seeded-moon.json` for a worked example.

### Address leading characters

A base58check address's first character is set entirely by the **version byte** and is identical
for every address on the chain  -  a true chain parameter. Use `forge address-prefix <char>` to solve
the byte, or set `pubkeyLeadingChar`/`scriptLeadingChar` directly. Only the *first* character is
chain-wide; multi-character prefixes are a wallet-time vanity grind. `0`, `O`, `I`, `l` are absent
from the base58 alphabet; some characters occur only at unstable byte boundaries and are rejected.

---

## Branding

The optional `branding` block overrides the coin's executable, config-file, and data-directory
names. Anything omitted is derived from `identity.name`.

**Derivation rules** (when a field is absent or empty):

- `binaryName` = `identity.name` lowercased, non-alphanumerics removed (`"MoonCoin"` -> `"mooncoin"`).
- `brandName` = `identity.name` verbatim.
- `confFileName` = `binaryName + ".conf"`.
- `dataDirUnix` = `"." + binaryName` (the `~/.mooncoin` data dir).
- `dataDirOther` = `brandName` (`%APPDATA%\<name>`, `~/Library/Application Support/<name>`).

| Path | Type | Required | Constraints | Meaning |
|------|------|----------|-------------|---------|
| `branding.binaryName` | string | no | lowercase alphanumeric with optional **internal single hyphens** (e.g. `mooncoin-masternode`); no leading/trailing/doubled hyphens | Stem for all binaries. Autotools-safe: hyphens are valid automake program names and are canonicalised to underscores for per-program variables. |
| `branding.brandName` | string | no | non-empty if present | Human-readable brand name for Windows/macOS data dirs. |
| `branding.confFileName` | string | no | non-empty if present | Config filename the daemon reads. |
| `branding.dataDirUnix` | string | no |  -  | Unix data dir name (dot-prefixed by convention). |
| `branding.dataDirOther` | string | no |  -  | Windows/macOS data dir name (no dot). |

---

## Economics

Optional `economics` block. **Any field left null is a no-op  -  the base's compiled-in value is
kept.** Per-base support varies; see the [capability matrix](#per-base-capability-matrix).

| Field | Type | C++ identifier | Meaning |
|-------|------|----------------|---------|
| `blockTargetSpacingSeconds` | integer | `consensus.nPowTargetSpacing` (Bitcoin/Dash/Ravencoin) or `consensus.nTargetSpacing` (PIVX) | Target seconds between blocks. |
| `subsidyHalvingIntervalBlocks` | integer | `consensus.nSubsidyHalvingInterval` | Blocks between subsidy halvings. |
| `initialBlockRewardSatoshis` | integer (int64) | `GetBlockSubsidy`'s `CAmount nSubsidy` literal (Bitcoin/Ravencoin) or the simplified `GetBlockValue` (PIVX) | Base block reward in satoshis. |
| `maxMoneySatoshis` | integer (int64) | `MAX_MONEY` in `consensus/amount.h` (Bitcoin) or `consensus.nMaxMoneyOut` (PIVX) | Maximum total supply in satoshis. |

---

## Difficulty

Optional `difficulty` block. Any field omitted is a no-op.

| Field | Type | C++ identifier | Meaning |
|-------|------|----------------|---------|
| `powTargetTimespanSeconds` | integer | `consensus.nPowTargetTimespan` | Retarget window in seconds. |
| `allowMinDifficultyBlocks` | boolean | `consensus.fPowAllowMinDifficultyBlocks` | Allow easy blocks when one is overdue. |
| `noRetargeting` | boolean | `consensus.fPowNoRetargeting` | Disable retargeting entirely (regtest-style). |

---

## Checkpointing

Optional `checkpointing` block. Any field omitted is a no-op.

| Field | Type | C++ identifier | Meaning |
|-------|------|----------------|---------|
| `static` | array of `{"height": N, "hash": "<64-hex>"}` | the `checkpointData` / `mapCheckpoints` block | Hardcoded checkpoints; replaces the base's list. An empty `[]` clears it. |
| `maxReorgDepth` | integer | `DEFAULT_MAX_REORG_DEPTH` in `consensus/consensus.h` (PIVX) | Blocks deeper than this are treated as final. |

Each static `hash` must be 64 hex chars and each `height` >= 0.

---

## Rewards

Optional `rewards` block. The only defined sub-block is `rewards.lottery`  -  Tier-2
"lottery"/"bingo" blocks: a deterministic subsidy bonus when the previous block hash selects a
lucky block (`prevHash % oneIn == 0`).

| Field | Type | Default | Meaning |
|-------|------|---------|---------|
| `rewards.lottery.enabled` | boolean | `false` | Whether lottery blocks are active. |
| `rewards.lottery.oneIn` | integer | `100` | Probability denominator (`> 0` when enabled). |
| `rewards.lottery.bonusMultiplier` | integer | `10` | Subsidy multiplier for a winning block (`> 1` when enabled). |

The fields are parsed and validated. Lottery is a Tier-2 injection (see
[`docs/design/configurable-knobs.md`](design/configurable-knobs.md)); no generator currently
honours it, so it is ` - ` in the matrix below.

---

## Per-base capability matrix

Whether an optional knob is applied by a given family's generator. A dash ( - ) means the knob is
silently skipped and the base's compiled-in value kept. (Per-base support is enforced by each
generator, not by the validator.)

| Knob | PoW (Bitcoin/Core-like) | Masternode (Dash) | PoS (PIVX) | Token (Ravencoin) |
|------|:---:|:---:|:---:|:---:|
| `economics.blockTargetSpacingSeconds` | yes | yes | yes | yes |
| `economics.subsidyHalvingIntervalBlocks` | yes | yes |  -  | yes |
| `economics.initialBlockRewardSatoshis` | yes |  -  | yes | yes |
| `economics.maxMoneySatoshis` | yes |  -  | yes |  -  |
| `difficulty.powTargetTimespanSeconds` | yes | yes |  -  | yes |
| `difficulty.allowMinDifficultyBlocks` | yes | yes | yes | yes |
| `difficulty.noRetargeting` | yes | yes | yes | yes |
| `checkpointing.static` | yes | yes | yes (mainnet only) | yes (main/testnet only) |
| `checkpointing.maxReorgDepth` |  -  |  -  | yes |  -  |
| `rewards.lottery` |  -  |  -  |  -  |  -  (Tier-2, planned) |

**Notes**

- **PIVX / `subsidyHalvingIntervalBlocks`:** PIVX has a multi-threshold waterfall in
  `GetBlockValue`, not a single halving field. When `initialBlockRewardSatoshis` is set, the whole
  `GetBlockValue` body is replaced with a simplified single-reward function (the height-1 premine
  `60001 * COIN` is preserved).
- **Dash / `initialBlockRewardSatoshis`:** `GetBlockSubsidy` is a smooth-decay function with no
  single initial-reward literal. Skipped.
- **Dash & Ravencoin / `maxMoneySatoshis`:** both derive `MAX_MONEY` from compile-time constants
  outside chainparams. Skipped.
- **PIVX / `powTargetTimespanSeconds`:** two competing timespan fields; the neutral field is not
  mapped. Skipped.
- **Dash / `maxReorgDepth`:** `nMaxReorganizationDepth` does not exist in Dash v23.1.3. Skipped.
- **Ravencoin / `maxReorgDepth`:** present on the chain-params object but inconsistent across
  networks. Skipped.
- The other PoW bases (Litecoin, Groestlcoin, ...) follow the Bitcoin column where the same anchors
  exist; per-base quirks are documented in [coin-types.md](coin-types.md).

---

## Validation rules

`forge validate --recipe <f>` runs **every** rule below and returns **all** problems (not just the
first). Each is reported to stderr as `SEVERITY code: message`; all are `ERROR`. The same rules gate
`forge new` before any files are written.

| Diagnostic code | Rule |
|-----------------|------|
| `identity.name` | non-empty / non-whitespace |
| `identity.pszTimestamp` | non-empty / non-whitespace |
| `identity.genesisPubKeyHex` | 130 hex chars starting with `04` |
| `genesisRewardSatoshis` | `> 0` |
| `networks` | each of `main` / `testnet` / `regtest` present |
| `networks.<name>.nBits` | parses as a `0x` hex compact target (uint32) |
| `networks.<name>.magicBytes` | exactly 8 hex chars (4 bytes) |
| `networks.<name>.p2pPort` | `1..65535` |
| `networks.<name>.rpcPort` | `1..65535` |
| `networks.<name>.pubkeyAddressPrefix` | `0..255` |
| `networks.<name>.scriptAddressPrefix` | `0..255` |
| `networks.<name>.secretKeyPrefix` | `0..255` |
| `networks.<name>.seedNodes[i]` | non-empty host of IPv4/DNS chars; any `:port` in `1..65535` |
| `branding.binaryName` | if present: lowercase alphanumeric, optional internal single hyphens; no leading/trailing/doubled hyphens |
| `branding.confFileName` | if present: non-empty |
| `economics.blockTargetSpacingSeconds` / `subsidyHalvingIntervalBlocks` / `initialBlockRewardSatoshis` / `maxMoneySatoshis` | if present: `> 0` |
| `difficulty.powTargetTimespanSeconds` | if present: `> 0` |
| `checkpointing.maxReorgDepth` | if present: `> 0` |
| `checkpointing.static` | each checkpoint: `height >= 0` and a 64-hex-char `hash` |
| `rewards.lottery.oneIn` | if `enabled`: `> 0` |
| `rewards.lottery.bonusMultiplier` | if `enabled`: `> 1` |

Fields not listed (`ticker`, `baseVersion`, `schema`, `bech32Hrp`, `nTime`) are not validated
beyond type parsing. Beyond these structural rules, `new` also fails if `algorithm` resolves to no
registered algorithm or if no generator matches the `base`.

---

## Fully-annotated example recipe

```jsonc
{
  // The frozen schema id  -  keep this literal string.
  "schema": "coincreators-recipe/v1",

  "identity": {
    "name": "MoonCoin",                       // required; basis for branding (-> "mooncoin")
    "ticker": "MOON",                          // informational
    "pszTimestamp": "MoonCoin 08/Jun/2026 a from-scratch SHA-256d demonstration coin", // <=90 ASCII bytes
    // 130 hex chars, uncompressed pubkey starting with 04 (genesis output; unspendable):
    "genesisPubKeyHex": "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f"
  },

  "base": "Bitcoin",                           // selects BitcoinPowGenerator
  "baseVersion": "v29.1",                      // informational; anchors target this exact tag
  "algorithm": "sha256d",                      // must match the base; managed-mined genesis
  "genesisRewardSatoshis": 5000000000,         // 50 coins; > 0 and <= MAX_MONEY

  // Optional knobs (each null/absent field keeps the base value):
  "economics": {
    "blockTargetSpacingSeconds": 120           // 2-minute blocks -> consensus.nPowTargetSpacing
    // "subsidyHalvingIntervalBlocks": 210000,
    // "initialBlockRewardSatoshis": 5000000000,
    // "maxMoneySatoshis": 2100000000000000
  },
  // "difficulty":   { "powTargetTimespanSeconds": 1209600, "allowMinDifficultyBlocks": false, "noRetargeting": false },
  // "checkpointing":{ "static": [ { "height": 0, "hash": "<64-hex genesis>" } ], "maxReorgDepth": 100 },
  // "rewards":      { "lottery": { "enabled": false, "oneIn": 100, "bonusMultiplier": 10 } },
  // "branding":     { "binaryName": "mooncoin", "brandName": "MoonCoin", "confFileName": "mooncoin.conf" },

  "networks": {
    "main": {
      "nTime": 1733904000,
      "nBits": "0x1e0ffff0",                   // easy target -> genesis mines in seconds
      "magicBytes": "4d4f4e41",                // 4 bytes -> pchMessageStart
      "p2pPort": 9333,
      "rpcPort": 9332,
      "bech32Hrp": "moon",                     // moon1q... segwit addresses
      "pubkeyLeadingChar": "M",                // ergonomic: solved to the version byte for "M"
      "scriptAddressPrefix": 5,
      "secretKeyPrefix": 178
      // "seedNodes": ["149.36.0.45", "seed.example.com:9333"]
    },
    "testnet": {
      "nTime": 1733904000, "nBits": "0x1e0ffff0", "magicBytes": "4d4f4e54",
      "p2pPort": 19333, "rpcPort": 19332, "bech32Hrp": "tmoon",
      "pubkeyAddressPrefix": 111, "scriptAddressPrefix": 196, "secretKeyPrefix": 239
    },
    "regtest": {
      "nTime": 1733904000, "nBits": "0x207fffff", "magicBytes": "4d4f4e52",
      "p2pPort": 19444, "rpcPort": 19443, "bech32Hrp": "rmoon",
      "pubkeyAddressPrefix": 111, "scriptAddressPrefix": 196, "secretKeyPrefix": 239
    }
  }
}
```
