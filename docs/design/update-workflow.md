# Keeping coins updated with upstream  -  the patch + update workflow

A generated coin is a fork of an upstream base (Bitcoin, Litecoin, Dash, ...) with Forge's chain-identity
changes patched in. When **upstream releases a new version**, a coin's wallet should track it. Forge does
this **without storing a brittle line-diff**: re-running a coin's recipe against the *newer base* is the
update  -  Forge patches by **exact anchors**, so it either re-applies cleanly or fails loudly. A coin's
buildability therefore **depends only on upstream**.

## The pieces (library)

- **`Forge.Patches`**  -  a dependency-free unified-diff **generator** (`UnifiedDiff`, `TreePatchSet`) and
  **applier** (`PatchApplier`). The patch is the audit artifact ("what Forge changed vs upstream") and
  re-applies onto a fresh upstream checkout with offset tolerance (`git apply -p1` compatible).
- **`Forge.Update.CoinUpdater`**  -  the headless ingress: re-generates a coin against a newer base and
  classifies the result:
  | Status | Meaning | Action |
  |---|---|---|
  | `Updated` | upstream changed a patched file; Forge re-applied cleanly | compile + republish |
  | `UpToDate` | upstream didn't touch any patched file | nothing changed; optional republish |
  | `BlockedOnUpstream` | upstream moved/removed an anchor | **wait for upstream**, or update that base's generator |
  | `Failed` | recipe/validation error (not upstream) | fix the recipe |

## CLI

```bash
# First build, optionally emitting the coin's patch set:
forge new --recipe coin.json --base ./upstream --out ./coin --patchset coin.patch

# Update against a newer upstream checkout (prev-base lets it tell Updated from UpToDate):
forge update --recipe coin.json --base ./upstream-new --out ./coin-new \
  --prev-base ./upstream-old --patchset coin-new.patch
#   exit 0 = produced (Updated/UpToDate) . 3 = blocked on upstream . 1 = other failure

# Diff / re-apply any two trees directly:
forge patchset --base ./upstream --coin ./coin --out coin.patch
forge apply --patch coin.patch --onto ./upstream-new      # exit 0 clean . 3 = rejected (drift)
```

## End-to-end (portal `UpdateCodeSource(orderId)`)

The compile and GitHub-publish steps already live in the portal (`Foundry.Core`  -  `WalletCompiler` /
`GitHubProvisioner`). The library owns the patch+regenerate brain. The portal's update entry point wires
them together:

1. **Resolve** the order -> its recipe, its base id, and the **latest upstream** base tree (newer tag).
2. **`CoinUpdater.Update(recipe, newBaseTree, out, prevBaseTree)`**.
3. On `Updated`/`UpToDate` -> run the existing **compile** step, then **republish** to the coin's
   `USERNAME-COINNAME` repo (push the regenerated source + the emitted patch as the changelog/diff, and
   the compiled wallets as a release). On `BlockedOnUpstream` -> record the failing anchor and **wait**
   (retry when upstream or the generator moves). On `Failed` -> surface the recipe error.

This update is intended to be driven remotely: the portal dispatches the job to a Forge build agent on
powerful hardware over the command channel (see `docs/design/command-channel.md`). The library never
takes a raw command off the wire  -  only typed verbs (`build`/`update`/`patchset`/`publish`).
