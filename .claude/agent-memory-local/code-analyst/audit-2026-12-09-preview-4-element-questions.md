---
name: audit-2026-12-09-preview-4-element-questions
description: 2026-12-09 differential sweep of #94/#95/#651/#652 element questions at efa4a73; Values/Split client-eval crash; harness notes
metadata:
  type: project
---
Differential (memory vs PG) over Any/All/Count on value set Values, range set ranges, Values()/Values(step), Split(step) at efa4a73.

- Reported (Confirmed): untranslatable predicate over `r.Range.Values()` / `Values(n)` / `Split(n)` in a final Select throws internal "No coercion operator ... SeriesOf`2 / PiecesOf`1" instead of SetElements' "could not be translated ... load the set first" message (value set and range set paths give the designed message).
- Lead only: `DateRange [9999-12-20, MaxValue]` `.Values().Count(d => d.Day == 31)` memory 1, db 0 (last value is the `infinity` sentinel; date_part on infinity). Npgsql-wide sentinel behaviour, not filed.
- Clean (47 questions x 4 rows + OrderBy/GroupBy/compiled twice): nested Values inside range set Any, step from a column, outer-column capture, Int32/Int64 MaxValue ends, DateOnly.MinValue, YearMonth 9999, decimal scale, DateTimeOffset Split across Berlin DST in a Berlin session.
- Harness traps: `CreateFinite` defaults to endInclusive:true, so `[x, int.MaxValue]` fails SaveChanges with 22003; own probe DB `valueranges_anadiff` via CREATE DATABASE in ClassInitialize. Build+run ~1 min.
