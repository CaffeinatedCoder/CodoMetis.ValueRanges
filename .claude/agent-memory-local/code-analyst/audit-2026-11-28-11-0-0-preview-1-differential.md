---
name: audit-2026-11-28-11-0-0-preview-1-differential
description: 11.0.0-preview.1 main-only differential sweep (EmptyCollectionRewriter, RangeSet.Contains rewrite, jsonb_set_lax guard) - all clean; setup and timings
metadata:
  type: project
---

2026-11-28, f81ab0a, 12-minute box. No severe findings.
- Setup: rsync copy (exclude .git/bin/obj/.claude) under scratchpad/sweep-differential; integration project is net11.0 only by default; `dotnet test --filter ClassName~X -- MSTest.Parallelize.Workers=4` with DOCKER_HOST=OrbStack, CI=true; build+run ~1 min. No `timeout` binary on macOS.
- Build traps in probes: MSTEST0017 (assert arg order) and EF1002 (SqlQueryRaw with interpolation) are errors; use SqlQuery.
- Clean: empty element lists (int/DateOnly) with range/RangeSet Contains under Any/All/Count, EF.Constant(empty list) Contains/Count, empty HashSet, two lists one empty, correlated subquery, SelectMany, compiled query empty<->non-empty; RangeSet.Contains value/IRange/set/captured/constant/IReadOnlyCollection-typed/derived operand; ExecuteUpdate JSON range setters at extremes (MaxValue->infinity, offsets, 7-digit ticks, TimeOnly.MaxValue, decimal scale, YearMonth, multirange) equal SaveChanges.
- Not plugin: ImmutableArray.Any binds ImmutableArrayExtensions (untranslatable, loud); `list.Where(..).Select(w => (int?)r.Id).Max()` over a captured list -> 42803 (EF Core aggregate over outer column only).
- Not reached: native temporal keys on PG18 (item 4).
