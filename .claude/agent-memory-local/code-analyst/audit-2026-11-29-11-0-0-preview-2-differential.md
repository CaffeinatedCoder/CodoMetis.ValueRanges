---
name: audit-2026-11-29-11-0-0-preview-2-differential
description: 11.0.0-preview.2 differential sweep (pair 10.4.0 RangeSet vs HEAD per-domain sets): 1.95M-line grid identical; harness recipe; pairs 2-3 not reached
metadata:
  type: project
---

- 2026-11-29, HEAD 577b85e. Old-vs-new in-memory grid: one template (gen/template.cs) with SETT/RNG/ELT
  placeholders, sed-expanded per type into an old project (PackageReference 10.4.0 + NodaTime 10.4.0, net10.0,
  `RangeSet<R,T>`) and a new one (ProjectReference to scratch clone, net11.0, `XRangeSet`). Ranges built by
  `XRange.Parse(literal, null)`, so the same text drives both. 13 range types, ~1.95M lines, run 5 s each.
  Result: zero differences, zero exceptions. Print hash *consistency* only (HashCode.Combine is seeded per process).
- Literal traps: YearMonthRange literal is `[2024-01,2024-02)` (a full date is FormatException).
- `git clone --local` into scratch worked; builds ~seconds (build server warm).
- Not reached in 15 min: pair 2 (text sets memory vs PG after #479), pair 3 (generic IRangeSetOperations<TSet> query vs concrete).

Round 2 (same day): pair 2 live, `TextSetFilterDifferentialTests` in scratch integration project, ICU db
(`CompositionDatabase.Create(prefix, CompositionDatabase.IcuCollation)`), 157,920 row comparisons, ~1 min incl build.
- Reported: `StringSet.From(new[]{...})` inline in a query throws (C# 14 first-class span binds the
  `params ReadOnlySpan` overload; EF's parameter evaluator interpreter refuses ReadOnlySpan). Loud.
- Text sort/fold in SQL agreed with memory everywhere (filters, GroupBy, nested, wrapper column).
- Predicate `== false` over an op on a NULL set column returns the row server-side (EF null convention), memory throws: reported as Question.
- BSD sed mangles `\uXXXX` in replacement text: edit C# string escapes with python3 -I, not sed.
- StringSet has no CompareTo, so OrderBy(member) has no memory order to compare.
