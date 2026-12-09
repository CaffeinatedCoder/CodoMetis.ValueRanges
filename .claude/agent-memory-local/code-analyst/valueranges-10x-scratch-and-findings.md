---
name: valueranges-10x-scratch-and-findings
description: How to run EF translation probes on release/10.x quickly, and findings reported in the 10.3.0 new-check sweep (2026-10-25)
metadata:
  type: project
---

- Scratch via `git archive <sha> | tar -x -C <dir>` (no worktree to clean up). System SDK
  `/usr/local/share/dotnet/dotnet test test/CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests --filter ClassName~X`
  builds + runs in ~1 min; ToQueryString needs no database. Output is German-localized ("Fehler" = failed).
- 10.3.0 sweep (lens new-check-vs-invariant): #396 RangeComparerRewriter keys on
  `RangeTypeRegistry.TryGetByClrType(parameter type)`, so `IComparer<IRange<T>>` (interface-typed) and
  `IComparer<StringSet>` (value sets) still translate to `=` silently. Reported as Confirmed.
- MissingArm arms (#295) checked against every declared overload of RangeSet, ValueSetExtensions,
  CreateFinite/Unbounded*, calendar factories, YearMonthRange: all covered, nothing refused that 10.2.0 translated.

**How to apply:** don't re-derive the MissingArm coverage; check whether the comparer gap was filed/fixed.
