#!/usr/bin/env bash
# Clone every base tree listed in templates/bases/manifest.json into ~/base-<name>, at its pinned
# tag, shallow. Driven by the manifest so it stays in sync as bases are added. Resumable: a tree
# that already exists is left alone (pass --force to re-clone). For candidates with tagVerify:true
# the manifest tag is best-known — if the shallow clone fails on the tag, we fall back to the
# default branch and print the available tags so you can pin the real one.
#
#   bash _scripts/box-clone-bases.sh [--force] [name ...]
#
# With no name args, clones all bases. With names, clones only those (e.g. groestlcoin namecoin).
set -uo pipefail
export HOME=/home/ubuntu
CC_ROOT="$HOME/CoinCreators"
MANIFEST="$CC_ROOT/templates/bases/manifest.json"
FORCE=0
ARGS=()
for a in "$@"; do
  if [ "$a" = "--force" ]; then FORCE=1; else ARGS+=("$a"); fi
done

command -v jq >/dev/null 2>&1 || sudo apt-get install -y jq >/dev/null 2>&1 || true

# name<TAB>repo<TAB>tag<TAB>tagVerify  for each base (or the requested subset)
mapfile -t ROWS < <(jq -r '
  .bases | to_entries[]
  | [.key, .value.repo, (.value.tag // "null"), ((.value.tagVerify // false)|tostring)]
  | @tsv' "$MANIFEST")

want(){ [ "${#ARGS[@]}" -eq 0 ] && return 0; for n in "${ARGS[@]}"; do [ "$n" = "$1" ] && return 0; done; return 1; }

ok=0; skip=0; fellback=0; fail=0
for row in "${ROWS[@]}"; do
  IFS=$'\t' read -r name repo tag verify <<<"$row"
  want "$name" || continue
  dir="$HOME/base-$name"

  if [ -d "$dir/.git" ] && [ "$FORCE" -ne 1 ]; then
    echo "SKIP  $name (exists; --force to re-clone)"; skip=$((skip+1)); continue
  fi
  [ "$FORCE" -eq 1 ] && rm -rf "$dir"

  echo ">>> $name  $repo  tag=$tag  tagVerify=$verify"
  if [ "$tag" != "null" ] && git clone --depth 1 --branch "$tag" "$repo" "$dir" >/dev/null 2>&1; then
    echo "OK    $name @ $tag  ->  $(git -C "$dir" rev-parse HEAD)"; ok=$((ok+1))
  else
    [ "$tag" != "null" ] && echo "  tag '$tag' clone failed — falling back to default branch"
    if git clone --depth 1 "$repo" "$dir" >/dev/null 2>&1; then
      echo "FALLBACK $name default branch  ->  $(git -C "$dir" rev-parse HEAD)"
      echo "  available tags (pin one in the manifest, then re-run with --force $name):"
      git ls-remote --tags "$repo" | sed 's#.*refs/tags/##' | grep -v '\^{}' | sort -V | tail -15 | sed 's/^/    /'
      fellback=$((fellback+1))
    else
      echo "FAIL  $name (clone failed)"; fail=$((fail+1))
    fi
  fi
done

echo "=== clone-bases: $ok ok, $skip skip, $fellback fellback, $fail fail ==="
[ "$fail" -eq 0 ]
