# Base roadmap  -  toward 10+ offered bases

Status of every base the foundry knows about, and the exact steps to take each **candidate**
from "scaffolded" to "buildable". The source of truth for clone coordinates is
[`templates/bases/manifest.json`](../../templates/bases/manifest.json); this doc carries the
per-base *plan* and the box procedure.

## What "wiring a base" actually means

A working base needs all of:

1. **`BaseChain` enum value**  -  `src/Forge.Core/Enums.cs`.  done for all candidates.
2. **Algorithm registered**  -  `src/Forge.Core/AlgorithmCatalogue.cs` as a `CompileMinedAlgorithm`
   stub (daemon self-mines genesis).  done for all candidate algorithms.
3. **Clone entry**  -  `templates/bases/manifest.json` (repo, tag, build system).  done.
4. **A generator** implementing `ICoinGenerator` with that `Base`  -  **the box-gated part.** Each
   generator patches that coin's *specific* `chainparams.cpp` by exact string match (magic bytes,
   genesis call, original genesis/merkle hashes, checkpoint block, base58 prefixes, bech32 HRP,
   binary names). Those anchors differ per coin and must be read out of the real source tree.
5. **Registration in `src/Forge.Cli/Program.cs`**  -  add the generator to the `generators[]` array.
6. **A `case` arm in `_scripts/box-build-queue.sh`**  -  map the base to its `~/base-<name>` tree and
   build method (cmake-native / autotools-native / container-ubuntu2004).
7. **A sample recipe** in `samples/` and (optionally) variant recipes via `_scripts/gen-variant-recipes.py`.
8. **Compile + regtest**  -  the daemon must build and accept its freshly self-mined genesis on regtest.

Steps 1-3 are source-independent and are **done now**. Steps 4-8 need the coin's source tree and a
C++ toolchain, so they run on the 58 GB build box.

## The box procedure (per candidate)

```bash
# 0. one-off: clone every candidate base tree at its pinned tag
bash _scripts/box-clone-bases.sh                 # writes ~/base-<name> for each

# 1. pin the commit + confirm the tag actually exists (manifest has tagVerify:true where unsure)
git ls-remote --tags <repo>                       # resolve the real tag if tagVerify
git -C ~/base-<name> rev-parse HEAD               # -> paste into manifest "commit"

# 2. extract the anchors the generator must match
sed -n '/class CMainParams/,/CreateGenesisBlock/p' ~/base-<name>/src/kernel/chainparams.cpp
#   (older forks: src/chainparams.cpp). Note: magic bytes, nDefaultPort, genesis call literal,
#   hashGenesisBlock assert, hashMerkleRoot assert, base58 prefixes, bech32_hrp, checkpointData.

# 3. write src/Forge.Generators.<Family>/<Coin><Family>Generator.cs from those anchors
#    (copy the closest existing generator  -  see "generator reuse" below)

# 4. register it in Program.cs and add the box-build-queue.sh case arm

# 5. generate + compile + regtest one sample recipe
dotnet run --project src/Forge.Cli -- new --recipe samples/<coin>.json \
  --base ~/base-<name> --out ~/out/<coin>
#    then cmake/autotools build per buildMethod, run -regtest, confirm "new best=... height=0"
```

## Generator reuse map

Most candidates are close cousins of an existing generator  -  start by copying it, then swap anchors:

| Existing generator | Reuse for |
|---|---|
| `BitcoinPowGenerator` (cmake, src/kernel/chainparams.cpp, managed-mine sha256d) | **Groestlcoin**, **Namecoin** (both Core 29+ cmake) |
| `BitcoinPowGenerator` pattern but autotools + src/chainparams.cpp | **Litecoin**, **Dogecoin**, **Pepecoin** (<-Doge), **Florincoin** (<-LTC), **DigiByte**, **Vertcoin**, **Monacoin**, **Feathercoin**, **Verge**, **Myriadcoin**, **Bitcoin Gold** |
| `DashMasternodeGenerator` | **Syscoin** |
| `PivxPosGenerator` | **Particl**, **Peercoin** |
| new, diverged | **eCash** (ABC layout), **Komodo** (Zcash layout) |

## Per-tier status

### Tier A  -  near-free (Core >=29 cmake, the Bitcoin generator path)
- [x] **groestlcoin**  -  `groestl`, `v29.0`. DONE: `GroestlcoinPowGenerator` (compile-and-mine; injects a Groestl self-mining loop into the v29 cmake `chainparams.cpp`). Compiles + daemon self-mined genesis, regtest accepted (height=0) on box 2026-06-09.
- [x] **namecoin**  -  `sha256d` + merged-mining + `.bit` names, `nc29.1`. DONE: `NamecoinPowGenerator` (managed-mine; standardises Namecoin's non-canonical main coinbase). Compiles + regtest genesis accepted (height=0) on box 2026-06-09. Name layer + AuxPoW inherited for free.

### Tier B  -  modern, well-maintained
- [x] **digibyte**  -  `scrypt` (multi-algo flagship), Core 26 autotools. DONE: `DigiBytePowGenerator` (compile-and-mine; genesis PoW is `GetPoWAlgoHash(consensus)` which dispatches to scrypt for `nVersion=1`, so the self-mine grinds that, then pins `hashGenesisBlock = GetHash()`). Compiles native (moondigid) + regtest genesis accepted (height=0) on box 2026-06-09.
- [x] **syscoin**  -  `sha256d` masternode + EVM + PoDA; model on Dash. DONE: `SyscoinMasternodeGenerator` (compile-and-mine sha256d via GenesisH0; superblocks at height 1, no masternode-start anchor needed). Compiles native (moonsysd) + regtest genesis accepted (height=0) on box 2026-06-09. EVM/PoDA inherited.
- [x] **particl**  -  `sha256d` PoS + RingCT privacy, Core 26. DONE: `ParticlPosGenerator` (compile-and-mine sha256d; genesis is a PoW block so no PoS handling needed for genesis; Particl blocks carry an extra `hashWitnessMerkleRoot`  -  both merkle asserts dropped). Compiles native (moonpartd) + regtest genesis accepted (height=0) on box 2026-06-10. RingCT/CT inherited.
- [x] **litecoin**  -  `scrypt` + MWEB; Core 0.21 autotools, `src/chainparams.cpp`. DONE: `LitecoinPowGenerator` (compile-and-mine; the self-mine loop grinds the **scrypt `GetPoWHash()`**, not the SHA-256d header hash, then pins `hashGenesisBlock = GetHash()`). Compiles native (needs `libfmt-dev`) + regtest genesis accepted (height=0) on box 2026-06-09. MWEB inherited.
- [x] **vertcoin**  -  `verthash`, Core 23. DONE: `VertcoinPowGenerator` (compile-and-mine; genesis is never PoW-checked at startup, so it grinds **SHA-256d** `GetHash()` like Monacoin  -  neither Verthash nor legacy scrypt-N is touched). Compiles native (moonvertd, needs `libgmp-dev`) + regtest genesis accepted (height=0) on box 2026-06-09. Daemon auto-makes verthash.dat (~1.28GB) at startup but it's not needed for genesis.
- [x] **monacoin**  -  `lyra2rev2`, Core 25 (autotools). DONE: `MonacoinPowGenerator` (compile-and-mine; SHA-256d self-mine loop into `kernel/chainparams.cpp`, autotools branding). Compiles + regtest genesis accepted (height=0) on box 2026-06-09. Genesis path never PoW-checks, so no lyra2rev2 preamble needed.

### Tier C  -  older/niche base, distinctive feature
- [x] **dogecoin**  -  `scrypt` + AuxPoW. DONE: `DogecoinPowGenerator` (compile-and-mine; scrypt `GetPoWHash` grind, re-pins the 3 difficulty-era consensus copies). Builds in **ubuntu:20.04 container** (1.14 needs boost 1.71) + regtest genesis accepted in-container (height=0) on box 2026-06-09. AuxPoW inherited. Parent of pepecoin.
- [x] **ecash**  -  `sha256d` + Avalanche. DONE: `EcashPowGenerator` (compile-and-mine sha256d; genesis not PoW-checked at startup). Handles Bitcoin ABC's divergences: dual `diskMagic`/`netMagic` arrays, strongly-typed `Amount` reward, line-wrapped split-literal `uint256S` asserts, cashaddr ternary, branding in `util/system.cpp`. Compiles native (mooncashd, cmake/ninja; needs libjemalloc + boost/event) + regtest genesis accepted (height=0) on box 2026-06-10. Avalanche inherited.
- [x] **bitcoingold**  -  `equihash` (144,5). DONE: `BitcoinGoldPowGenerator`. Key finding: BTG's **genesis is a legacy sha256d block** (`GetHash()` drops the equihash fields below `BTGHeight`; equihash activates at height 2001; genesis never equihash-checked), so it's a plain sha256d self-mine (uint256 nonce ground against `GetHash(consensus)`)  -  **no equihash solver needed**. Builds in ubuntu:20.04 container (moongoldd; needs `libb2-dev`) + regtest genesis accepted (height=0) on box 2026-06-10.
- [x] **feathercoin**  -  `neoscrypt` + ACP. DONE: `FeathercoinPowGenerator` (compile-and-mine; grinds the **NeoScrypt** `GetPoWHash(profile)`  -  Feathercoin DOES PoW-check its genesis  -  calling it directly with the profile inline to avoid the `libbitcoin_server` link dep). Compiles native (moonfeatherd) + regtest genesis accepted (height=0) on box 2026-06-09.
- [x] **verge**  -  multi-algo + Tor/I2P/Wraith. DONE: `VergePowGenerator` (compile-and-mine; grinds `GetPoWHash(ALGO_SCRYPT)`  -  Verge's `GetHash()` IS the scrypt hash, with a memo-cache cleared via `genesis.hash.SetNull()`; no genesis output pubkey  -  coinbase is `vout[0].SetEmpty()`). Compiles native (moonverged; needs `libseccomp-dev`/`libcap-dev`, `src/tor` submodule init, `-lcap` relink) + regtest genesis accepted (height=0) on box 2026-06-10.
- [x] **pepecoin**  -  `scrypt` + AuxPoW. DONE: `PepecoinPowGenerator` (Dogecoin/Luckycoin-derived; scrypt `GetPoWHash` grind, multi-era consensus, removes the height-0 checkpoint). Builds in **ubuntu:20.04 container** + regtest genesis accepted in-container (height=0) on box 2026-06-09. AuxPoW (ChainID 63) inherited.
- [x] **peercoin**  -  `sha256d` first-PoS hybrid. DONE: `PeercoinPosGenerator` (compile-and-mine sha256d; genesis is a PoW block). Three Peercoin-specific fixes: SigNet's hard nBits/powLimit -> easy (else its self-mine spins forever); drop the height-0 stake-modifier checkpoint in kernel.cpp (else genesis rejected); force genesis reward to 0 (else `bad-cb-amount`). Compiles native (moonpeerd) + regtest genesis accepted (height=0) and 20 further blocks mined on box 2026-06-10.
- [x] **florincoin**  -  `scrypt` + floData. DONE: `FlorincoinPowGenerator` (Litecoin-derived; scrypt `GetPoWHash` grind; `flod` binaries; 100.COIN reward; quoted includes; no bech32). Builds in **ubuntu:20.04 container** (2018-era code won't build on gcc-13) + regtest genesis accepted (height=0) on box 2026-06-09. floData inherited.
- [x] **komodo**  -  `equihash` + dPoW + assetchains; **Zcash-derived**, GPL, container. DONE: `KomodoPowGenerator` (rebrand-only  -  Komodo's pre-computed Equihash genesis with its hardcoded `nSolution` is preserved since there's no managed Equihash solver; only network identity + binaries rebranded; also fixes `Makefile.ktest.include` refs after the daemon rename). Builds in ubuntu:20.04 container via `zcutil/build.sh` (moonmodod, 412MB; runtime needs the ~776MB Sapling params) + regtest accepts the preserved genesis (height=0, `029f11d8...`) on box 2026-06-10.
- [x] **myriadcoin**  -  five-algo multi-algo; ~Core 0.17, container. DONE: `MyriadcoinPowGenerator` (compile-and-mine; the algo is in `nVersion & (7<<9)`, genesis `nVersion=2` -> `ALGO_SHA256D` where `GetPoWHash()==GetHash()`; grinds that, preserves nVersion, repoints per-network powLimit). Builds in **ubuntu:20.04 container** (moonmyriadd) + regtest genesis accepted (height=0) on box 2026-06-10.

## Notes & caveats

- **Effort cliff at Bitcoin Core 29:** >=29 = CMake (Bitcoin path); <=28 = autotools (Dash/PIVX/Raven
  path). Both pipelines are already proven in `box-build-queue.sh`.
- **Genesis:** every candidate is `compile-and-mine` (daemon self-mines) except possibly Namecoin
  (sha256d -> may be managed-mineable like Bitcoin; confirm on box).
- **Multi-algo coins** (DigiByte, Verge, Myriadcoin) launch with one genesis algorithm; the recipe's
  `algorithm` field picks it. The other algorithms activate by chainparams height and don't affect
  genesis generation.
- **Licensing:** all MIT except **Komodo** (GPL-3.0)  -  fine to generate from, but flag it in
  generated `COIN.md`.
- **`tagVerify: true`** in the manifest means the tag string is best-known, not yet confirmed against
  the remote  -  run `git ls-remote --tags` first on the box.
