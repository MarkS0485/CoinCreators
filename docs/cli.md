# CLI reference  -  `forge`

The `forge` command-line tool turns a JSON recipe into a complete, buildable cryptocurrency
daemon source tree, and maintains coins against upstream changes. It is a .NET 10 console app
(`src/Forge.Cli`); the tool command name and assembly name are both `forge`.

Related references: [recipe schema](RECIPE-REFERENCE.md), [coin types](coin-types.md),
[architecture](ARCHITECTURE.md), [build guide](BUILDING.md). For the headless WSS build agent
(`forge-agent`) see [COMMAND-CHANNEL.md](COMMAND-CHANNEL.md) and [AGENT.md](AGENT.md).

---

## Installing / running

No install is required  -  run from source:

```bash
dotnet run --project src/Forge.Cli -- <command> [options]
```

Everything after `--` is passed to the tool. Or install as a global .NET tool:

```bash
dotnet pack src/Forge.Cli -c Release -o ./nupkg
dotnet tool install --global --add-source ./nupkg forge
forge validate --recipe samples/mvp-moon.json
```

Throughout this guide `forge <command>` is equivalent to
`dotnet run --project src/Forge.Cli -- <command>`.

---

## Option parsing and the error model

- Options are **space-separated `--name value` pairs**. `--name=value` is **not** supported.
- Option order within a command does not matter. The first argument is the command verb.
- An unknown option is simply ignored; a *missing required* option produces a usage error.
- The global error model: any user/IO error is printed to **stderr** as `error: <message>` and the
  process exits **`2`**. `Main` catches `IOException`, `FormatException`, `KeyNotFoundException`
  and `InvalidOperationException` (e.g. recipe file not found, malformed JSON, unknown algorithm,
  an unachievable `pubkeyLeadingChar`) and routes them through this path.

The seven commands are `new`, `update`, `patchset`, `apply`, `validate`, `algos`,
`address-prefix`, plus `help` / `-h` / `--help`.

The built-in usage text:

```
forge  -  a from-scratch coin foundry

Usage:
  forge new --recipe <recipe.json> --base <source-tree> --out <dir> [--patchset <file>]
  forge update --recipe <recipe.json> --base <new-upstream-tree> --out <dir> [--prev-base <dir>] [--patchset <file>]
  forge patchset --base <upstream-tree> --coin <generated-tree> --out <file>
  forge apply --patch <file> --onto <upstream-tree>
  forge validate --recipe <recipe.json>
  forge algos
  forge address-prefix <char>   (e.g. M  -  solves the base58 version byte)
```

---

## `new`  -  generate a coin

Generates a complete, buildable coin source tree from a recipe.

```bash
forge new --recipe <recipe.json> --base <source-tree> --out <dir> [--patchset <file>]
```

### Options

| Flag | Type | Required | Default | Description |
|------|------|----------|---------|-------------|
| `--recipe <f>` | path | yes |  -  | Recipe JSON (`coincreators-recipe/v1`). |
| `--base <dir>` | path | yes |  -  | Unpacked base-chain source tree at the pinned tag (e.g. Bitcoin `v29.1`). |
| `--out <dir>` | path | yes |  -  | Output directory; created if absent. |
| `--patchset <f>` | path | no |  -  | Also write a unified diff of Forge's changes (scoped to the touched files) to this file. |

### Behaviour

1. `RecipeLoader.Load(--recipe)` parses the recipe into a `CoinSpec`.
2. `GenerationPipeline.Run(spec, --base, --out)` validates, resolves the algorithm and the
   matching generator, then copies the `--base` tree into `--out` (skipping `.git`).
3. **Genesis:** SHA-256d bases mine a fresh genesis per network (main / testnet / regtest) in
   managed C#; exotic-algorithm bases inject a self-mining loop for the daemon (see
   [ARCHITECTURE.md](ARCHITECTURE.md#managed-mined-vs-daemon-mined-genesis)).
4. Patches chain identity, branding, and any optional knobs.
5. Writes `COIN.md` plus `genesis.json` (managed-mined) or `genesis-mining.json` (daemon-mined).
6. If `--patchset` is given, writes the unified diff and prints its byte length.

### Inputs read / outputs written

- **Reads:** the recipe file, every file in `--base`.
- **Writes:** the full tree under `--out`, `COIN.md`, `genesis.json` *or* `genesis-mining.json`,
  and (optionally) the `--patchset` file.

### Exit codes

| Code | When |
|------|------|
| `0` | Tree generated successfully. |
| `1` | Generation failed  -  validation errors, no matching generator, an unknown algorithm, or a **patch anchor not found** (base tree drifted). Diagnostics print to stderr. |
| `2` | Usage error  -  a required option missing, recipe not found, malformed JSON. |

### Example

```bash
forge new --recipe samples/mvp-moon.json --base base-bitcoin --out out/moon --patchset out/moon.patch
```

Output (Bitcoin/PoW, managed-mined):

```
Generated MoonCoin (MOON) into out/moon
  main     genesis 000000abc... (nonce 12345)
  testnet  genesis 000000def... (nonce 67890)
  regtest  genesis 0f9188f1... (nonce 2)
  2334 files written.
  patch set written to out/moon.patch (48211 bytes).
```

Output (Dash/Masternode, daemon-mined):

```
Generated MoonCoin Masternode (MOOND) into out/moondash
  genesis: mined by the daemon at build time (compile-and-mine).
  8 files written.
```

---

## `update`  -  re-derive against a newer upstream

Re-runs a coin's recipe against a *newer* upstream base tree and classifies the outcome. Because
Forge patches by exact anchors, re-generation **is** the update: it either re-applies cleanly or
fails loudly when upstream moved an anchor. See [`docs/design/update-workflow.md`](design/update-workflow.md).

```bash
forge update --recipe <recipe.json> --base <new-upstream-tree> --out <dir> [--prev-base <dir>] [--patchset <file>]
```

### Options

| Flag | Type | Required | Default | Description |
|------|------|----------|---------|-------------|
| `--recipe <f>` | path | yes |  -  | The coin's recipe. |
| `--base <dir>` | path | yes |  -  | The **new** upstream checkout to re-derive against. |
| `--out <dir>` | path | yes |  -  | Output directory for the regenerated tree. |
| `--prev-base <dir>` | path | no |  -  | The previous upstream checkout. When supplied, lets the tool distinguish `Updated` (upstream touched a patched file) from `UpToDate` (it did not). |
| `--patchset <f>` | path | no |  -  | Write the coin's patch set against the new base (only when the outcome is producible). |

### Behaviour and status

`CoinUpdater.Update(...)` regenerates, then classifies:

| Status | Meaning | Exit |
|--------|---------|------|
| `Updated` | Re-applied cleanly; upstream changed one or more patched files. | `0` |
| `UpToDate` | Re-applied cleanly; upstream touched none of the coin's patched files (needs `--prev-base` to detect). | `0` |
| `BlockedOnUpstream` | Upstream moved/removed an anchor Forge depends on  -  cannot re-apply. Wait for upstream or update the generator. | `3` |
| `Failed` | A recipe/validation error unrelated to upstream drift. | `1` |

It prints `<name>: <Status>`, then each upstream-changed file as `upstream changed: <path>`, then
(on a producible outcome with `--patchset`) the patch byte length, else the diagnostics on stderr.

### Example

```bash
forge update --recipe recipes/moonpow01-baseline.json \
  --base base-bitcoin-v29.2 --prev-base base-bitcoin-v29.1 \
  --out out/moon-v29.2 --patchset out/moon-v29.2.patch
```

```
MoonCoin: Updated
  upstream changed: src/kernel/chainparams.cpp
  patch set written to out/moon-v29.2.patch (48233 bytes).
```

---

## `patchset`  -  diff two trees

Emits a unified diff of every difference between an upstream tree and a generated tree.

```bash
forge patchset --base <upstream-tree> --coin <generated-tree> --out <file>
```

### Options

| Flag | Type | Required | Description |
|------|------|----------|-------------|
| `--base <dir>` | path | yes | The upstream (original) tree. |
| `--coin <dir>` | path | yes | The generated (modified) tree. |
| `--out <f>` | path | yes | Output file for the unified diff. |

### Behaviour

`TreePatchSet.CreateFullTree(--base, --coin)` walks both trees and emits a unified diff. It
**skips** the directories `.git`, `build`, `bin`, `obj`, `.libs`, and `depends` (build artefacts
and VCS metadata, not source). Prints either `No differences between the trees.` or
`Patch set written to <out> (<n> bytes).`

### Exit codes

| Code | When |
|------|------|
| `0` | Diff written (even if empty). |
| `2` | A required option missing. |

---

## `apply`  -  apply a unified patch

Applies a unified patch onto an upstream tree, locating hunks by context (so the patch survives
unrelated upstream insertions/removals above the change).

```bash
forge apply --patch <file> --onto <upstream-tree>
```

### Options

| Flag | Type | Required | Description |
|------|------|----------|-------------|
| `--patch <f>` | path | yes | The unified patch (e.g. from `patchset`). |
| `--onto <dir>` | path | yes | The target tree to apply onto, typically a fresh upstream checkout. |

### Behaviour

`PatchApplier.Apply(...)` locates each hunk by its context lines with an **offset search**
(window <= 50,000 lines). A hunk whose context can no longer be found is **rejected** (never
force-applied). A file is written back only if **all** its hunks apply. New-file hunks
(`--- /dev/null`) are written verbatim. Every target path is **containment-checked** against the
target root  -  a `+++ b/../../etc/...` or absolute path is rejected, not written. Per file it
prints `<path>: ok|REJECTED (<reason>) [<n> applied, <m> rejected]`, then a final line.

### Exit codes

| Code | When |
|------|------|
| `0` | Patch applied cleanly (every hunk applied). |
| `3` | One or more hunks were rejected  -  "blocked on upstream". |
| `2` | A required option missing. |

### Example

```bash
forge apply --patch out/moon.patch --onto base-bitcoin-v29.2
```

```
  src/kernel/chainparams.cpp: ok [6 applied, 0 rejected]
  src/common/args.cpp: ok [5 applied, 0 rejected]
Patch applied cleanly.
```

---

## `validate`  -  check a recipe

Validates a recipe without generating anything; useful as a pre-flight check or in CI.

```bash
forge validate --recipe <recipe.json>
```

| Flag | Type | Required | Description |
|------|------|----------|-------------|
| `--recipe <f>` | path | yes | The recipe to validate. |

`RecipeValidator.Validate` runs **every** rule and returns **all** problems (not just the first).
On success prints `OK: <name> recipe is valid.` and exits `0`. On failure prints one structured
diagnostic per problem to **stderr** as `SEVERITY code: message` and exits `1`. The full rule list
is in [RECIPE-REFERENCE.md](RECIPE-REFERENCE.md#validation-rules).

```
ERROR identity.genesisPubKeyHex: must be a 130-hex-char uncompressed public key starting with '04'
ERROR networks.main.magicBytes: must be exactly 8 hex characters (4 bytes)
ERROR networks.main.p2pPort: port 0 is out of range (1..65535)
```

| Code | When |
|------|------|
| `0` | No problems. |
| `1` | One or more problems (printed to stderr). |
| `2` | A required option missing, recipe not found, or malformed JSON. |

---

## `algos`  -  list algorithms

Lists the PoW algorithm catalogue. Takes no options; always exits `0`.

```bash
forge algos
```

```
Algorithms:
  sha256d    ClassicGpu    SHA-256d (double SHA-256)
  x11        ClassicGpu    X11 (Dash)
  quark      ClassicGpu    Quark (PIVX)
  x16r       AsicResistant X16R (Ravencoin)
  scrypt     ClassicGpu    Scrypt (Litecoin/Dogecoin)
  ...
```

Columns are the recipe `algorithm` id, the design class (`ClassicGpu` / `CpuFriendly` /
`CpuOnly` / `AsicResistant`), and the display name. The catalogue has **19 ids**: `sha256d`
(managed-mined) plus 18 compile-mined entries. See [coin-types.md](coin-types.md#algorithm-catalogue)
for the full list.

---

## `address-prefix`  -  solve a base58 version byte

Solves the base58 version byte that makes P2PKH/P2SH addresses on the chain start with a chosen
leading character.

```bash
forge address-prefix <char>
```

`<char>` is a single character (passed positionally, not as an option).

`AddressPrefixSolver.Solve` brute-forces all 256 version bytes over 13 sample hashes and returns
the byte whose leading character is the requested one for **every** sample (i.e. stable across the
hash space). On success it prints the byte (decimal + hex) and an example address; if no byte is
stable it prints an explanation and exits `1`.

### Example  -  found

```bash
forge address-prefix M
```

```
Leading 'M'  ->  base58 version byte 50 (0x32)
  set as pubkeyAddressPrefix / scriptAddressPrefix in the recipe network(s).
  example address (zero hash): M...
```

Copy the byte into the recipe, or use the ergonomic `pubkeyLeadingChar: "M"` shorthand directly
(the loader runs the same solver).

### Example  -  not found

```bash
forge address-prefix 0
```

```
No chain-wide address can start with '0'.
Only the FIRST character is a chain parameter (set by the base58 version byte);
'0', 'O', 'I', 'l' are not in the base58 alphabet, and some characters only occur
as unstable boundary cases. A multi-character prefix like "M00n" is a per-address
wallet vanity grind, not a chain setting.
```

### Exit codes

| Code | When |
|------|------|
| `0` | A stable version byte was found. |
| `1` | No stable byte yields that leading character. |
| `2` | No character given, or more than one. |

**Notes:** Only the *first* character is chain-wide (a function of the version byte alone).
Subsequent characters depend on the per-address hash and cannot be fixed chain-wide  -  a
multi-character prefix is a wallet-time vanity grind. `0`, `O`, `I`, `l` are not in the base58
alphabet. Some characters occur only at unstable byte boundaries and are rejected.

---

## Exit-code summary

| Code | Meaning |
|------|---------|
| `0` | Success. |
| `1` | Operation failure  -  `new`/`validate` problems, `update` `Failed`. |
| `2` | Usage / input error (`error: <msg>` on stderr). |
| `3` | Blocked on upstream  -  `update` `BlockedOnUpstream`, `apply` rejected hunks. |

---

## Troubleshooting

**`generation failed: ... patch ... anchor`**  -  the base tree is not the pinned version. Generators
match each anchor exactly once in its region; if the base drifted, the anchor is not found and
generation aborts (exit `1`) rather than emitting a broken tree. Re-clone the pinned tag into a
fresh `--out`. Pinned tags are recorded in `templates/bases/manifest.json` (Bitcoin `v29.1`, Dash
`v23.1.3`, PIVX `v5.6.1`, Ravencoin `v4.6.1`, and the candidate bases).

**`new` hangs / "exhausted the 32-bit nonce space"**  -  Bitcoin/SHA-256d only. An easy `nBits`
(large target, e.g. `0x1e0ffff0`/`0x207fffff`) is found in seconds; a hard mainnet target
(`0x1d00ffff`) can require billions of hashes. Use an easier `nBits` or adjust `nTime`.

**Daemon rejects its genesis at startup**  -  should not happen on a freshly generated tree; almost
always a hand-edited or stale `--out`. Regenerate into a clean directory.

**Exotic-base daemon shows no `GENESISMINE` line**  -  for PIVX, the Sapling `*.params` must be in
`~/.pivx-params` (or the rebranded `~/<binaryName>-params`); check `regtest-console.log` for a
missing-dependency error. See [BUILDING.md](BUILDING.md).
