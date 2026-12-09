---
name: audit-2026-10-26-10-4-0-differential
description: 10.4.0 pre-release differential sweep (release/10.x a958bef): text Union equality via scalar subquery is silent (regression from 10.3.0 refusal); what was covered; harness timings
metadata:
  type: project
---

10.4.0 differential lens (2026-10-26, a958bef), 15-min box.

- Reported (Confirmed): `ValueSetSqlGuard.CanonicalExpander.IsDerived` has no `ScalarSubqueryExpression` arm while `Walker.Derived` has one, so `== / !=` against `(SELECT o.Tags.Union(x) … LIMIT 1)` (FirstOrDefault in a predicate or projection) stays plain `=` over `array_cat` → false. 10.3.0 refused it (Consume(..., Use.Equality)). Adding `ScalarSubqueryExpression { Subquery.Projection: [var only] } => IsDerived(only.Expression)` fixes it; UnionCanonicalityTests still pass.
- `.FirstOrDefault().Count` is lifted by EF into the subquery, so Count is fine there.
- Covered well already: CanonicalSetOperationParityTests sweeps every family incl. arities/NodaTime × foreign/NULL-element rows × consumers; ClampDomainParityTests; ExclusiveInfinityBoundParityTests; RangeSetCountParityTests.
- Harness: integration project builds in seconds on a fresh worktree; single class run ~5 s with OrbStack DOCKER_HOST. Seeding in a new test class needs a SemaphoreSlim (method-level parallel → duplicate PK).
- Scratch worktree in the shared scratchpad vanished once mid-run (another agent?): use a unique dir name.

**How to apply:** for guard changes, check every Walker case has a matching Expander arm (the two are hand-kept twins).
