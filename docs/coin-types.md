# Coin types & generators

Forge has **22 generators** across **4 coin families**. The recipe field `base` selects the
generator; `algorithm` must match the base. Each generator copies its pinned upstream tree,
rewrites the chain identity, and arranges a fresh genesis (managed-mined for Bitcoin and Namecoin,
daemon compile-and-mine for every other base  -  see
[ARCHITECTURE.md](ARCHITECTURE.md#managed-mined-vs-daemon-mined-genesis)).

For the recipe schema see [RECIPE-REFERENCE.md](RECIPE-REFERENCE.md); for the build toolchains see
[BUILDING.md](BUILDING.md). Pinned tags/commits and build notes are the source of truth in
`templates/bases/manifest.json`.

---

## Families

| Family | `CoinFamily` | Generators | Project |
|--------|--------------|-----------|---------|
| Proof of Work | `Pow` | 16 | `src/Forge.Generators.Pow` |
| Masternode | `Masternode` | 2 | `src/Forge.Generators.Masternode` |
| Proof of Stake | `Pos` | 3 | `src/Forge.Generators.Pos` |
| Token / Asset | `Token` | 1 | `src/Forge.Generators.Token` |

The generator is picked by `GenerationPipeline` as the first registered `ICoinGenerator` whose
`Base == spec.Base` and whose `CanGenerate(spec)` returns true (PoW generators also check the
algorithm matches; the Masternode/PoS/Token generators match on base alone).

---

## All 22 generators

`Genesis`: **managed** = mined in C# (`GenesisMiner`, constants in `genesis.json`); **daemon** =
compile-and-mine via `GenesisH0`, constants printed by the daemon (`genesis-mining.json`).
"Status" reflects `manifest.json`: **current** = proven end-to-end in CI; **candidate** = proven
on the build box (date in the manifest).

| `base` | Family | Algorithm | Pinned tag | Genesis | Build | Status |
|--------|--------|-----------|-----------|---------|-------|--------|
| `Bitcoin` | PoW | `sha256d` | v29.1 | managed | cmake | current |
| `Litecoin` | PoW | `scrypt` | v0.21.5.5 | daemon | autotools | candidate |
| `Groestlcoin` | PoW | `groestl` | v29.0 | daemon | cmake | candidate |
| `Namecoin` | PoW | `sha256d` | nc29.1 | managed | cmake | candidate |
| `DigiByte` | PoW | `scrypt` (multi-algo) | v8.26.2 | daemon | autotools | candidate |
| `Syscoin` | Masternode | `sha256d` | v4.4.0 | daemon | autotools | candidate |
| `Vertcoin` | PoW | `verthash` | v23.2 | daemon | autotools | candidate |
| `Monacoin` | PoW | `lyra2rev2` | v25.0.1 | daemon | autotools | candidate |
| `Dogecoin` | PoW | `scrypt` | v1.14.9 | daemon | autotools (container) | candidate |
| `Ecash` | PoW | `sha256d` | v0.29.2 | daemon | cmake | candidate |
| `BitcoinGold` | PoW | `equihash` | v0.17.3 | daemon (legacy sha256d) | autotools (container) | candidate |
| `Feathercoin` | PoW | `neoscrypt` | (pinned by commit) | daemon | autotools | candidate |
| `Verge` | PoW | `scrypt` (multi-algo) | (pinned by commit) | daemon | autotools | candidate |
| `Pepecoin` | PoW | `scrypt` | v1.0.1 | daemon | autotools (container) | candidate |
| `Florincoin` | PoW | `scrypt` | (pinned by commit) | daemon | autotools (container) | candidate |
| `Komodo` | PoW | `equihash` | (pinned by commit) | daemon (preserved genesis) | autotools (container, zcutil) | candidate |
| `Myriadcoin` | PoW | `sha256d` (multi-algo) | (pinned by commit) | daemon | autotools (container) | candidate |
| `Dash` | Masternode | `x11` | v23.1.3 | daemon | autotools | current |
| `Pivx` | PoS | `quark` | v5.6.1 | daemon | autotools (container) | current |
| `Particl` | PoS | `sha256d` | v27.2.3.0 | daemon | autotools | candidate |
| `Peercoin` | PoS | `sha256d` | (pinned by commit) | daemon | autotools | candidate |
| `Ravencoin` | Token | `x16r` | v4.6.1 | daemon | autotools (container) | current |

> Several PoW bases are multi-algo (DigiByte, Verge, Myriadcoin): the `algorithm` field selects
> which PoW the **genesis** uses; the daemon self-mines with that algorithm. Komodo is rebrand-only
> at genesis  -  its pre-computed Equihash genesis is left untouched (see its note).

---

## What every generator does (the common shape)

1. Copies the base tree into `--out` (skipping `.git`).
2. Rewrites the **shared genesis-helper** literals once each: the original `pszTimestamp` ->
   `identity.pszTimestamp`, and the original genesis output pubkey -> `identity.genesisPubKeyHex`.
3. **Per network** patches `chainparams.cpp` (or `src/kernel/chainparams.cpp` on Bitcoin-v29-line
   bases): `powLimit` (from `nBits`), `pchMessageStart` (magic), `nDefaultPort`, the
   `CreateGenesisBlock(...)` call + genesis/merkle asserts, `base58Prefixes[...]`, `bech32_hrp`
   (where present), seed nodes, and any optional knobs that the family honours.
4. **Genesis:** managed-mine bases write mined constants into the asserts and `genesis.json`;
   daemon-mine bases run `GenesisH0.InjectMiningLoops` so every `assert(consensus.hashGenesisBlock
   == uint256S("0x..."))` becomes a nonce-search loop that prints a `GENESISMINE ...` line, and write
   `genesis-mining.json`.
5. **Branding:** CMake bases append `set_target_properties(... OUTPUT_NAME ...)` for each executable
   (target names stay `bitcoind`/etc. so `--target` invocations keep working) and patch the conf
   filename + data-dir names in `args.cpp`/`util`. Autotools bases rename the `bin_PROGRAMS` entries
   **and** the matching per-program automake variables (`MakefileProgramRenamer`), leaving the
   `.cpp` source filenames untouched.
6. Writes `COIN.md`.

A missing/ambiguous anchor throws `PatchAnchorException` -> returned as a `patch` diagnostic; the
tree is not emitted.

---

## Per-generator quirks

Only the notable deviations from the common shape are listed; the rest follow it.

### PoW (`src/Forge.Generators.Pow`)

- **Bitcoin** (`sha256d`, managed-mined)  -  the reference generator. Patches
  `src/kernel/chainparams.cpp`, `src/chainparamsbase.cpp` (RPC ports), `src/CMakeLists.txt`,
  `src/common/args.cpp`; economics knobs patch `src/validation.cpp` (`GetBlockSubsidy`) and
  `src/consensus/amount.h` (`MAX_MONEY`). Recomputes signet's genesis asserts (signet shares the
  genesis helper and asserts at startup, though it is unused). testnet4 is left untouched.
- **Namecoin** (`sha256d`, managed-mined)  -  `nc29.1` == Bitcoin Core 29.1, so anchors are
  near-identical to Bitcoin; adds merged-mining + `.bit` name registration on top.
- **Groestlcoin** (`groestl`)  -  CMake, v29.x line for maximum anchor parity with Bitcoin; differs
  mainly in the genesis algorithm (daemon-mined Groestl) and branding.
- **Litecoin** (`scrypt`)  -  Bitcoin Core 0.21 lineage: `src/chainparams.cpp` (not `src/kernel/`),
  autotools `Makefile.am` rename. The canonical Scrypt base; Doge/Pepe/Flo derive from it.
- **Monacoin** (`lyra2rev2`)  -  Bitcoin Core 25 lineage; close to Bitcoin anchors among autotools
  bases.
- **DigiByte** (`scrypt`, multi-algo `sha256d/scrypt/skein/qubit/odocrypt`)  -  the flagship
  multi-algo base; the `algorithm` selects which PoW the daemon grinds for genesis.
- **Dogecoin** (`scrypt`)  -  needs the ubuntu:20.04 container (boost 1.71); the self-mine re-pins
  the three difficulty-era consensus copies; AuxPoW inherited.
- **Florincoin** (`scrypt`)  -  Litecoin-derived; floData (<=1080 bytes on-chain per tx); container.
- **Vertcoin** (`verthash`)  -  genesis is never PoW-checked at startup, so a SHA-256d-style
  self-mine suffices; the daemon auto-generates `verthash.dat` (~1.28 GB) at each start (not needed
  for genesis); needs `libgmp-dev`.
- **Feathercoin** (`neoscrypt`)  -  grinds `GetPoWHash` via the inline profile; ACP advanced
  checkpointing is a distinctive feature.
- **Verge** (`scrypt`, multi-algo + Tor/I2P)  -  `GetHash()` *is* the Scrypt hash; needs
  `libseccomp-dev`/`libcap-dev`, a `src/tor` submodule init, and a `-lcap` relink.
- **Pepecoin** (`scrypt`)  -  Dogecoin-derived (AuxPoW ChainID 63); container.
- **Ecash** (`sha256d`)  -  Bitcoin ABC has its **own** chainparams layout (diverged from Core):
  dual diskMagic/netMagic, `Amount`-typed reward, split-literal asserts, cashaddr ternary,
  `util/system.cpp` branding. Highest-effort PoW generator; anchors do **not** match Bitcoin.
- **BitcoinGold** (`equihash`)  -  the genesis is a **legacy sha256d** block (Equihash activates at
  height 2001 and the genesis is never Equihash-checked), so it is a plain sha256d compile-and-mine;
  no Equihash solver needed. Container.
- **Komodo** (`equihash`)  -  **rebrand-only at genesis**: Komodo's genesis is a pre-computed Equihash
  block with a hardcoded `nSolution`; with no managed Equihash solver, the generator leaves the
  genesis (coinbase/nTime/nBits/nNonce/nSolution) **untouched** so the pinned `hashGenesisBlock`
  asserts stay valid, and rebrands only network identity + binaries. Zcash-derived, GPL-3.0; builds
  via `zcutil/build.sh`; runtime needs the Sapling params (~776 MB).

### Masternode (`src/Forge.Generators.Masternode`)

- **Dash** (`x11`, daemon-mined)  -  four network classes (`CMainParams`/`CTestNetParams`/
  `CDevNetParams`/`CRegTestParams`); the recipe's three networks map onto main/testnet/regtest and
  devnet reuses the testnet identity. No bech32 HRP. Lowers the masternode-payment start height to
  240 so a fresh chain pays masternodes quickly. **Masternode collateral (1000 DASH) is enforced
  via DIP3/ProTx (EvoDB), not a chainparams constant, so it is intentionally not patched.**
- **Syscoin** (`sha256d`, daemon-mined via GenesisH0)  -  Bitcoin Core 0.21-0.22 lineage with a
  Dash-style masternode layer; superblocks already at height 1, no masternode-start anchor needed.

### Proof of Stake (`src/Forge.Generators.Pos`)

- **PIVX** (`quark`, daemon-mined)  -  patches `src/chainparams.cpp` per network plus the Sapling
  bech32 HRP (`bech32HRPs[SAPLING_PAYMENT_ADDRESS]`, not a SegWit HRP). **PoS activation
  (`UPGRADE_POS`) is pulled to height 201 on mainnet** so a fresh chain stakes quickly. When
  `initialBlockRewardSatoshis` is set the whole `GetBlockValue` body is replaced (height-1 premine
  `60001 * COIN` preserved). `maxReorgDepth` patches `DEFAULT_MAX_REORG_DEPTH` in `consensus.h`.
  Old toolchain -> ubuntu:20.04 container; runtime needs the Sapling params (`~/.pivx-params` or the
  rebranded `~/<binaryName>-params`).
- **Particl** (`sha256d`, daemon-mined)  -  modern Bitcoin Core 26 base; blocks carry an extra
  `hashWitnessMerkleRoot` (Confidential Transactions), so the generator drops both the merkle and
  witness-merkle asserts and self-mines the sha256d genesis (height 0 is a PoW block).
- **Peercoin** (`sha256d`, daemon-mined)  -  three fixes: repoint SigNet's hard `nBits`/`powLimit` to
  easy so its self-mine terminates; drop the height-0 stake-modifier checkpoint (`kernel.cpp`) that
  would reject a new genesis; force the genesis reward to 0 (Peercoin caps the genesis coinbase  -
  `bad-cb-amount` otherwise). Hybrid PoW/PoS.

### Token / Asset (`src/Forge.Generators.Token`)

- **Ravencoin** (`x16r`, daemon-mined)  -  autotools; chain params in `src/chainparams.cpp`, no
  bech32 HRP, binaries `ravend`/`raven-cli`/`raven-tx`. **Asset activation height lowered to 10**
  (main/testnet) so assets are usable on a fresh chain. **KAWPOW/X16R ordering fix:** before the
  injected mining loop runs, the preamble forces `nKAWPOWActivationTime = 0xFFFFFFFF` so the genesis
  is mined  -  and validated  -  with X16R consistently (otherwise it would mine with KAWPOW and the
  daemon would reject its own genesis). Normalises Ravencoin's inconsistent genesis asserts (missing
  `0x`, a stray trailing space) before injection. Build with `--without-miniupnpc`; container.

---

## Algorithm catalogue

`forge algos` lists the catalogue (`AlgorithmCatalogue` in `src/Forge.Core`). It has **19 ids**:
`sha256d` (the only managed-mined algorithm, `Sha256dAlgorithm`) plus 18 compile-mined stubs
(`CompileMinedAlgorithm`, whose `Hash()` throws by design  -  these are mined by the generated
daemon):

```
sha256d  (managed)
x11  quark  x16r  scrypt  groestl  neoscrypt  lyra2rev2  verthash  equihash
skein  qubit  odocrypt  myr-groestl  argon2d  yescrypt  yespower  blake2s  x17
```

Each entry carries an `AlgoClass` (`ClassicGpu` / `CpuFriendly` / `CpuOnly` / `AsicResistant`), a
`HardwareTarget` (`Asic` / `Gpu` / `Cpu`), and the C++ PoW module the generated coin wires in
(`CMineModule`). `argon2d`/`yescrypt`/`yespower` are the CPU-friendly/CPU-only entries.
