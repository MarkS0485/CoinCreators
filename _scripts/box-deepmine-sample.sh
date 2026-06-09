#!/usr/bin/env bash
# Randomly sample K of the built coins and deep-mine N regtest blocks each. Run AFTER a monster build
# has collected daemons into ~/Build/Linux/<binaryName>/<binaryName>d (the box-build-queue.sh layout).
# Each sampled coin is validated well beyond genesis: real block production + subsidy + retargeting.
#
#   box-deepmine-sample.sh [K=5] [N=300] [recipesGlob] [buildsDir]
#
# Defaults sample 5 coins, 300 blocks each, from the mvp-* base recipes and ~/Build/Linux.
set -uo pipefail
K="${1:-5}"; N="${2:-300}"
RGLOB="${3:-$HOME/CoinCreators/samples/mvp-*.json}"
BUILDS="${4:-$HOME/Build/Linux}"
SELF="$(cd "$(dirname "$0")" && pwd)/box-deepmine.sh"

# Build the candidate list: only coins whose daemon was actually built.
cand=()
for r in $RGLOB; do
  [ -e "$r" ] || continue
  read -r BN PFX < <(python3 - "$r" <<'PY'
import json, sys, re
d = json.load(open(sys.argv[1]))
bn = (d.get("branding", {}) or {}).get("binaryName") or re.sub(r'[^a-z0-9]', '', d["identity"]["name"].lower())
print(bn, d["networks"]["regtest"]["pubkeyAddressPrefix"])
PY
)
  DM="$BUILDS/$BN/${BN}d"
  [ -x "$DM" ] && cand+=("$BN	$PFX	$DM")
done

echo "candidates built: ${#cand[@]}"
[ "${#cand[@]}" -gt 0 ] || { echo "no built daemons under $BUILDS — run the monster build first"; exit 1; }

# Random sample K (shuf is fine on the box; the workflow-script RNG restriction does not apply here).
mapfile -t pick < <(printf '%s\n' "${cand[@]}" | shuf | head -n "$K")
echo "sampling ${#pick[@]} of ${#cand[@]}: $(printf '%s ' "${pick[@]%%	*}")"

pass=0; fail=0
for row in "${pick[@]}"; do
  IFS=$'\t' read -r BN PFX DM <<<"$row"
  CLI="$BUILDS/$BN/${BN}-cli"
  if bash "$SELF" "$DM" "$CLI" "$PFX" "$N"; then pass=$((pass + 1)); else fail=$((fail + 1)); fi
done
echo "=== deepmine-sample: $pass OK, $fail FAIL of ${#pick[@]} (N=$N) ==="
[ "$fail" -eq 0 ]
