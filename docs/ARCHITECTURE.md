# Architecture  -  Forge Core by CoinCreators

Forge is a from-scratch cryptocurrency **coin foundry**. Given a JSON recipe and an unpacked
copy of an upstream chain's source tree, it produces a complete, buildable coin daemon source
tree  -  a fork of the base chain with the chain identity rewritten and a fresh genesis block
either mined outright or arranged to be mined by the generated daemon on first start.

It is the *inversion* of a wallet or exchange: those **consume** running coin daemons over RPC;
Forge **produces** the coins. The whole engine is standalone .NET 10 with **no dependency on any
external crypto library**  -  the genesis serialisation, SHA-256d miner, Base58Check encoder and
unified-diff machinery are all implemented in-repo.

This page is the end-to-end map. For the surfaces it describes in detail, see:

- [CLI reference](cli.md)  -  the `forge` command-line tool.
- [Command channel](COMMAND-CHANNEL.md) + [Agent operations](AGENT.md)  -  the `forge-agent` WSS protocol.
- [Recipe reference](RECIPE-REFERENCE.md)  -  the `coincreators-recipe/v1` schema.
- [Coin types](coin-types.md)  -  all 22 generators.
- [Public API reference](API-REFERENCE.md)  -  the library types.

---

## The end-to-end pipeline

```
recipe.json                 base tree (upstream, pinned tag)
    |                              |
    v                              |
RecipeLoader.Load  >  CoinSpec   |
    |                              |
    v                              |
RecipeValidator.Validate           |   (exhaustive  -  every problem returned)
    |  (errors? -> stop, no files) |
    v                              |
GenerationPipeline.Run  <
    |
    | 1. validate (again, defensively)
    | 2. resolve algorithm in AlgorithmCatalogue       (unknown -> fail)
    | 3. pick the ICoinGenerator whose Base == spec.Base && CanGenerate(spec)
    | 4. build GenerationContext { baseTreePath, outputPath, algorithm }
    v
ICoinGenerator.Generate(spec, context)
    |
    | a. copy the base tree into --out  (skips .git)
    | b. GENESIS:
    |      - Bitcoin / Namecoin -> GenesisMiner.Mine() in managed C#  (constants known here)
    |      - every other base   -> GenesisH0.InjectMiningLoops() rewrites the genesis asserts
    |                          in chainparams.cpp into a nonce-search loop; the *daemon*
    |                          mines its own genesis on first start and prints GENESISMINE
    | c. patch chain identity (magic, ports, base58 prefixes, bech32 HRP, genesis call/asserts,
    |    seed nodes) per network via the region-scoped PatchSetEngine
    | d. patch branding (executable output names + conf file + data dirs)
    | e. patch optional knobs (economics / difficulty / checkpointing / rewards) when present
    | f. write genesis.json (managed-mined) OR genesis-mining.json (daemon-mined)
    | g. write COIN.md (human-readable summary)
    v
GenerationResult { Success, Files[], Diagnostics[], Genesis{network -> constants} }
```

A failed patch anchor (the base tree drifted from the pinned tag) throws `PatchAnchorException`
inside the generator, which is caught and returned as a `Diagnostic.Error("patch", ...)`  -  the
**fail-loud** contract: never emit a half-patched, non-building tree.

The same `GenerationPipeline` powers three entry points: the `forge new` CLI command, the
`Forge.Update.CoinUpdater` (re-derive against a newer upstream), and the `forge-agent` job runner
(`Build` / `Patchset` / `Update` verbs over WSS).

---

## Managed-mined vs daemon-mined genesis

A genesis block must satisfy the chain's proof-of-work target before the daemon will accept it at
startup (it `assert`s the genesis hash). Forge has two strategies, chosen per **generator**.
Managed mining is only possible for `sha256d` (the one algorithm Forge can hash in C#), but it is
*not* automatic for every sha256d base  -  only the Bitcoin and Namecoin generators opt into it; all
other generators (including sha256d bases such as Syscoin, eCash, BitcoinGold, Particl and Peercoin)
use the daemon compile-and-mine path:

| | **Managed-mined** | **Daemon-mined (compile-and-mine / GenesisH0)** |
|---|---|---|
| Algorithm | `sha256d` (the only managed-*mineable* algorithm) | every exotic algorithm (x11, quark, x16r, scrypt, ...) **and** sha256d bases that opt out |
| Bases | Bitcoin, Namecoin | Dash, PIVX, Ravencoin, Litecoin, Syscoin, eCash, BitcoinGold, Particl, Peercoin, and all other PoW/Token bases |
| Who mines | `GenesisMiner.Mine()` in C# (SHA-256d is fast and byte-exact with the daemon) | the **generated daemon**, on first start, on the build box |
| Constants known at generate time? | yes  -  block hash, merkle root, nonce written into `chainparams.cpp` and `genesis.json` | no  -  generator injects a mining loop; daemon prints a `GENESISMINE ...` line on stderr; the operator pins the printed hash |
| Artifact | `genesis.json` (per-network `hash`/`merkle`/`nonce`/`bits`) | `genesis-mining.json` (per-network `nTime`/`nBits`/`algorithm`, `minedBy: daemon`) |
| `GenerationResult.Genesis` | populated (one entry per network) | empty |
| CLI output line | `main genesis 000... (nonce N)` | `genesis: mined by the daemon at build time (compile-and-mine).` |

Why two strategies? A block's **identifier** hash (`hashGenesisBlock`) is always SHA-256d of the
80-byte header. Its **PoW** hash is whatever the algorithm computes. For SHA-256d coins these
coincide, so a managed miner can find a valid nonce and the constants are known up front. For
Scrypt/X11/Quark/X16R/Equihash coins there is no reliable managed implementation of the PoW hash,
so `Forge.Algorithms.CompileMinedAlgorithm.Hash()` throws by design  -  instead Forge rewrites every
`assert(consensus.hashGenesisBlock == uint256S("0x..."))` in `chainparams.cpp` into a C++ loop that
increments the nonce until the block's own `GetHash()` meets the target, prints the result, and
sets the hash. This is proven on Dash/X11, and the technique (named after the GenesisH0 tool) is in
`Forge.Generators.Common.GenesisH0`.

---

## Project responsibilities

The solution (`CoinCreators.slnx`) has 15 source projects (14 `Forge.*` engine
projects plus the `Foundry.Core` web app) and 11 test projects.

| Project | Responsibility |
|---------|----------------|
| `Forge.Algorithms` | PoW algorithm abstraction (`IHashAlgorithm`), managed `Sha256dAlgorithm`, the `CompileMinedAlgorithm` stub, and `AlgoDescriptor` metadata. |
| `Forge.Genesis` | Byte-exact genesis construction (`GenesisBuilder`), the SHA-256d miner (`GenesisMiner`), validated `GenesisParameters`, mined `GenesisConstants`, and the Bitcoin wire-format writer (`BitcoinWriter`). No external crypto. |
| `Forge.Core` | The recipe model (`CoinSpec` + sub-records), JSON loader (`RecipeLoader`), exhaustive validator (`RecipeValidator`), the generator pipeline (`GenerationPipeline`/`ICoinGenerator`), the algorithm catalogue (`AlgorithmCatalogue`), `AddressPrefixSolver` + `Base58Check`, and `Diagnostic`. |
| `Forge.Templates` | The region-scoped patch engine (`PatchSetEngine`: `ReplaceGlobalOnce` / `ReplaceInRegion` / `ReplaceInRegionRegex`, throwing `PatchAnchorException` on a missing/ambiguous anchor) and `PowLimitFormatter` (compact `nBits` -> 64-hex `uint256`). |
| `Forge.Generators.Common` | Shared generator helpers: `GenesisH0` (compile-and-mine loop injection), `MakefileProgramRenamer` (autotools program rename), `SeedNodes` (seed-list C++ emission). |
| `Forge.Generators.Pow` | 16 PoW generators (Bitcoin, Litecoin, Groestlcoin, ...) + `DeepRebrand` shared rebranding. |
| `Forge.Generators.Masternode` | 2 masternode generators (Dash, Syscoin). |
| `Forge.Generators.Pos` | 3 proof-of-stake generators (PIVX, Particl, Peercoin). |
| `Forge.Generators.Token` | 1 asset/token generator (Ravencoin). |
| `Forge.Patches` | Unified-diff machinery decoupled from generation: `TreePatchSet` (diff two trees), `PatchApplier` (apply a patch with context-offset hunk location), `UnifiedDiff`. Powers `forge patchset` / `forge apply` and the update workflow. |
| `Forge.Update` | `CoinUpdater`  -  re-derives a coin against a newer upstream base and classifies the outcome (`Updated` / `UpToDate` / `BlockedOnUpstream` / `Failed`). |
| `Forge.Protocol` | The WSS command-channel wire types: `SignedEnvelope` (HMAC), `ReplayGuard`, `Messages` (`FrameKind`, `JobVerb`, `JobRequest`, `JobResult`, `LogFrame`), `ProtocolJson`. Shared by the agent and any portal. |
| `Forge.Agent` | The `forge-agent` binary: dials out to a portal over WSS, authenticates frames, and runs jobs (`PortalConnection`, `JobRunner`, `BaseTreeResolver`, `ProcessRunner`). |
| `Forge.Cli` | The `forge` binary: argument parsing and the 7 commands. |

### Dependency direction

```
Forge.Cli > Forge.Core, Forge.Generators.*, Forge.Patches, Forge.Update
Forge.Agent > Forge.Core, Forge.Generators.*, Forge.Patches, Forge.Update, Forge.Protocol
Forge.Update > Forge.Core, Forge.Patches
Forge.Generators.* > Forge.Core, Forge.Templates, Forge.Genesis, Forge.Generators.Common
Forge.Core > Forge.Algorithms, Forge.Genesis
Forge.Genesis > Forge.Algorithms
Forge.Protocol  (standalone  -  only System.Text.Json)
```

---

## Build discipline

The codebase compiles under a strict ruleset: `TreatWarningsAsErrors`, analyzers at
`latest-all`, and **checked arithmetic** (`CheckForOverflowUnderflow`). The genesis byte writers
mask every value (`& 0xFF`) before narrowing casts so a truncation cannot silently fire. GPL-
compatible dependencies only. The genesis golden-vector tests prove the serialiser reproduces
Bitcoin's real mainnet/testnet/regtest genesis hashes byte-for-byte. See [BUILDING.md](BUILDING.md)
and [CI.md](CI.md).
