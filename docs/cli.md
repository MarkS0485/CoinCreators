# CLI reference — `coincreators`

The `coincreators` command-line tool turns a JSON recipe into a complete, buildable
cryptocurrency daemon source tree. It is a .NET 10 console app; the tool command name and
assembly name are both `coincreators`.

For the recipe field reference see [`RECIPE-REFERENCE.md`](RECIPE-REFERENCE.md). For a guided
end-to-end workflow see [`USING-COINCREATORS.md`](USING-COINCREATORS.md). For the build guide
see [`BUILDING.md`](BUILDING.md).

---

## Installing / running

### Run from source with `dotnet run`

No install required. Everything after `--` is passed to the tool:

```bash
dotnet run --project src/CoinCreators.Cli -- <command> [options]
```

Examples:

```bash
dotnet run --project src/CoinCreators.Cli -- validate --recipe samples/mvp-moon.json
dotnet run --project src/CoinCreators.Cli -- address-prefix M
```

### Install as a global .NET tool

```bash
dotnet pack src/CoinCreators.Cli -c Release -o ./nupkg
dotnet tool install --global --add-source ./nupkg coincreators
coincreators validate --recipe samples/mvp-moon.json
```

Throughout this guide `coincreators <command>` is equivalent to
`dotnet run --project src/CoinCreators.Cli -- <command>`.

---

## Usage

Running `coincreators` with no arguments (or `-h` / `--help` / `help`) prints:

```
coincreators — a from-scratch coin foundry

Usage:
  coincreators new --recipe <recipe.json> --base <bitcoin-source-tree> --out <dir>
  coincreators validate --recipe <recipe.json>
  coincreators algos
  coincreators address-prefix <char>   (e.g. M — solves the base58 version byte)
```

Options are passed as `--name value` pairs (space-separated; `--name=value` is not supported).
Order does not matter within a command.

---

## `new` — generate a coin

Generates a complete, buildable coin source tree from a recipe.

```bash
coincreators new --recipe <recipe.json> --base <source-tree> --out <dir>
```

### Options

| Flag | Required | Description |
|------|----------|-------------|
| `--recipe <f>` | yes | Path to the recipe JSON (`coincreators-recipe/v1`). |
| `--base <dir>` | yes | Path to an unpacked base chain source tree at the pinned version. Bitcoin → v29.1; Dash → v23.1.3; PIVX → v5.6.1; Ravencoin → v4.6.1. |
| `--out <dir>` | yes | Output directory for the generated tree. Created if absent. |

### What it does

1. Loads and validates the recipe.
2. Copies the entire `--base` tree into `--out` (`.git` is skipped).
3. For Bitcoin/sha256d: mines a fresh genesis block for each network (main, testnet, regtest)
   in managed code.
   For Dash/x11, PIVX/quark, Ravencoin/x16r: injects a self-mining loop so the daemon mines
   its own genesis on the build box — these algorithms cannot be computed in managed C#.
4. Patches the chain-identity files (`chainparams.cpp`, `chainparamsbase.cpp`, etc.) with the
   new identity, mined genesis constants (if managed-mined), and any optional recipe knobs.
5. Renames binaries in the build system.
6. Writes `COIN.md` (human-readable summary) and either `genesis.json` (Bitcoin — mined
   constants) or `genesis-mining.json` (others — inputs for the daemon's self-mining loop).

If any required option is missing, the command fails with a usage error (exit `2`). If a patch
anchor cannot be found exactly once in its region (typically because the base tree is not the
pinned version), generation fails loudly (exit `1`) rather than silently producing a broken tree.

### Examples

```bash
# PoW (Bitcoin base)
coincreators new --recipe samples/mvp-moon.json --base base-bitcoin --out out/moon

# Masternode (Dash base)
coincreators new --recipe samples/mvp-moondash.json --base base-dash --out out/moondash

# PoS (PIVX base)
coincreators new --recipe samples/mvp-moonstake.json --base base-pivx --out out/moonstake

# Token/Asset (Ravencoin base)
coincreators new --recipe samples/mvp-moontoken.json --base base-raven --out out/moontoken
```

### Example output (Bitcoin/PoW)

```
Generated MoonCoin (MOON) into out/moon
  main     genesis 000000... (nonce 12345)
  testnet  genesis 000000... (nonce 67890)
  regtest  genesis 0f1e2d... (nonce 2)
  2334 files written.
```

### Example output (Dash/Masternode)

```
Generated MoonCoin Masternode (MOOND) into out/moondash
  genesis: mined by the daemon at build time (compile-and-mine).
  8 files written.
```

---

## `validate` — check a recipe

Validates a recipe without generating anything. Useful as a pre-flight check before `new` or in CI.

```bash
coincreators validate --recipe <recipe.json>
```

### Options

| Flag | Required | Description |
|------|----------|-------------|
| `--recipe <f>` | yes | Path to the recipe JSON to validate. |

### What it does

Parses the recipe and runs every validation rule. On success prints `OK: <name> recipe is valid.`
and exits `0`. On failure prints one structured diagnostic per problem to **stderr** and exits `1`.

### Example — valid recipe

```bash
coincreators validate --recipe samples/mvp-moon.json
```

```
OK: MoonCoin recipe is valid.
```

### Example — invalid recipe (diagnostics go to stderr)

```
ERROR identity.genesisPubKeyHex: must be a 130-hex-char uncompressed public key starting with '04'
ERROR networks.main.magicBytes: must be exactly 8 hex characters (4 bytes)
ERROR networks.main.p2pPort: port 0 is out of range (1..65535)
```

Each diagnostic is `SEVERITY code: message` where `code` is the exact field path. See
[`RECIPE-REFERENCE.md`](RECIPE-REFERENCE.md#validation-rules) for all codes and rules.

---

## `algos` — list algorithms

Lists the PoW algorithms the foundry knows about. Takes no options.

```bash
coincreators algos
```

### Example output

```
Algorithms:
  sha256d    ClassicGpu    SHA-256d (double SHA-256)
  x11        ClassicGpu    X11 (Dash)
  quark      ClassicGpu    Quark (PIVX)
  x16r       AsicResistant X16R (Ravencoin)
```

The columns are the recipe `algorithm` id, the algorithm's design class, and its display name.

`sha256d` is the only algorithm for which the foundry mines genesis in managed code. The other
three (`x11`, `quark`, `x16r`) are registered as "compile-mined" stubs: recipes that use them
validate and generate correctly, but genesis is mined by the daemon on first start.

---

## `address-prefix` — solve a base58 version byte

Solves the base58 version byte that makes P2PKH/P2SH addresses on the chain start with a desired
leading character.

```bash
coincreators address-prefix <char>
```

`<char>` must be a single character.

### What it does

Brute-forces all 256 version bytes over a spread of sample hashes and returns the byte whose
leading character matches `<char>` stably for every sample. If no byte is stable, prints an
explanation and exits `1`.

### Example — character found

```bash
coincreators address-prefix M
```

```
Leading 'M'  ->  base58 version byte 50 (0x32)
  set as pubkeyAddressPrefix / scriptAddressPrefix in the recipe network(s).
  example address (zero hash): M...
```

Copy the byte value into the recipe:

```jsonc
"main": {
  "pubkeyAddressPrefix": 50,   // or use pubkeyLeadingChar: "M" directly
  ...
}
```

Or use the ergonomic shorthand directly in the recipe (handled by the loader):

```jsonc
"main": {
  "pubkeyLeadingChar": "M",
  ...
}
```

### Example — character not found

```bash
coincreators address-prefix 0
```

```
No chain-wide address can start with '0'.
Only the FIRST character is a chain parameter (set by the base58 version byte);
'0', 'O', 'I', 'l' are not in the base58 alphabet, and some characters only occur
as unstable boundary cases. A multi-character prefix like "M00n" is a per-address
wallet vanity grind, not a chain setting.
```

Exit code `1`.

### Important notes on address characters

- Only the **first** character of an address is a chain parameter. It is determined by the
  version byte alone, identically for every address on the chain.
- Subsequent characters depend on the per-address hash and cannot be fixed chain-wide.
- A multi-character address prefix (e.g. `M00n` for every address) is a **wallet-time vanity
  grind**, not a chain setting. CoinCreators does not support multi-character vanity grinding.
- Characters `0`, `O`, `I`, `l` are not in the base58 alphabet and can never be address prefixes.
- Some characters only appear at unstable version-byte boundary positions (the leading character
  differs across the hash space). These are also rejected.

---

## Exit codes

| Code | Meaning | When |
|------|---------|------|
| `0` | Success | `new` generated the tree; `validate` found no problems; `algos`, `address-prefix` (found), or help ran successfully. |
| `1` | Operation failure | `new` failed during generation (e.g. a patch anchor was not found); `validate` found one or more problems; `address-prefix` found no stable byte for the requested character. |
| `2` | Usage / input error | Unknown command; a required option was missing; recipe file not found; malformed JSON; unknown algorithm; a `pubkeyLeadingChar` that is not chain-achievable. The message is printed to stderr as `error: <message>`. |

---

## Troubleshooting

### `generation failed: ... patch ... anchor`

The most common cause is a **base tree that is not the pinned version**. The generator matches
each patch anchor exactly once in its region; if the base has drifted, the anchor is not found and
generation aborts (exit `1`) rather than emitting a half-patched, non-building tree. Fix:
re-clone the pinned tag into a fresh `--out` directory.

Pinned tags: Bitcoin `v29.1`, Dash `v23.1.3`, PIVX `v5.6.1`, Ravencoin `v4.6.1`.

### "Difficulty too hard" / `new` hangs

Only applies to the Bitcoin/SHA-256d generator (the others mine genesis in the daemon). Genesis
is mined by incrementing the nonce. An easy `nBits` (large target, e.g. `0x1e0ffff0`) is found
in a few seconds; a hard target (e.g. `0x1d00ffff`) can require billions of hashes. If no nonce
in the 32-bit space satisfies the target:

```
error: exhausted the 32-bit nonce space without meeting the target; raise the powLimit (nBits) or adjust nTime.
```

Fix: use a larger/easier `nBits` or change `nTime`.

### The daemon rejects its genesis at startup (Bitcoin/PoW only)

Should not happen with a freshly generated tree. If it does, you are almost certainly running a
tree that was hand-edited after generation or built from a stale `--out`. Regenerate into a clean
directory and rebuild.

### Dash/PIVX/Ravencoin daemon fails to start — no `GENESISMINE` line

If the daemon starts but does not log `UpdateTip: new best=... height=0`, check:

- For PIVX: the Sapling parameter files (`*.params`) must exist in `~/.pivx-params` (or the
  equivalent path for your coin's branding). Copy them from the `params/` directory in the
  generated tree.
- Check the `regtest-console.log` for error messages. The most common issue after a fresh
  generation is a missing dependency (`libssl`, `libboost`, `libdb`, etc.).

### `validate` reports problems

Each diagnostic is `SEVERITY code: message` where `code` is the exact field path. Look up the
code in [`RECIPE-REFERENCE.md`](RECIPE-REFERENCE.md#validation-rules) for the rule and how to
fix it.

### `error: ...` with exit 2

A usage or input error. Causes: missing required option, unknown command, recipe file not found,
malformed JSON, unknown algorithm id, or a `pubkeyLeadingChar` that is not achievable as a
chain-wide base58 leading character.
