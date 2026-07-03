#!/usr/bin/env bash
# seed-bases.sh  -  populate a build agent's FORGE_BASES dir with every upstream base source tree.
#
# The Forge agent's BaseTreeResolver only resolves base trees ALREADY on disk under
# $FORGE_BASES/<BaseName> (or base-<BaseName>)  -  unlike the portal it does NOT auto-clone.
# So a freshly-provisioned agent must be seeded with the bases before it can build anything,
# otherwise every dispatched job fails instantly with:
#   base tree for 'Bitcoin' not found under <FORGE_BASES> (expected base-Bitcoin or Bitcoin).
#
# This mirrors Foundry.Core BaseTreeProvider.CloneAsync: tagged bases are shallow-cloned at the
# tag (then best-effort pinned to the commit); tag-less bases shallow-fetch the exact commit.
# Idempotent: a base whose tree already has a checked-out working copy is skipped.
#
# Usage:  seed-bases.sh [FORGE_BASES_DIR]   (default: $FORGE_BASES or /home/ubuntu/forge/bases)
# Keep the manifest below in sync with BuildEngine:BaseTrees in appsettings.json.
set -u

BASES_DIR="${1:-${FORGE_BASES:-/home/ubuntu/forge/bases}}"
JOBS="${SEED_JOBS:-6}"
mkdir -p "$BASES_DIR"

# Name|repo|tag|commit   (tag empty => clone by commit only)
read -r -d '' MANIFEST <<'EOF'
Bitcoin|https://github.com/bitcoin/bitcoin.git|v29.1|fd784f277427aea7b25a8cdcd328b18a9fa64c0d
Dash|https://github.com/dashpay/dash.git|v23.1.3|8f06d39897babc4c4d28598af9426f483e3c5596
Pivx|https://github.com/PIVX-Project/PIVX.git|v5.6.1|af60f19642c6356061049df253e8036e81879f4e
Ravencoin|https://github.com/RavenProject/Ravencoin.git|v4.6.1|7864c39c2bbc85eadcc36cdf5b789d5f551ede7d
Litecoin|https://github.com/litecoin-project/litecoin.git|v0.21.5.5|d8c8adc0b46cf96cc713455ba4aeb135efabac86
Monacoin|https://github.com/monacoin-core/monacoin.git|v25.0.1|0f6f9ac0fd8d55bf211589d8cc381a25152d5e20
Groestlcoin|https://github.com/Groestlcoin/groestlcoin.git|v29.0|9131c967e3e9b15c9a0cd51490c871da920c745a
Namecoin|https://github.com/namecoin/namecoin-core.git|nc29.1|fed4a26fd64bf38adda80f11b8f7fdfade523e46
DigiByte|https://github.com/DigiByte-Core/digibyte.git|v8.26.2|4942d9637681e178f4bc94b0b6d1c99ddd0b48d1
Vertcoin|https://github.com/vertcoin-project/vertcoin-core.git|v23.2|51c919838e8a65bb4949a07cf9af216b23b2fc92
Dogecoin|https://github.com/dogecoin/dogecoin.git|v1.14.9|e0a1c157791544e818c901bd9341896965afbf9d
eCash|https://github.com/Bitcoin-ABC/bitcoin-abc.git|v0.29.2|31613d0953d4e4a8703037c60c68911bdfdd4158
BitcoinGold|https://github.com/BTCGPU/BTCGPU.git|v0.17.3|130c139fea94e2053aca3d588f5aa1d169a6de4a
Feathercoin|https://github.com/FeatherCoin/Feathercoin.git||d091d80b8b8eb0ac8cf9f8915b85d5b2eaf2aaca
Verge|https://github.com/vergecurrency/verge.git||b6d20b42ab40eab25cc34f486ed5037dfe8efe82
Pepecoin|https://github.com/pepecoinppc/pepecoin.git|v1.0.1|9d6c83bde30f38649c7e8047d6bf5f1b37289093
Florincoin|https://github.com/floblockchain/flo.git||8708d4bc17b6493f92d972cb3f04305212b44cd1
Komodo|https://github.com/KomodoPlatform/komodo.git||b0f6b335efa26cbe94669100cd3f1989f17422fa
Myriadcoin|https://github.com/myriadcoin/myriadcoin.git||d80a7c64e581fd9d5fe2e274e03e4530a127e55c
Syscoin|https://github.com/syscoin/syscoin.git|v4.4.0|2d2fd54e3fd4425b66c91ebccb43395105837642
Particl|https://github.com/particl/particl-core.git|v27.2.3.0|203c05ec82ad8efc94aceaab6d4f985ad20bd978
Peercoin|https://github.com/peercoin/peercoin.git||1af7509666a7ce68b2c6102c772ac803d214fda1
EOF

# A tree is "populated" iff it has at least one entry other than .git (matches IsPopulatedTree).
populated() { [ -d "$1" ] && [ -n "$(find "$1" -mindepth 1 -maxdepth 1 ! -name .git -print -quit 2>/dev/null)" ]; }

seed_one() {
  local name="$1" repo="$2" tag="$3" commit="$4"
  local dest="$BASES_DIR/$name"
  if populated "$dest"; then echo "[skip] $name (already on disk)"; return 0; fi
  rm -rf "$dest"; mkdir -p "$dest"
  if [ -n "$tag" ]; then
    if git clone --depth 1 --branch "$tag" "$repo" "$dest" >/tmp/seed-$name.log 2>&1; then
      [ -n "$commit" ] && git -C "$dest" checkout "$commit" >>/tmp/seed-$name.log 2>&1 || true
    else
      echo "[FAIL] $name (clone $tag exit $?)"; return 1
    fi
  else
    ( git -C "$dest" init >/tmp/seed-$name.log 2>&1 \
      && git -C "$dest" remote add origin "$repo" >>/tmp/seed-$name.log 2>&1 \
      && git -C "$dest" fetch --depth 1 origin "$commit" >>/tmp/seed-$name.log 2>&1 \
      && git -C "$dest" checkout FETCH_HEAD >>/tmp/seed-$name.log 2>&1 ) || { echo "[FAIL] $name (fetch $commit)"; return 1; }
  fi
  if populated "$dest"; then echo "[ok]   $name"; else echo "[FAIL] $name (empty after clone)"; return 1; fi
}
export -f seed_one populated
export BASES_DIR

echo "Seeding bases into $BASES_DIR (jobs=$JOBS)..."
echo "$MANIFEST" | grep -v '^[[:space:]]*$' | \
  xargs -P "$JOBS" -I{} bash -c 'IFS="|" read -r n r t c <<<"{}"; seed_one "$n" "$r" "$t" "$c"'
echo "Done. Trees present:"
ls -1 "$BASES_DIR" 2>/dev/null | sed 's/^/  /'
