#!/usr/bin/env python3
"""Generate the full variant-recipe matrix for the build queue.

Each recipe is one buildable variant: a (base x feature) combination using only the
knobs that base actually supports (per the capability matrix in docs/RECIPE-REFERENCE.md).
Every recipe gets a unique chain identity (magic bytes, ports, binary name, coinbase
message) so the whole set can be built  -  and run on regtest  -  side by side.

Output: recipes/<stem>-<NN>-<slug>.json  plus recipes/MANIFEST.md

Re-run any time:  python _scripts/gen-variant-recipes.py
"""
import copy
import json
import os

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
OUT = os.path.join(ROOT, "recipes")

# Shared, proven genesis output pubkey (uncompressed, unspendable  -  shape-checked only).
PUBKEY = ("04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb6"
          "49f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f")

# ---- per-base proven templates (taken verbatim from the four samples/ recipes) ----
# nets: (nTime, nBits, pubkeyPrefix, scriptPrefix, secretPrefix, bech32Hrp)
BASES = {
    "Bitcoin": {
        "stem": "moonpow", "label": "MoonPoW", "tk": "MP",
        "baseVersion": "v29.1", "algorithm": "sha256d",
        "genesisReward": 5000000000,
        "nets": {
            "main":    (1733904000, "0x1e0ffff0", 50,  5,   178, "moon"),
            "testnet": (1733904000, "0x1e0ffff0", 111, 196, 239, "tmoon"),
            "regtest": (1733904000, "0x207fffff", 111, 196, 239, "rmoon"),
        },
    },
    "Dash": {
        "stem": "moonmn", "label": "MoonMN", "tk": "MM",
        "baseVersion": "v23.1.3", "algorithm": "x11",
        "genesisReward": 5000000000,
        "nets": {
            "main":    (1733904000, "0x1e0ffff0", 76,  16, 204, ""),
            "testnet": (1733904000, "0x1e0ffff0", 140, 19, 239, ""),
            "regtest": (1733904000, "0x207fffff", 140, 19, 239, ""),
        },
    },
    "Pivx": {
        "stem": "moonpos", "label": "MoonPoS", "tk": "MS",
        "baseVersion": "v5.6.1", "algorithm": "quark",
        "genesisReward": 25000000000,
        "nets": {
            "main":    (1733904000, "0x1e0ffff0", 51,  16, 213, "ms"),
            "testnet": (1733904000, "0x1e0ffff0", 140, 20, 239, "mstestsapling"),
            "regtest": (1733904000, "0x207fffff", 140, 20, 239, "mstestsapling"),
        },
    },
    "Ravencoin": {
        "stem": "moontok", "label": "MoonTok", "tk": "MT",
        "baseVersion": "v4.6.1", "algorithm": "x16r",
        "genesisReward": 500000000000,
        "nets": {
            "main":    (1514999494, "0x1e00ffff", 50,  5,   178, "moon"),
            "testnet": (1537466400, "0x1e00ffff", 111, 196, 239, "tmoon"),
            "regtest": (1524179366, "0x207fffff", 111, 196, 239, "rmoon"),
        },
    },
}

# ---- capability matrix: which knobs each base actually applies ----
SUP = {
    "Bitcoin":   {"spacing", "halving", "initreward", "maxmoney", "timespan", "allowmin", "noretarget", "static"},
    "Dash":      {"spacing", "halving", "timespan", "allowmin", "noretarget", "static"},
    "Pivx":      {"spacing", "initreward", "maxmoney", "allowmin", "noretarget", "static", "maxreorg"},
    "Ravencoin": {"spacing", "halving", "initreward", "timespan", "allowmin", "noretarget", "static"},
}

# knob -> (recipe-block, field, value) sane, build-safe values
ECON = {
    "spacing":    ("economics", "blockTargetSpacingSeconds", None),   # value supplied per-variant
    "halving":    ("economics", "subsidyHalvingIntervalBlocks", None),
    "initreward": ("economics", "initialBlockRewardSatoshis", None),
    "maxmoney":   ("economics", "maxMoneySatoshis", 2100000000000000),
}
DIFF = {
    "timespan":   ("difficulty", "powTargetTimespanSeconds", 86400),
    "allowmin":   ("difficulty", "allowMinDifficultyBlocks", True),
    "noretarget": ("difficulty", "noRetargeting", True),
}

def econ_block(base, **vals):
    blk = {}
    if "spacing" in SUP[base] and "spacing" in vals:
        blk["blockTargetSpacingSeconds"] = vals["spacing"]
    if "halving" in SUP[base] and "halving" in vals:
        blk["subsidyHalvingIntervalBlocks"] = vals["halving"]
    if "initreward" in SUP[base] and "initreward" in vals:
        blk["initialBlockRewardSatoshis"] = vals["initreward"]
    if "maxmoney" in SUP[base] and "maxmoney" in vals:
        blk["maxMoneySatoshis"] = vals["maxmoney"]
    return blk

def diff_block(base, **vals):
    blk = {}
    if "timespan" in SUP[base] and "timespan" in vals:
        blk["powTargetTimespanSeconds"] = vals["timespan"]
    if "allowmin" in SUP[base] and "allowmin" in vals:
        blk["allowMinDifficultyBlocks"] = vals["allowmin"]
    if "noretarget" in SUP[base] and "noretarget" in vals:
        blk["noRetargeting"] = vals["noretarget"]
    return blk

# ---- variant catalogue: (slug, required-knob, builder(base) -> optional blocks dict) ----
# A variant applies to a base only if `req` is empty or the base supports `req`.
def V(slug, req, fn):
    return {"slug": slug, "req": req, "fn": fn}

VARIANTS = [
    V("baseline", None, lambda b: {}),
    V("fast-blocks", "spacing", lambda b: {"economics": econ_block(b, spacing=30)}),
    V("fastest-blocks", "spacing", lambda b: {"economics": econ_block(b, spacing=10)}),
    V("slow-blocks", "spacing", lambda b: {"economics": econ_block(b, spacing=600)}),
    V("short-halving", "halving", lambda b: {"economics": econ_block(b, halving=210000)}),
    V("long-halving", "halving", lambda b: {"economics": econ_block(b, halving=5250000)}),
    V("high-reward", "initreward", lambda b: {"economics": econ_block(b, initreward=10000000000)}),
    V("low-reward", "initreward", lambda b: {"economics": econ_block(b, initreward=1000000000)}),
    V("capped-supply", "maxmoney", lambda b: {"economics": econ_block(b, maxmoney=2100000000000000)}),
    V("retarget-window", "timespan", lambda b: {"difficulty": diff_block(b, timespan=86400)}),
    V("min-difficulty", "allowmin", lambda b: {"difficulty": diff_block(b, allowmin=True)}),
    V("no-retargeting", "noretarget", lambda b: {"difficulty": diff_block(b, noretarget=True)}),
    V("clear-checkpoints", "static", lambda b: {"checkpointing": {"static": []}}),
    V("max-reorg", "maxreorg", lambda b: {"checkpointing": {"maxReorgDepth": 500}}),
    V("lottery", None, lambda b: {"rewards": {"lottery": {"enabled": True, "oneIn": 50, "bonusMultiplier": 5}}}),
    V("economics-bundle", None, lambda b: {
        "economics": econ_block(b, spacing=45, halving=420000, initreward=8000000000, maxmoney=2100000000000000)}),
    V("difficulty-bundle", None, lambda b: {
        "difficulty": diff_block(b, timespan=43200, allowmin=True, noretarget=False)}),
    V("kitchen-sink", None, lambda b: {
        "economics": econ_block(b, spacing=75, halving=525000, initreward=6000000000, maxmoney=2100000000000000),
        "difficulty": diff_block(b, timespan=86400, allowmin=True, noretarget=False),
        "checkpointing": ({"static": [], "maxReorgDepth": 500} if "maxreorg" in SUP[b] else {"static": []}),
        "rewards": {"lottery": {"enabled": True, "oneIn": 100, "bonusMultiplier": 3}},
    }),
]

LOTTERY_NOOP = {"lottery", "economics-bundle"}  # slugs whose lottery is cosmetic (see MANIFEST note)

def applies(base, variant):
    req = variant["req"]
    if req is None:
        return True
    return req in SUP[base]

def make_recipe(base, variant, gidx):
    spec = BASES[base]
    stem = spec["stem"]
    slug = variant["slug"]
    binname = f"{stem}{gidx:02d}"
    name = f"{spec['label']} {gidx:02d} {slug}"
    nets = {}
    pbase = 20000 + gidx * 8
    moff = {"main": (1, pbase, pbase + 1), "testnet": (2, pbase + 2, pbase + 3),
            "regtest": (3, pbase + 4, pbase + 5)}
    for net, (ntime, nbits, pub, scr, sec, hrp) in spec["nets"].items():
        magoff, p2p, rpc = moff[net]
        magic = format(0xC0000000 + gidx * 16 + magoff, "08x")
        nets[net] = {
            "nTime": ntime,
            "nBits": nbits,
            "magicBytes": magic,
            "p2pPort": p2p,
            "rpcPort": rpc,
            "bech32Hrp": hrp,
            "pubkeyAddressPrefix": pub,
            "scriptAddressPrefix": scr,
            "secretKeyPrefix": sec,
        }
    recipe = {
        "schema": "coincreators-recipe/v1",
        "identity": {
            "name": name,
            "ticker": f"{spec['tk']}{gidx:02d}",
            "pszTimestamp": f"{name} | Forge variant '{slug}' on {base} {spec['baseVersion']}",
            "genesisPubKeyHex": PUBKEY,
        },
        "branding": {"binaryName": binname, "brandName": name},
        "base": base,
        "baseVersion": spec["baseVersion"],
        "algorithm": spec["algorithm"],
        "genesisRewardSatoshis": spec["genesisReward"],
    }
    # merge optional knob blocks (drop empties so a no-op block is never emitted)
    for block, body in variant["fn"](base).items():
        if body:
            recipe[block] = body
    recipe["networks"] = nets
    return binname, slug, recipe

# ----------------------------------------------------------------------------
# Candidate bases  -  the box-verified bases that ship only a sample today. We
# clone each base's proven sample (preserving its REAL network params: base58
# prefixes / bech32 hrp / nBits / nTime / leadingChar form / seed nodes) and
# apply the FULL applicable variant matrix to every one of them  -  no per-algorithm
# rationing. Each base (flagship or candidate) gets every variant its family
# supports, exactly like the four flagships.
# ----------------------------------------------------------------------------
SAMPLES = os.path.join(ROOT, "samples")

# Hand-maintained recipes the generator must NOT wipe or overwrite, but DOES count
# toward the per-algorithm cap (e.g. the Dash masternode reward-split variant).
MANUAL_RECIPES = ("moonmn-rewardsplit.json",)

# family -> the flagship whose knob-capability set (SUP) that family shares
FAMILY_SUP = {"Pow": "Bitcoin", "Masternode": "Dash", "Pos": "Pivx", "Token": "Ravencoin"}

# (base-enum, sample file, family, stem, label, ticker). Order sets distribution
# priority within an algorithm bucket (earliest bases get any remainder).
CANDIDATES = [
    ("Groestlcoin", "mvp-groestlcoin.json", "Pow",        "moongrs",  "MoonGRS",  "MG"),
    ("Namecoin",    "mvp-namecoin.json",    "Pow",        "moonnmc",  "MoonNMC",  "MN"),
    ("DigiByte",    "mvp-digibyte.json",    "Pow",        "moondgb",  "MoonDGB",  "MD"),
    ("Syscoin",     "mvp-syscoin.json",     "Masternode", "moonsys",  "MoonSYS",  "MY"),
    ("Particl",     "mvp-particl.json",     "Pos",        "moonpart", "MoonPART", "PA"),
    ("Litecoin",    "mvp-litecoin.json",    "Pow",        "moonltc",  "MoonLTC",  "LT"),
    ("Vertcoin",    "mvp-vertcoin.json",    "Pow",        "moonvtc",  "MoonVTC",  "VT"),
    ("Monacoin",    "mvp-monacoin.json",    "Pow",        "moonmona", "MoonMONA", "MO"),
    ("Dogecoin",    "mvp-dogecoin.json",    "Pow",        "moondoge", "MoonDOGE", "DG"),
    ("Ecash",       "mvp-ecash.json",       "Pow",        "mooncash", "MoonCASH", "EC"),
    ("BitcoinGold", "mvp-bitcoingold.json", "Pow",        "moongold", "MoonGOLD", "BG"),
    ("Feathercoin", "mvp-feathercoin.json", "Pow",        "moonftc",  "MoonFTC",  "FT"),
    ("Verge",       "mvp-verge.json",       "Pow",        "moonxvg",  "MoonXVG",  "VG"),
    ("Pepecoin",    "mvp-pepecoin.json",    "Pow",        "moonpepe", "MoonPEPE", "PE"),
    ("Peercoin",    "mvp-peercoin.json",    "Pos",        "moonppc",  "MoonPPC",  "PP"),
    ("Florincoin",  "mvp-florincoin.json",  "Pow",        "moonflo",  "MoonFLO",  "FL"),
    ("Komodo",      "mvp-komodo.json",      "Pow",        "moonkmd",  "MoonKMD",  "KM"),
    ("Myriadcoin",  "mvp-myriadcoin.json",  "Pow",        "moonmyr",  "MoonMYR",  "MR"),
    ("Chaincoin",   "mvp-chaincoin.json",   "Masternode", "moonchc",  "MoonCHC",  "CH"),
    ("Evrmore",     "mvp-evrmore.json",     "Token",      "moonevr",  "MoonEVR",  "EV"),
    ("Kobocoin",    "mvp-kobocoin.json",    "Pow",        "moonkobo", "MoonKOBO", "KO"),
    ("Meowcoin",    "mvp-meowcoin.json",    "Token",      "moonmeow", "MoonMEOW", "ME"),
    ("Neoxa",       "mvp-neoxa.json",       "Token",      "moonneox", "MoonNEOX", "NX"),
]

def load_sample(fname):
    with open(os.path.join(SAMPLES, fname), encoding="utf-8") as fh:
        return json.load(fh)

def applicable_variants(family):
    """Variants this family's generator actually applies (per the flagship SUP)."""
    sup_base = FAMILY_SUP[family]
    return [v for v in VARIANTS if v["req"] is None or v["req"] in SUP[sup_base]]

def make_candidate_recipe(cand, sample, variant, gidx):
    """Clone a base's proven sample into one variant with a unique chain identity.

    Everything network-shaped (prefixes / hrp / nBits / nTime / leadingChar / seeds)
    is preserved from the sample; only identity, branding, magic bytes and ports are
    rewritten, then the variant's knob blocks are merged.
    """
    base_enum, _fname, family, stem, label, tk = cand
    slug = variant["slug"]
    binname = f"{stem}{gidx:02d}"
    name = f"{label} {gidx:02d} {slug}"
    recipe = copy.deepcopy(sample)
    base_name = recipe.get("base", base_enum)

    recipe.setdefault("identity", {})
    recipe["identity"]["name"] = name
    recipe["identity"]["ticker"] = f"{tk}{gidx:02d}"
    recipe["identity"]["pszTimestamp"] = (
        f"{name} | Forge variant '{slug}' on {base_name} "
        f"{recipe.get('baseVersion', '')}".rstrip())
    recipe.setdefault("branding", {})
    recipe["branding"]["binaryName"] = binname
    recipe["branding"]["brandName"] = name

    # unique chain identity per variant (prefixes / hrp stay from the sample)
    pbase = 20000 + gidx * 8
    moff = {"main": (1, pbase, pbase + 1), "testnet": (2, pbase + 2, pbase + 3),
            "regtest": (3, pbase + 4, pbase + 5)}
    for net, params in recipe.get("networks", {}).items():
        if net not in moff:
            continue
        magoff, p2p, rpc = moff[net]
        params["magicBytes"] = format(0xC0000000 + gidx * 16 + magoff, "08x")
        params["p2pPort"] = p2p
        params["rpcPort"] = rpc

    # drop any knobs the sample carried, then merge this variant's knobs
    for blk in ("economics", "difficulty", "checkpointing", "rewards"):
        recipe.pop(blk, None)
    for block, body in variant["fn"](FAMILY_SUP[family]).items():
        if body:
            recipe[block] = body
    return binname, slug, recipe

def main():
    os.makedirs(OUT, exist_ok=True)
    # clear previously generated variant recipes (keep hand-maintained ones + MANIFEST)
    for f in os.listdir(OUT):
        if f.endswith(".json") and f not in MANUAL_RECIPES:
            os.remove(os.path.join(OUT, f))

    gidx = 0
    rows = []
    for base in ["Bitcoin", "Dash", "Pivx", "Ravencoin"]:
        for variant in VARIANTS:
            if not applies(base, variant):
                continue
            gidx += 1
            binname, slug, recipe = make_recipe(base, variant, gidx)
            fname = f"{recipe['branding']['binaryName']}-{slug}.json"
            with open(os.path.join(OUT, fname), "w", encoding="utf-8", newline="\n") as fh:
                json.dump(recipe, fh, indent=2)
                fh.write("\n")
            knobs = [k for k in ("economics", "difficulty", "checkpointing", "rewards") if k in recipe]
            rows.append((gidx, base, slug, fname, ",".join(knobs) or "-"))

    # ---- candidate bases: clone each built base's proven sample and apply its
    #      FULL applicable variant matrix (no per-algorithm cap, no rationing) ----
    cand_loaded = [(c, load_sample(c[1])) for c in CANDIDATES]
    # base-name -> algorithm, for both flagships (via BASES) and candidates (via sample)
    algo_of = {b: BASES[b]["algorithm"] for b in BASES}
    for c, s in cand_loaded:
        algo_of[s.get("base", c[0])] = s["algorithm"]

    for cand, sample in cand_loaded:
        for variant in applicable_variants(cand[2]):
            gidx += 1
            binname, slug, recipe = make_candidate_recipe(cand, sample, variant, gidx)
            fname = f"{binname}-{slug}.json"
            with open(os.path.join(OUT, fname), "w", encoding="utf-8", newline="\n") as fh:
                json.dump(recipe, fh, indent=2)
                fh.write("\n")
            knobs = [k for k in ("economics", "difficulty", "checkpointing", "rewards") if k in recipe]
            rows.append((gidx, recipe.get("base", cand[0]), slug, fname, ",".join(knobs) or "-"))

    # ---- fold in hand-maintained recipes: keep their content/knobs, but re-stamp a
    #      unique chain identity (magic + ports) so they never collide with the matrix
    #      (the committed reward-split historically reused moonmn19's slot) ----
    for mf in MANUAL_RECIPES:
        path = os.path.join(OUT, mf)
        if not os.path.exists(path):
            continue
        with open(path, encoding="utf-8") as fh:
            d = json.load(fh)
        gidx += 1
        pbase = 20000 + gidx * 8
        moff = {"main": (1, pbase, pbase + 1), "testnet": (2, pbase + 2, pbase + 3),
                "regtest": (3, pbase + 4, pbase + 5)}
        for net, params in d.get("networks", {}).items():
            if net not in moff:
                continue
            magoff, p2p_, rpc_ = moff[net]
            params["magicBytes"] = format(0xC0000000 + gidx * 16 + magoff, "08x")
            params["p2pPort"] = p2p_
            params["rpcPort"] = rpc_
        with open(path, "w", encoding="utf-8", newline="\n") as fh:
            json.dump(d, fh, indent=2)
            fh.write("\n")
        base = d.get("base")
        algo_of.setdefault(base, d.get("algorithm"))
        knobs = [k for k in ("economics", "difficulty", "checkpointing", "rewards") if k in d]
        rows.append((gidx, base, "(hand-maintained)", mf, ",".join(knobs) or "-"))

    # ---- DUPLICATE-IDENTITY GUARD: every recipe must own a unique binary name,
    #      ticker and per-net magic/ports so the whole set builds side by side ----
    counts = {}
    for _, base, *_ in rows:
        counts[algo_of[base]] = counts.get(algo_of[base], 0) + 1
    bins, tickers, magics = set(), set(), set()
    for f in os.listdir(OUT):
        if not f.endswith(".json"):
            continue
        with open(os.path.join(OUT, f), encoding="utf-8") as fh:
            r = json.load(fh)
        for store, val in ((bins, r["branding"]["binaryName"]),
                           (tickers, r["identity"]["ticker"])):
            if val in store:
                raise SystemExit(f"DUPLICATE identity {val!r} in {f}")
            store.add(val)
        for net, p in r.get("networks", {}).items():
            key = p.get("magicBytes")
            if key in magics:
                raise SystemExit(f"DUPLICATE magicBytes {key!r} in {f} [{net}]")
            magics.add(key)

    n_bases = len({base for _, base, *_ in rows})

    # MANIFEST
    lines = [
        "# Variant recipe matrix",
        "",
        f"Generated by `_scripts/gen-variant-recipes.py`  -  **{len(rows)} buildable variants** "
        f"across **{n_bases} bases**, with **no per-algorithm cap**: every base (flagship or "
        "candidate) gets the FULL variant matrix its family supports. Each recipe is one "
        "(base x feature) variant using only knobs that base actually applies (see "
        "`docs/RECIPE-REFERENCE.md` capability matrix). Every recipe has a unique chain identity "
        "(magic bytes, ports, binary name, coinbase message) so the whole set can be built and "
        "regtest-checked side by side. Flagship variants (Bitcoin/Dash/Pivx/Ravencoin) keep their "
        "original hand-authored identities; candidate bases clone each built base's proven sample.",
        "",
        "> **Lottery caveat:** `rewards.lottery` is parsed and validated but **no generator applies "
        "it yet** (Tier-2). The `lottery` and `kitchen-sink`/`economics-bundle` variants therefore "
        "BUILD, but currently produce a baseline-equivalent daemon until the lottery generator is "
        "wired. They are included so the recipe exists and the build is proven.",
        "",
        "| # | Base | Algorithm | Variant | Knob blocks | File |",
        "|---|------|-----------|---------|-------------|------|",
    ]
    for gidx_, base, slug, fname, knobs in rows:
        lines.append(f"| {gidx_} | {base} | {algo_of[base]} | {slug} | {knobs} | `{fname}` |")
    lines.append("")
    lines.append("## Recipes per algorithm")
    lines.append("")
    for a, n in sorted(counts.items(), key=lambda kv: (-kv[1], kv[0])):
        lines.append(f"- `{a}`: {n}")
    lines.append("")
    with open(os.path.join(OUT, "MANIFEST.md"), "w", encoding="utf-8", newline="\n") as fh:
        fh.write("\n".join(lines))

    print(f"wrote {len(rows)} variant recipes across {n_bases} bases to {OUT}")
    for a, n in sorted(counts.items(), key=lambda kv: (-kv[1], kv[0])):
        print(f"  {a}: {n}")

if __name__ == "__main__":
    main()
