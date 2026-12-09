---
name: valueranges-analysis-recipes
description: CodoMetis.ValueRanges analysis setup that worked (scratch archive, PG18 console probe, integration test filter) and findings reported in the 10.3.0 differential sweep
metadata:
  type: project
---

Setup that worked (2026-10-25, release/10.x, .NET 10 system SDK /usr/local/share/dotnet/dotnet):
- Scratch copy: `git archive <sha> | tar -x -C <scratch>/wt` (no worktree needed, so no hook issues).
- Fast memory-vs-server probe: console app OUTSIDE the copy (so Directory.Build.props does not apply,
  warnings-as-errors off), ProjectReference to wt/src/CodoMetis.ValueRanges.EFCore.PostgreSQL,
  `docker run -d --rm -p 55432:5432 -e POSTGRES_PASSWORD=p postgres:18-alpine`, `UseNpgsql(cs, n => n.UseValueRanges())`.
  `IRange<T>` lives in namespace `CodoMetis.ValueRanges.Core`.
- Integration test: `DOCKER_HOST=unix://$HOME/.orbstack/run/docker.sock VALUERANGES_POSTGRES_IMAGE=postgres:18-alpine dotnet test --filter FullyQualifiedName~X`
  from the integration project dir; build+run about 1 min.

Findings reported (10.3.0 sweep, #396 fix PR #446):
- RangeComparerRewriter matches Compare only when the method's parameter type is a registered range/set
  type and the call is an instance call. IComparer<IRange<T>>, non-generic IComparer, and a static helper
  named Compare still translate as natural range order, silently (Confirmed on PG18).

Swept clean that run: Length (Int32/Int64, empty, unbounded, > long.MaxValue, in COALESCE/%/ternary),
Clamp and #395 Union/Remove NULL operands are well covered by ClampParityTests / ValueSetNullOperandParityTests.
