---
name: audit-2026-11-29-11-0-0-preview-2-new-checks
description: 11.0.0-preview.2 new-check lens (2026-11-29): interface-typed range set Contains throws ArgumentException in the interceptor; null checks stay out of SQL
metadata:
  type: project
---

- Reported (Confirmed): `RangeSetContainsRewriter` builds `Expression.Call(Value<DateRangeSet,…>, set, op)` with the set typed `IRangeSet<DateRange,DateOnly>` (a captured/parameter set typed as the interface, which docs/ranges.md recommends for read-only code) -> ArgumentException at QueryCompilationStarting, also in a final Select. Overlaps on the same interface value translates. Wrapping the set in `Expression.Convert(..., param type)` made it translate identically.
- Clean: #350 null checks never run in SQL (`b.Period * NULL`, `b."BlockedDays" + NULL`); removed text-set guard refusals now emit the convert_to(x,'UTF8') canonical subquery (incl. StringSet<T> wrapper, DISTINCT, array_remove = Intersect).
- Recipe: `git clone --local` into the scratch subdir, then `git -C <literal scratch path> worktree add --detach <path> v11.0.0-preview.1` for the old side; the hook refuses `git checkout` if the path is a variable. EF translation probe build+run ~1 min.
- preview.1 had no `IRangeSet<,>` interface (only generic `RangeSet<,>`), so interface-typed bugs are new-entry-point, not regressions of a shape preview.1 translated.
