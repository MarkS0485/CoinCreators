# Configurable consensus / economics knobs

Research + design for letting a recipe define the parameters that distinguish real
altcoins. Bases studied: **Bitcoin v29.1** (CMake, `src/kernel/chainparams.cpp` +
`src/validation.cpp`), **Dash v23.1.3**, **PIVX v5.6.1**, **Ravencoin v4.6.1**
(autotools, `src/chainparams.cpp` + `src/pow.cpp` + `src/validation.cpp`).

All four are Bitcoin-derived, so the knobs live in predictable places. Two tiers:
**Tier 1** is parametric (change a value the base already reads)  -  low risk, broadly
base-agnostic. **Tier 2** injects/*replaces* consensus C++  -  base-specific, must be
deterministic and is gated behind explicit opt-in.

---

## Capability matrix

| Knob | Bitcoin | Dash | PIVX | Ravencoin | Where | Tier |
|---|---|---|---|---|---|---|
| Block target spacing | `nPowTargetSpacing` 600 | `nPowTargetSpacing` 150 | `nTargetSpacing` 60 | `nPowTargetSpacing` 60 | chainparams ctor | 1 |
| Retarget timespan / interval | `nPowTargetTimespan` 2w | DGW window | PoS | DGW/`nPowTargetTimespan` | chainparams ctor | 1 |
| Min-difficulty blocks | `fPowAllowMinDifficultyBlocks` | same | same | same | chainparams ctor | 1 |
| No-retargeting (regtest-style) | `fPowNoRetargeting` | same | n/a | same | chainparams ctor | 1 |
| Initial block subsidy | `50*COIN` | `GetBlockSubsidy` | `GetBlockValue` | `GetBlockSubsidy` | validation.cpp | 1 |
| Halving interval | `nSubsidyHalvingInterval` 210000 | smooth -7%/yr | custom | halving | chainparams / validation | 1 |
| Max money | `MAX_MONEY` (amount.h) | same | same | same | consensus/amount.h | 1 |
| Premine | first-block subsidy bump | same | same | same | validation.cpp | 1 |
| Static checkpoints | `checkpointData` | `checkpointData` | `mapCheckpoints` | `checkpointData` | chainparams ctor | 1 |
| Max-reorg depth |  -  | `nMaxReorganizationDepth` | `nMaxReorganizationDepth` |  -  | chainparams ctor | 1 |
| **Address leading char** | base58 version byte + bech32 hrp | version byte | version byte | version byte | chainparams ctor | 1 |
| Genesis message | `pszTimestamp` (DONE) | same | same | same | chainparams.cpp | 1 |
| Auto-checkpoint (sync-ckpt) |  -  (Peercoin-style) |  -  |  -  |  -  | inject net msg + checkpoints.cpp | 2 |
| Lottery / bingo blocks |  -  |  -  | superblocks (governance) |  -  | inject into GetBlockSubsidy | 2 |
| Difficulty algorithm swap |  -  | DGW native |  -  | DGW/LWMA | replace GetNextWorkRequired | 2 |

### Notes per knob

- **Spacing / retarget / flags / checkpoints / max-reorg**: all are plain assignments
  in the per-network chainparams constructor  -  the existing region-scoped `PatchSetEngine`
  handles them exactly like the prefix/port patches already do. Field names differ slightly
  per base (`nPowTargetSpacing` vs PIVX `nTargetSpacing`) so each generator maps the neutral
  recipe field to its base's identifier.
- **Block subsidy / halving / premine**: the *initial* subsidy is usually a literal
  (`CAmount nSubsidy = 50 * COIN;`) in `GetBlockSubsidy`/`GetBlockValue` (validation.cpp),
  and the halving cadence is `nSubsidyHalvingInterval >> (height / interval)`. Patch the
  literal + the interval. Premine = bump the height-1 (or genesis) subsidy. Base-specific
  file, but a single well-anchored patch each.
- **Address leading char (the requested one):** a base58check address's first character is
  set by the **version byte** (`base58Prefixes[PUBKEY_ADDRESS]`, `[SCRIPT_ADDRESS]`,
  `[SECRET_KEY]`). The recipe already carries these as raw numbers; the new ergonomic layer
  lets the recipe say `"pubkeyLeadingChar": "M"` and the generator **solves** for the byte.
  Bech32 (segwit) addresses instead use the human-readable part (`bech32_hrp`, e.g. `moon`)
   -  already a recipe field. **Only the first character is controllable chain-wide** (it's a
  function of the version byte, identical for every address on the chain). The *next*
  characters depend on the per-address hash, so a multi-character prefix like `M00n` for
  **every** address is not achievable without per-address vanity grinding  -  that's a
  wallet-time activity, not a chain parameter. We support the single leading char (and report
  the few version bytes whose leading char is unstable across the hash space).
- **Lottery / bingo (Tier 2):** no base has generic "lucky blocks", but it's a clean
  injection into `GetBlockSubsidy`: seed a PRNG with the *previous* block hash (consensus-safe,
  all nodes agree), and if `seed % oneIn == 0` multiply the subsidy. Must be deterministic and
  fully covered by tests; gated behind `rewards.lottery.enabled`.
- **Auto-checkpoint (Tier 2):** the Peercoin/NovaCoin sync-checkpoint (a broadcast,
  signed checkpoint) is a protocol-message addition  -  heavy. The lighter, recommended form is
  a **hardened-depth** rule (`nMaxReorganizationDepth`, which Dash/PIVX already expose) so
  blocks deeper than N are irreversible. Full sync-checkpoint is a later, opt-in Tier-2 item.
- **Difficulty algorithm swap (Tier 2):** swapping retarget math (e.g. forcing LWMA) is large
  surgery in `pow.cpp`. We expose the existing algo's *tuning* in Tier 1; a true swap is a
  per-base Tier-2 task.

---

## Recipe schema additions (v1, all optional / back-compatible)

```jsonc
"economics": {
  "blockTargetSpacingSeconds": 120,
  "subsidyHalvingIntervalBlocks": 210000,
  "initialBlockRewardSatoshis": 5000000000,
  "maxMoneySatoshis": 8400000000000000,
  "premineSatoshis": 0
},
"difficulty": {
  "powTargetTimespanSeconds": 1209600,
  "allowMinDifficultyBlocks": false,
  "noRetargeting": false
},
"checkpointing": {
  "static": [ { "height": 0, "hash": "<genesis>" } ],
  "maxReorgDepth": 100
},
"rewards": {
  "lottery": { "enabled": false, "oneIn": 100, "bonusMultiplier": 10 }   // Tier 2
},
"addressing": {
  "pubkeyLeadingChar": "M",     // solves base58Prefixes[PUBKEY_ADDRESS]
  "scriptLeadingChar": "m",     // solves [SCRIPT_ADDRESS]
  "bech32Hrp": "moon"           // already supported per-network
}
```

Neutral field names; each generator maps them onto its base's identifiers and patches
the per-network chainparams region (and validation.cpp for subsidy). Anything omitted
keeps the base's value. `addressing.*LeadingChar` is resolved by `AddressPrefixSolver`
into the numeric `pubkeyAddressPrefix` / `scriptAddressPrefix` the recipes already use,
so it composes with the existing prefix patching.

## Implementation order

1. **`AddressPrefixSolver` + `Base58Check`** (Core)  -  done first; self-contained, testable
   against known chains (BTC `1`/`3`, Dash `X`, Doge `D`, LTC `L`/`M`). CLI `address-prefix`.
2. Wire `addressing.*LeadingChar` -> numeric prefixes in `RecipeLoader`/validation.
3. Tier-1 chainparams knobs (spacing, difficulty flags, checkpoints, max-reorg) via the
   region patch in each generator.
4. Tier-1 subsidy/halving/premine via a validation.cpp anchor per base.
5. Tier-2 (opt-in, careful, per-base): lottery blocks, sync-checkpoint, difficulty swap.
