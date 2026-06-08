# CoinCreators — a from-scratch coin foundry

> **Status: groundwork / plan only.** Nothing here is built or registered yet. This is the
> resume point — pick up from §1 when ready. Mirror of `~/.claude/plans/toasty-seeking-gizmo.md`.

## Context

Mark wants a new side project, **CoinCreators**: a standalone cryptocurrency **coin
producer** that mints brand-new coins *from scratch*. Working dir is the existing (empty)
`D:\claude\CoinCreators`.

The framing is an **inversion** of JACK. JACK (`Jack.Core` + the four apps) is
*daemon-agnostic* — it talks to already-running bitcoind-family daemons over RPC via
`CoinProfile`/`CoinProfiles` (Bitcoin, Litecoin, Dash, Dogecoin, MonetaryUnit, PIVX,
Ravencoin, Elements). It **consumes** coins. CoinCreators **produces** them: it emits the
actual coin daemon source so that a coin "of each type JACK supports" can be brought into
existence. **CoinCreators has NO dependency on Jack.Core or any JACK library** — the only
relationship is conceptual (same coin *families*).

This also re-homes **"Stage Z"** — the four contract/token modules previously planned
*inside* JACK's `Jack.Contracts` app (design in `C:\Users\shir1\.claude\plans\foamy-drifting-sunset.md`;
the `ContractCreator` app is currently a bare MVC scaffold, no code). Per Mark's decision
those modules **move into CoinCreators** as standalone generators (NO Jack.Core), and
`Jack.Contracts`'s scope shrinks accordingly.

## Decisions locked (from Mark)

- **Output depth:** full forkable **C++ daemon source** — fork a base chain, set genesis +
  consensus params, wire the chosen algo, **mine the genesis block**, emit a buildable tree.
- **Standalone:** no Jack.Core / no JACK package reference anywhere.
- **Stack:** **.NET 10 / C#** generator + CLI/UI (required to absorb the .NET-based Stage Z;
  matches estate strict-build discipline). Generated *coins* are C++; the generator
  templates/emits that C++.
- **Org / repo:** under the **existing** `JACK-Just-Another-Crypto-Kit` org (confirmed via
  `gh`; the 5 Jack repos live there and are **private**). CoinCreators is **part of the JACK
  work, on the periphery** — registered under `work: jack`, not a new top-level work.
- **Contracts:** **move Stage Z into CoinCreators** as generator modules.
- **Physical path:** `D:\claude\CoinCreators` (top-level, confirmed empty), **mono-repo**.

## 1. Helper / registry wiring (do first on resume)

Register as one `code` node on the periphery of the JACK work, install the no-attribution
hook, link it, re-render. Helper: `python D:\claude\claude_helpers\claude_projects.py …`

1. Add a `foundry` group label to the JACK work in `_claude\projects.json`
   (`groupLabels.jack.foundry = "Coin foundry"`) — hand-edit (no CLI for group labels).
2. Add the node:
   ```
   add coincreators --name "CoinCreators" --type code --work jack --group foundry \
     --path CoinCreators \
     --remote git@github.com:JACK-Just-Another-Crypto-Kit/CoinCreators.git \
     --description "From-scratch coin foundry: generates full forkable C++ daemon source for PoW / PoS / Masternode / token / contract coins. Multi-algo incl. CPU-only. Standalone — no Jack.Core."
   ```
   Then set `visibility: private`, `branch: master` on the node (match the Jack repos).
3. Add the conceptual edge type `produces-coins-for` to `projects.json.edgeTypes`, then:
   `link coincreators jack --type produces-coins-for --note "inversion of JACK: produces the coin families Jack consumes; no code dependency"`
4. Note the Stage Z move on the contracts node:
   `note jack-contracts "Stage Z contract/token generation re-homed into CoinCreators (foundry). This app's scope reduces."`
5. Create the local repo, then `hooks coincreators` (install commit-msg no-attribution hook).
6. `render` to regenerate `_claude\REGISTRY.md`; create the GitHub repo with `gh repo create
   JACK-Just-Another-Crypto-Kit/CoinCreators --private` when first pushing.
7. Author commits as `MarkS0485 <MarkS0485@users.noreply.github.com>`, Conventional Commits.

## 2. Solution layout — one mono-repo (`D:\claude\CoinCreators`)

Copy `Directory.Build.props` + `.editorconfig` verbatim from
`D:\claude\CryptoCurrency\ContractCreator\` (already encodes net10.0, Nullable, Deterministic,
CPM, `TreatWarningsAsErrors`, analyzers `latest-all`, **`CheckForOverflowUnderflow`**,
`NuGetAudit`), changing only Product/Company/Authors/Copyright. Root `Directory.Packages.props`
for Central Package Management. `src/` + `tests/` two-folder layout, one `CoinCreators.sln`.

`.NET deps (all MIT/permissive, GPL-compatible):` Scriban, YamlDotNet, NBitcoin, Nethereum,
PdfSharpCore/MigraDocCore, Otp.NET. Vendored C++ base trees are all MIT.

```
src\
  CoinCreators.Core\                  CoinSpec recipe model, ICoinGenerator/IContractGenerator,
                                      GenerationPipeline, validators, DI, diagnostics. No ext deps.
  CoinCreators.Algorithms\            IHashAlgorithm, AlgoDescriptor, algo catalogue + plugin loader.
  CoinCreators.Genesis\               Genesis coinbase/header build + nonce mining (managed + native bridge).
  CoinCreators.Templates\             Scriban host + patch-set engine + base-tree manifest/vendoring.
  CoinCreators.Generators.Pow\        Bitcoin/Litecoin-family PoW generator.
  CoinCreators.Generators.Masternode\ Dash-family PoW+masternode generator.
  CoinCreators.Generators.Pos\        PIVX-family PoS / PoS+masternode generator.
  CoinCreators.Generators.Token\      Ravencoin asset-layer / Elements confidential-assets generator.
  CoinCreators.Contracts.Evm\         Stage Z #1: Solidity studio (Nethereum).
  CoinCreators.Contracts.Service\     Stage Z #2: legal/service doc -> PDF (PdfSharpCore).
  CoinCreators.Contracts.NativeAsset\ Stage Z #3: issue/reissue/transfer on RVN/Elements via RPC.
  CoinCreators.Contracts.Script\      Stage Z #4: NBitcoin multisig/timelock/escrow/PSBT.
  CoinCreators.Cli\                   `coincreators` dotnet tool (recipe -> generate).
  CoinCreators.App\                   Desktop UI (Blazor Hybrid; recipe forms over the pipeline).
templates\                            content tree (NOT a csproj)
  bases\        bitcoin\ litecoin\ dash\ pivx\ ravencoin\ elements\  (pinned submodules + manifest.json + sha256)
  coin\         Scriban .sbn templates + patch sets per family
  contracts\    Solidity + legal-doc templates
tests\          Core / Genesis (golden vectors) / Algorithms (known-answer) / Generators / Contracts / Cli
NOTICE / THIRD-PARTY-LICENSES.md      vendored base-tree license attributions
```

## 3. Core abstractions

- **`CoinSpec`** (immutable record, loaded from YAML/JSON, validated) — the single source of
  truth. Sections: Identity (name/ticker/desc/authors), Family (`Pow|Masternode|Pos|Token`) +
  BaseChain, Algorithm (AlgoId + params), Supply (max/premine/decimals), Reward
  (initial/halving interval), Block (target spacing, retarget algo `Bitcoin|DGW|LWMA|KGW`,
  PowLimit, max size), Genesis (timestamp, pszTimestamp coinbase msg, reward, + mined
  nonce/merkle/hash), Network (4-byte magic, P2P/RPC ports, seeds/dns-seeds), Address (base58
  pubkey/script/secret version bytes, ext prefixes, bech32 HRP), plus nullable family
  sub-records: Masternode (collateral, activation, Sentinel), Staking (min stake age, modifier
  interval, PoS start height), Token (asset activation, burn addresses, reissuable default).
  Family validators make e.g. a PoS spec without Staking a hard error.
- **`ICoinGenerator`** — `CoinFamily Family; bool CanGenerate(spec); Task<GenerationResult>
  GenerateAsync(spec, ctx, ct)`. `IGenerationContext` carries `IFileSink` (abstracts disk so
  tests assert in-memory), resolved `IHashAlgorithm`, `GenesisMiner`, `ITemplateRenderer`,
  `IDiagnosticsSink`. `GenerationResult` = success + output root + GenesisConstants + files +
  diagnostics.
- **`IContractGenerator`** — sibling contract for Stage Z modules (different output shape:
  Solidity/PDF/PSBT, not a daemon tree). Shares context/validation/diagnostics; both register
  in the same DI catalogue, dispatched by the same CLI router. Do **not** force contracts
  through `ICoinGenerator`.
- **`IHashAlgorithm`** — `Id; byte[] Hash(ReadOnlySpan<byte> header); AlgoDescriptor Descriptor`.
  `AlgoDescriptor` = id, name, `AlgoClass {ClassicGpu, CpuFriendly, CpuOnly, AsicResistant}`,
  `HardwareTarget {Asic, Gpu, Cpu}`, `CMineModule` (which C++ pow module the patch set wires),
  miner notes, required native deps.
- **Template engine = Scriban** (MIT, sandboxed, survives inside C++). Two kinds: (1) whole-file
  `.sbn` for files we author fully (`chainparams.cpp`, seeds, Dockerfile, CI, README); (2)
  **patch sets** = declarative anchored replacements applied to large vendored base files
  (forward-portable). **Base trees vendored as pinned git submodules** (bitcoin v27.x, litecoin
  v0.21.x, dash v21.x, pivx v5.x, ravencoin v4.x, elements v23.x) + `manifest.json` (repo +
  commit + sha256, verified at generate time) — avoids committing hundreds of MB.

## 4. Generation pipeline

`recipe.yaml → bind to CoinSpec → validate (supply math, port ranges, prefix collisions,
algo↔family compatibility) → resolve generator+algo+base (verify sha256) → materialise base
tree → MINE GENESIS → render whole-file templates → apply patch sets (magic, ports, prefixes,
bech32 HRP, reward/halving, MN/staking params, seeds) → emit build scaffolding (CMake/autotools
passthrough, Dockerfile, CI, README) → (optional) build/verify in WSL/Docker → GenerationResult`.

**Genesis mining (highest-risk path):** build coinbase tx (scriptSig = bits + 4 + ascii
pszTimestamp; output = genesis reward to a configurable pubkey), merkle root = SHA256d of the
single coinbase (SHA256d even for Scrypt/X16R coins), 80-byte header, search nonce 0..2³² for
`algo.Hash(header) ≤ target`, bump time/extranonce on exhaustion. Run `sha256d`/`scrypt`
**managed**; for exotic/CPU-only algos (X16R, RandomX, Yespower, Ghostrider, CryptoNight)
**P/Invoke the same reference C/C++ lib the generated coin ships** — guarantees the genesis
hash equals what the daemon computes (the single most important correctness property). Keep
genesis difficulty low (high PowLimit).

## 5. Algorithm catalogue & CPU-only

Plugin model: each algo is an `IHashAlgorithm` in `CoinCreators.Algorithms`, plus out-of-tree
discovery (scan `algos/` for `[AlgorithmPlugin]` assemblies in an `AssemblyLoadContext`).
`RequireCpuOnly=true` in a recipe makes validation reject any algo not `CpuOnly`/`AsicResistant`.
CPU-only is the algo's *design* property — we **flag and select**, the daemon doesn't enforce it
at consensus. Initial set (all permissive reference impls):

`sha256d` (managed), `scrypt`, `x11`, `x16r`/`x16rv2`, `quark`, `neoscrypt`, **`randomx`
(CpuOnly)**, **`yespower`/`yescryptr16/32` (CpuOnly)**, `argon2d`, **`ghostrider` (CpuOnly)**,
**`cryptonight*` (CpuOnly)**.

## 6. Coin-type / family matrix

| Type | Base (tag) | Generator | Key differing params |
|---|---|---|---|
| **PoW** | Bitcoin / Litecoin | `Generators.Pow` | algo, magic, ports, prefixes, bech32 HRP, reward+halving, retarget, premine |
| **PoW+MN** | Dash v21 | `Generators.Masternode` | + collateral, MN activation, Sentinel, InstantSend/ChainLocks, budget |
| **PoS / PoS+MN** | PIVX v5 | `Generators.Pos` | staking (min stake age, modifier interval, PoS start), optional MN tier |
| **Token (asset)** | Ravencoin v4 | `Generators.Token` | asset activation height, burn addresses, reissuable, + base PoW |
| **Token (confidential)** | Elements v23 | `Generators.Token` | confidential assets, federation/signed blocks |
| **Contract** | n/a (EVM) | `Contracts.Evm` | targets existing EVM chains — authors+deploys, not a new L1 |

A bespoke EVM L1 is out of scope; "contract support" = authoring/deploying contracts (EVM) +
native asset/script artifacts on the asset chains we already fork.

## 7. The four contract modules (Stage Z, standalone — no Jack.Core)

1. **EVM studio** (`Contracts.Evm`): Solidity templates (ERC-20/721, vesting, multisig, escrow)
   → param form → render → compile (solc) → deploy via **Nethereum**; optional TOTP gate (Otp.NET).
2. **Service contracts** (`Contracts.Service`): parameterised agreements → HTML → **PDF
   (PdfSharpCore/MigraDocCore)** → e-sign = SHA-256 over canonical PDF + timestamp. No chain dep.
3. **Native asset creator** (`Contracts.NativeAsset`): issue/reissue/transfer on Ravencoin/
   Elements via RPC.
4. **Script/tx builder** (`Contracts.Script`): **NBitcoin** P2SH/P2WSH multisig, CLTV/CSV
   timelocks, 2-of-3 escrow, PSBT.

## 8. CLI & UI

- **CLI first** — `CoinCreators.Cli` as a `dotnet tool`: `coincreators new --recipe my.yaml
  --out ./MyCoin`, `algos`, `validate`, `contract evm --recipe erc20.yaml`. Canonical entry to
  the pipeline; scriptable + testable.
- **Then UI** — **Blazor Hybrid** (BlazorWebView in WPF/MAUI): form-heavy recipe entry with
  conditional per-family sections + live validation, calling the same `GenerationPipeline`.

## 9. Phasing (build order)

- **Phase 0 — Skeleton:** sln, copied build props + CPM, Core abstractions (`CoinSpec`,
  `ICoinGenerator`, pipeline shell), CLI skeleton, test projects + registry wiring (§1).
- **Phase 1 — MVP vertical slice:** *one PoW coin, `sha256d`, Bitcoin base, end-to-end to a
  compiling tree.* `GenesisMiner` + **golden-vector test reproducing Bitcoin's real genesis
  hash**; vendor Bitcoin base; `Generators.Pow` chainparams + patch set; CLI `new` produces a
  tree; verify it compiles in WSL/Docker. Proves the whole concept.
- **Phase 2 — Fan out PoW:** Scrypt + Litecoin base; X16R native shim; algo plugin loader;
  `RequireCpuOnly`.
- **Phase 3 — Families:** Masternode (Dash) → PoS (PIVX) → Token (Ravencoin → Elements), each
  with golden genesis vectors.
- **Phase 4 — CPU-only algos:** RandomX, Yespower, Ghostrider, CryptoNight via native shims.
- **Phase 5 — Contracts:** Script (NBitcoin, easiest) → EVM (Nethereum) → NativeAsset (RPC) →
  Service (PDF).
- **Phase 6 — UI:** Blazor Hybrid forms over the pipeline.

## 10. Risks / unknowns

1. **Genesis-mining correctness (highest).** Hash must be byte-identical to the generated
   daemon's. Mitigation: golden vectors vs real chains; share the *same* native algo lib between
   miner and coin — never reimplement exotic algos in C#.
2. **Base-tree size/licensing.** Full Core trees are hundreds of MB and must stay license-clean.
   Mitigation: pinned submodules + sha256 manifest (don't commit trees); document every license
   in `NOTICE`; all targeted bases are MIT.
3. **Native algo libs on Windows.** Some reference impls assume Linux/GCC. Mitigation: pre-build
   per-algo DLLs via a CI matrix; C# only hosts.
4. **Compile-verify is a Linux job.** Bitcoin-family daemons canonically build on Linux/Docker,
   not native Windows. Mitigation: the optional verify step runs in **WSL2/Docker ubuntu**;
   Windows is the *generation* host. MVP does not promise native-Windows coin builds.
5. **Patch-set drift / prefix collisions.** Pin base tags; treat a missed patch anchor as a hard
   error; validator rejects colliding address prefixes / duplicate bech32 HRP.

## Verification

- **Unit:** `CoinCreators.Algorithms.Tests` known-answer vectors per algo; `CoinCreators.Core.Tests`
  CoinSpec validation (bad supply, port/prefix collisions, family-mismatch rejected).
- **Genesis golden vectors (decisive):** `CoinCreators.Genesis.Tests` re-mines the *real*
  Bitcoin/Litecoin/Dash/PIVX genesis from their actual params and asserts byte-equal hashes — if
  it reproduces real chains, the miner is proven.
- **Generator shape:** `CoinCreators.Generators.Tests` render against an in-memory `IFileSink`
  and assert expected files + injected params (magic bytes, ports, prefixes, genesis constants).
- **End-to-end MVP:** `coincreators new --recipe samples/mvp-pow.yaml --out ./out`, then build the
  emitted tree in a Docker ubuntu builder; daemon starts and accepts its own genesis.
- **Contracts:** `Contracts.Script` PSBT round-trips; `Contracts.Evm` compiles + deploys a
  template to a local EVM devnet (e.g. Anvil); `Contracts.Service` produces a hash-stamped PDF.
- All builds are clean under the estate's `TreatWarningsAsErrors` discipline.
