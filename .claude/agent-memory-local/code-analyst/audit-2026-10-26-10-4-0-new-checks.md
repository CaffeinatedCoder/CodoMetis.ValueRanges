---
name: audit-2026-10-26-10-4-0-new-checks
description: 10.4.0 pre-release sweep, lens new-check-vs-invariant (a958bef): string set collation check misses the element operand's collation
metadata:
  type: project
---

Reported 2026-10-26 (release/10.x a958bef, v10.3.0..a958bef):
- Confirmed silent: the #483/#496 collation check (StringSetCollationConvention + Collate refusal in ValueSetSqlGuard) only looks at the
  *set* side. A ci-collated `string` column as element operand (`Members.Contains(g.Owner)`, `Remove(g.Owner)` in ExecuteUpdate) or
  `EF.Functions.Collate("a","ci")` on the element gives ci comparison: PG's collation combination makes default + ci -> ci. The
  documented remedy (remove the set's collation) is exactly the configuration that is exposed. Repro: integration test with
  `HasCollation("ci", "und-u-ks-level2", "icu", deterministic:false)` on postgres:16-alpine (ICU present).
- Traced sound: migration snapshot / Migration.TargetModel use `new ModelBuilder()` (no conventions), so the refused model can still
  migrate; JSON-mapped skip; StringSet<T> covered.

Harness: integration filter run of one class took ~8 s incl. build with a warm worktree; DOCKER_HOST=unix://$HOME/.orbstack/run/docker.sock.
Scratch worktree path may already exist from an earlier run; check `git worktree list` first.
