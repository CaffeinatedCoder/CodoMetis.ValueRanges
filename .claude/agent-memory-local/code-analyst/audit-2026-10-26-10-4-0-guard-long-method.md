---
name: audit-2026-10-26-10-4-0-guard-long-method
description: 10.4.0 pre-release long-method lens on ValueSetSqlGuard (a958bef): walker/expander disagree on ScalarSubqueryExpression; harness commands that worked
metadata:
  type: project
---

Reported 2026-10-26 (release/10.x a958bef): ValueSetSqlGuard.Walker.Derived treats ScalarSubqueryExpression
as derived, CanonicalExpander.IsDerived has no arm for it (`_ => false`), so `==`/`!=`/NULLIF and
`cardinality(COALESCE(scalar, col))` over a scalar subquery projecting a text Union stay raw `=` /
`cardinality` -> silent wrong answer. Confirmed live (memory [id], server []). Plain `.Count` on the
scalar was fine (EF pushes Count inside the subquery).

**Why:** two predicates that must agree (walker's "derived" vs expander's IsDerived) are hand-copied.
**How to apply:** next guard review, diff the arms of Walker.Derived against IsDerived first.

Harness: translation tests ~40 s incl. build; integration single class ~5 s after build with
`DOCKER_HOST=unix://$HOME/.orbstack/run/docker.sock TESTCONTAINERS_RYUK_DISABLED=true ... -- MSTest.Parallelize.Workers=4`.
