# Production policy

**Status: feature-complete. NO MORE NEW FEATURES — PRODUCT POLISH & PRODUCTION READINESS ONLY.**

_Set 2026-06-10._

The admin area and supporting backend are feature-complete:

- Global UI foundations — Highcharts, shared DataTables (responsive, newest-first default sort), normalised colour system (green=success / red=failure / yellow=in-progress / blue=info), humanised enums, row click-through, collapsible icon-rail nav (never lost in full-screen).
- Dashboards & finance charts; printable invoices/receipts; source-of-truth order detail.
- Tickets with staff-opened tickets and multi-line replies.
- Mandatory `wallet.mirror` £25 line on every build (server-authoritative).
- User moderation (password reset, ban/unban, email-confirm, per-user detail).
- GitHub admin page; DB-backed Settings store (`/Admin/Settings`).
- Build status/log pages + per-attempt history (admin + owner) + `/api/v1/builds/{id}/log`.
- RemoteServers (build boxes) registry + capacity-aware work scheduler (internal = 1 build; remote = `min(cores, ram/2)` threads).
- Client-side broadcast tool (key never leaves the browser; server relays signed tx only).
- Full visitor/user analytics with session replay (ported, SQLite).

From here, work is limited to: **bug-fixing, polish, hardening, and production readiness.**
New feature requests should be deferred unless explicitly re-authorised.

## Known follow-ups to verify/decide before go-live

- **Highcharts licence** — free for personal/non-commercial use; a commercial product needs a paid licence. Decide before go-live.
- **Broadcast tool** — the vendored `bitcore-lib` 1.4.x signs **legacy P2PKH** addresses only (no bech32 `bc1…`/`ltc1…`). If funds sit on a segwit address this won't spend them; confirm against the actual funding addresses or upgrade the signing lib.
- **GitHub re-provision** — the per-repo "re-provision" admin action is disabled pending a build-id re-provision entrypoint on `GitHubProvisioner`.
