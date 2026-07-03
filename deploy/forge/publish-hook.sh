#!/usr/bin/env bash
# Forge agent FORGE_PUBLISH_HOOK  -  push a finished coin's source + compiled wallets to its git repo.
#
# Invoked by the agent as:  publish-hook.sh <outDir> <coinId> <publishJson>
#   $1 = coin dir (generated source; compiled wallets under $1/_artifacts from the build hook)
#   $2 = coin id (informational)
#   $3 = publishJson  -  JSON describing the push target. Recognised fields (any of):
#          repoUrl | pushUrl | cloneUrl   : the https git remote (may embed a token)
#          token | githubToken            : auth token (used as x-access-token if repoUrl has none)
#          branch                         : target branch (default "main")
#          message                        : commit message (default "build: <coinId> wallets")
# Exit 0 on a successful push (or a clean no-op when no repo target is supplied).
set -uo pipefail
OUT="${1:?outDir required}"; COIN="${2:-coin}"; PJSON="${3:-}"
log(){ echo "[publish-hook] $*"; }

jget(){ # jget <key>  -  read a string field from $PJSON; empty if absent/no jq
  command -v jq >/dev/null || { echo ""; return; }
  printf '%s' "$PJSON" | jq -r --arg k "$1" '.[$k] // empty' 2>/dev/null
}

REPO="$(jget repoUrl)"; [ -z "$REPO" ] && REPO="$(jget pushUrl)"; [ -z "$REPO" ] && REPO="$(jget cloneUrl)"
TOKEN="$(jget token)"; [ -z "$TOKEN" ] && TOKEN="$(jget githubToken)"
BRANCH="$(jget branch)"; [ -z "$BRANCH" ] && BRANCH="main"
MSG="$(jget message)"; [ -z "$MSG" ] && MSG="build: $COIN wallets ($(date -u +%Y-%m-%dT%H:%M:%SZ))"

if [ -z "$REPO" ]; then
  log "no repo target in publishJson  -  nothing to push (build artifacts remain on the box at $OUT/_artifacts)"
  exit 0
fi

# Inject the token into an https URL that doesn't already carry credentials.
if [ -n "$TOKEN" ] && [[ "$REPO" == https://* ]] && [[ "$REPO" != *@* ]]; then
  REPO="https://x-access-token:${TOKEN}@${REPO#https://}"
fi

cd "$OUT" || { log "outDir '$OUT' missing"; exit 2; }
git config --global --add safe.directory "$OUT" 2>/dev/null || true
git config --global user.email "forge-agent@coincreators.local" 2>/dev/null || true
git config --global user.name  "Forge Agent" 2>/dev/null || true

if [ ! -d .git ]; then git init -q; fi
git checkout -q -B "$BRANCH"

# Strip the upstream's CI workflows: a repo-scope PAT push is REFUSED by GitHub for any .github/workflows
# change ("without 'workflow' scope"), which fails the whole push for forks shipping GitHub Actions.
rm -rf .github/workflows 2>/dev/null || true

# Stage the generated source plus the compiled wallet packages (don't ship build scratch trees).
cat > .gitignore <<'EOF'
build/
build-win/
depends/work/
depends/sources/
depends/built/
depends/*/
*.o
EOF
git add -A . 2>/dev/null || true
# Ensure the wallet artifacts are included even if a parent ignore would skip them.
[ -d _artifacts ] && git add -f _artifacts/* 2>/dev/null || true

if git diff --cached --quiet 2>/dev/null; then
  log "nothing to commit for $COIN"; exit 0
fi
git commit -q -m "$MSG" || { log "commit failed"; exit 3; }

log "pushing $COIN to ${REPO%%@*}@... ($BRANCH)"
if git push -q --force "$REPO" "$BRANCH" 2>&1; then
  log "pushed $COIN OK"; exit 0
else
  log "push failed for $COIN"; exit 4
fi
