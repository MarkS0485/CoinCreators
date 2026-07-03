# Deep validation  -  mining a few hundred blocks (the "monster build" sampling)

Genesis acceptance (the per-coin `height=0` check) only proves block 0. **Deep validation** mines a
few hundred blocks on a generated coin to exercise everything past genesis: the coin's PoW solver
producing real subsequent blocks, the block-subsidy schedule, difficulty retargeting, and reorg-free
chain progression. This is what we randomly sample after a monster build.

There are two tiers  -  pick per coin and per appetite.

## Tier 1  -  regtest deep-mine (CPU, fast, the workhorse)

Regtest uses the max-easy target (`0x207fffff`), so **every** algorithm (sha256d, scrypt, groestl,
x16r, lyra2rev2, neoscrypt, ...) finds a block in ~1 nonce. Mining 300 blocks is seconds of CPU  -  no
GPU needed. This validates block production through the daemon's own miner (`generatetoaddress`,
which solves the coin's real PoW at regtest difficulty), the subsidy, retargeting, and chain growth.

- **`_scripts/box-deepmine.sh <daemon> <cli> <regtestPubkeyPrefix> [N=300]`**  -  start one coin's
  daemon on regtest, mine N blocks to a computed burn address, assert `height==N`, report the block-1
  subsidy. Works on the lean `--disable-wallet` daemons: `generatetoaddress` is a node RPC and needs
  only a valid address string, which the script derives from the recipe's regtest pubkey prefix
  (legacy P2PKH, hash160 = zeros). Generous RPC warm-up (600 s) so slow starters (Litecoin grinds
  main+testnet genesis; Vertcoin builds `verthash.dat` ~4 min) still pass.
- **`_scripts/box-deepmine-sample.sh [K=5] [N=300]`**  -  randomly sample K of the built coins
  (`~/Build/Linux/<binaryName>/<binaryName>d`, the box-build-queue layout) and deep-mine each. Reads
  the mvp-* recipes for each coin's binary name + regtest prefix; `shuf` picks the sample.

**Monster-build flow:** run the monster build (compiles every base/variant), then
`bash _scripts/box-deepmine-sample.sh 8 300` to deep-mine a random 8 of them, 300 blocks each. Green =
the sampled coins produce real chains, not just a genesis.

### Startup self-mine gotcha (compile-and-mine coins)  -  IMPORTANT
A compile-and-mine daemon self-mines the genesis for **every** network at startup, because
`SetupServerArgs`/`SelectParams` constructs all the `CChainParams` objects  -  even when you only run
`-regtest`. Regtest's target is trivial, but **main/testnet use the recipe's real `nBits`**, so the
daemon grinds those genesis blocks before RPC comes up. For fast algorithms this is seconds; for
slow ones it can hang the start:
- **Namecoin** (managed-mine, genesis precomputed & pinned) -> instant start.
- **Litecoin** (scrypt `0x1e0ffff0`) -> ~4 min (main+testnet) before RPC.
- **Groestlcoin** (groestl `0x1e00ffff`) -> effectively never finishes; `box-deepmine.sh` reports
  `DEEPMINE_FAIL rpc-never-came-up`.

**Recommendation for the deep-mine path:** use recipes whose `main`/`testnet` `nBits` are also the
easy target (`0x207fffff`)  -  as the DigiByte sample already does  -  so every compile-and-mine daemon
starts instantly. Either keep a set of `*-deepmine.json` recipes with easy targets, or have the
monster-build step rewrite `nBits` to `0x207fffff` for the sampled coins before building. (Easy
genesis targets are a legitimate from-scratch-demo choice and don't affect post-genesis difficulty,
which retargets normally.) Managed-mine bases are unaffected.

### PoS / hybrid caveat
PoW and Masternode bases (bitcoin, litecoin, dogecoin, groestlcoin, namecoin, monacoin, digibyte,
vertcoin, feathercoin, florincoin, pepecoin, dash, syscoin, ...) mine on regtest with
`generatetoaddress` directly. The **PoS bases** (PIVX, Peercoin, Particl) only produce a few PoW
blocks before switching to staking, so a 300-block `generatetoaddress` run won't work unmodified  -
they need a regtest staking setup (premine to a wallet, mature, then `generate`/stake). Deep-mine
those with a PoS-specific path (TODO) or cap them at the PoW window.

## Tier 2  -  GPU / mainnet-difficulty sampling (RTX A6000, the stress test)

Tier 1 never exercises the **external-miner interface** (getblocktemplate / stratum) or real-difficulty
PoW. To prove a coin end-to-end as a *miner would use it*, point a real miner at the coin's daemon at a
non-trivial target. This is where the RTX A6000 earns its keep  -  scrypt/groestl/neoscrypt/etc. at
mainnet difficulty are slow on CPU but quick on the GPU.

**Setup (one-off groundwork, ready to trigger):** `_scripts/box-setup-gpu-miner.sh` installs the CUDA
toolkit (nvcc), builds **ccminer** (tpruvot) for the GPU algos and **cpuminer-opt** for the rest. Not
run as part of CI  -  trigger it before a sampling run.

**Algorithm -> miner map** (for the bases wired so far):

| Algo | Coins | Miner |
|------|-------|-------|
| sha256d | namecoin, syscoin, (bitcoin) | cpuminer-opt `-a sha256d` (or any) |
| scrypt | litecoin, dogecoin, florincoin, pepecoin, digibyte(genesis) | cpuminer-opt `-a scrypt` |
| groestl | groestlcoin | ccminer `-a groestl` |
| lyra2rev2 | monacoin | ccminer `-a lyra2v2` |
| neoscrypt | feathercoin | ccminer `-a neoscrypt` |
| x11 | dash | ccminer `-a x11` |
| x16r | ravencoin | ccminer `-a x16r` |
| verthash | vertcoin | (verthash miner; needs verthash.dat  -  niche) |

**Solo-mining wiring** (getblocktemplate against a generated daemon):
```bash
# start the coin on its own chain (regtest with a harder -genesis target, or a private mainnet)
moonlited -rpcuser=u -rpcpass=p -rpcport=9332 -server -daemon
cpuminer -a scrypt -o http://127.0.0.1:9332 -O u:p --coinbase-addr <ADDR> --no-getwork  # solo GBT
# or, GPU:
ccminer -a groestl -o http://127.0.0.1:9645 -O u:p --coinbase-addr <ADDR> --no-stratum
```
For a real-difficulty sample, run the coin on a network whose target isn't trivial (mainnet params, or
a regtest patched to a harder `powLimit`), let the miner solve a few hundred blocks, and confirm the
daemon accepts them (`getblockcount`, no `high-hash`/reject). Sample a random handful of coins (one per
algo family is plenty) rather than all of them.

## What "green" means here
- Tier 1: every sampled coin reaches `height=N` with no rejects  -  the chain grows under its own PoW.
- Tier 2: the external miner's solved blocks are accepted by the daemon  -  the getblocktemplate/PoW
  path works as a third-party miner would drive it.

Caveats are logged, never hidden: if a coin is capped (PoS window) or skipped (no miner for its algo),
the sample output says so.
