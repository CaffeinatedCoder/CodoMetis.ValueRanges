---
name: audit-2026-10-17-whole-repo
description: Whole-repo silent-defect audit on main at 7f4dc47 (10.0.0 opened) — findings reported, what came back clean, seeds that survived
metadata:
  type: project
---

Whole-repo audit 2026-10-17, main @ 7f4dc47. Baseline green: 887+196+242+81+31+102 unit/convention
tests, 149 integration (≈10 s with Docker).

**Reported (not yet filed when written — check GH issues before re-reporting):**
- `RangeSet.Overlaps(IRange)` / `Overlaps(RangeSet)` wrong `false` on continuous domains when the query's
  upper bound equals a later element's lower bound and either side excludes it (`{[9,10),[11,12)} && [9.5,11)`).
  Cause: `RangeSetHelpers.LastIndexWithLowerBoundAtOrBelow` ignores inclusivity. Server `&&` is right.
  Only continuous-domain cell no sweep covered (ContinuousMultirangeParityTests sweeps + - * only).
- Range/multirange literal with lower > upper (`[5,1)`) parses to Empty on every entry point; PostgreSQL raises 22000.
- Decimal literal/JSON text with >28 significant digits rounds silently; Npgsql column read throws OverflowException.
- Minimal API parameter typed as a variant (`Int32Range.Finite`) binds null for a valid value (ASP.NET finds the
  union's TryParse); a variant-typed static TryParse fixes it (verified with a stand-in type).
- DateRange/LocalDateRange read of `[x,infinity)` → `[x,9999-12-30]`; translated UpperBound says 9999-12-31.
- Seed surviving everything: single-range `IsInfinity()` translation changed to `lower_inf AND NOT upper_inf`
  (range IsInfinity/IsFinite never executed against PG; SQL-substring tests only).
- `WrapperTimestampSet_LocalElement_KeepsAWallClockTheZoneSkips` is Skipped under TZ=UTC, i.e. always in CI.

**Came back clean (don't redo without a new reason):** 870k-check random sweep of RangeSet vs PG multirange
(int4/num/date/ts/tstz: @> range/set/elem, -|-, <<, >>, &<, &>, =, + - *, complement, range_merge,
lower/upper(-1)/lower_inc/upper_inc/lower_inf/upper_inf/isempty) — only Overlaps fails; literal/JSON/TypeConverter
round trip of every type incl. extremes; DateTimeKind survives; JSON under camel/snake/NumberHandling/Preserve/
Strict/RespectNullable; multirange literal grammar vs PG; 26 seeds — all others caught.

**Harness notes:** another agent may share the session scratchpad — use a unique subdir. Seeds: build once,
`dotnet test --no-build` per project, `DOTNET_CLI_UI_LANGUAGE=en` for parseable output; restore with
`git -C <absolute scratch path> checkout -- file` (hook refuses relative). Own PG: `docker run postgres:17`
on a free port (55432 was taken). Related: [[valueranges-audit-findings]].
