#!/usr/bin/env python3
"""Generate the full variant-recipe matrix for the build queue.

Each recipe is one buildable variant: a (base x feature) combination using only the
knobs that base actually supports (per the capability matrix in docs/RECIPE-REFERENCE.md).
Every recipe gets a unique chain identity (magic bytes, ports, binary name, coinbase
message) so the whole set can be built — and run on regtest — side by side.

Output: recipes/<stem>-<NN>-<slug>.json  plus recipes/MANIFEST.md

Re-run any time:  python _scripts/gen-variant-recipes.py
"""
import json
import os

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
OUT = os.path.join(ROOT, "recipes")

# Shared, proven genesis output pubkey (uncompressed, unspendable — shape-checked only).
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
            "pszTimestamp": f"{name} | CoinCreators variant '{slug}' on {base} {spec['baseVersion']}",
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


def main():
    os.makedirs(OUT, exist_ok=True)
    # clear any previously generated variant recipes (keep MANIFEST regenerated)
    for f in os.listdir(OUT):
        if f.endswith(".json"):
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
            with open(os.path.join(OUT, fname), "w", encoding="utf-8") as fh:
                json.dump(recipe, fh, indent=2)
                fh.write("\n")
            knobs = [k for k in ("economics", "difficulty", "checkpointing", "rewards") if k in recipe]
            rows.append((gidx, base, slug, fname, ",".join(knobs) or "-"))

    # MANIFEST
    lines = [
        "# Variant recipe matrix",
        "",
        f"Generated by `_scripts/gen-variant-recipes.py` — **{len(rows)} buildable variants** "
        "across the four supported coin types. Each recipe is one (base x feature) variant using "
        "only knobs that base actually applies (see `docs/RECIPE-REFERENCE.md` capability matrix). "
        "Every recipe has a unique chain identity (magic bytes, ports, binary name, coinbase "
        "message) so the whole set can be built and regtest-checked side by side.",
        "",
        "> **Lottery caveat:** `rewards.lottery` is parsed and validated but **no generator applies "
        "it yet** (Tier-2). The `lottery` and `kitchen-sink`/`economics-bundle` variants therefore "
        "BUILD, but currently produce a baseline-equivalent daemon until the lottery generator is "
        "wired. They are included so the recipe exists and the build is proven.",
        "",
        "| # | Base | Variant | Knob blocks | File |",
        "|---|------|---------|-------------|------|",
    ]
    for gidx, base, slug, fname, knobs in rows:
        lines.append(f"| {gidx} | {base} | {slug} | {knobs} | `{fname}` |")
    lines.append("")
    with open(os.path.join(OUT, "MANIFEST.md"), "w", encoding="utf-8") as fh:
        fh.write("\n".join(lines))

    print(f"wrote {len(rows)} variant recipes to {OUT}")
    per = {}
    for _, base, *_ in rows:
        per[base] = per.get(base, 0) + 1
    for b, n in per.items():
        print(f"  {b}: {n}")


if __name__ == "__main__":
    main()
