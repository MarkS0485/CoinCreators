# Forge documentation

Canonical in-repo documentation for **Forge Core by CoinCreators**  -  a from-scratch coin foundry
that turns a JSON recipe into a complete, buildable cryptocurrency daemon source tree.

Naming: the product is **Forge**; the core library is `Forge.Core`; the CLI binary is `forge`; the
build agent is `forge-agent`. The recipe schema id `coincreators-recipe/v1` is **frozen**.

## Recommended reading order

1. **[ARCHITECTURE.md](ARCHITECTURE.md)**  -  start here. The end-to-end pipeline (recipe -> validate
   -> generator -> genesis -> emitted C++), the managed-vs-daemon genesis distinction, and a
   project-by-project responsibilities table.
2. **[RECIPE-REFERENCE.md](RECIPE-REFERENCE.md)**  -  the `coincreators-recipe/v1` schema: every
   field, type, validation rule, the knob->C++ map, and a per-base support matrix. Fully-annotated
   example.
3. **[cli.md](cli.md)**  -  the `forge` CLI: all 7 commands (`new`, `update`, `patchset`, `apply`,
   `validate`, `algos`, `address-prefix`) with flags, behaviour, exit codes, and examples.
4. **[coin-types.md](coin-types.md)**  -  all 22 generators across 4 families: base, pinned version,
   algorithm, genesis strategy, and per-generator quirks.
5. **[BUILDING.md](BUILDING.md)**  -  compiling a generated coin (Linux / Windows cross-compile /
   macOS) and the build-box scripts.
6. **[CI.md](CI.md)**  -  the GitHub Actions pipeline that builds the foundry and compiles the coins.

## Operating the build agent

- **[COMMAND-CHANNEL.md](COMMAND-CHANNEL.md)**  -  the full WSS protocol reference: signed envelope +
  canonical signing bytes, replay guard, all 4 frames, all 5 job verbs, the connect->hello->job->log->
  result->reconnect lifecycle, error/edge cases, JSON rules.
- **[AGENT.md](AGENT.md)**  -  running `forge-agent`: every env var, the build/publish hook contract,
  base-tree resolution & safe-segment rules, work dirs, timeout/backoff, and the security posture.

## API reference (embedding the engine)

- **[API-REFERENCE.md](API-REFERENCE.md)**  -  index of the public library API, split per project:
  [Core](api/Core.md) . [Genesis](api/Genesis.md) . [Algorithms](api/Algorithms.md) .
  [Protocol](api/Protocol.md).

## Design notes (background)

- [design/configurable-knobs.md](design/configurable-knobs.md)  -  the knob capability matrix, Tier 1
  vs Tier 2, recipe schema additions.
- [design/command-channel.md](design/command-channel.md)  -  the original portal-side design note for
  the command channel (superseded in detail by [COMMAND-CHANNEL.md](COMMAND-CHANNEL.md)).
- [design/update-workflow.md](design/update-workflow.md) . [design/base-roadmap.md](design/base-roadmap.md)
  . [design/deep-validation.md](design/deep-validation.md).

> `docs/USING-COINCREATORS.md` and `docs/BUILD-TEST-REPORT.md` are pre-existing narrative/report
> documents retained for reference; the pages above are the canonical reference set.
