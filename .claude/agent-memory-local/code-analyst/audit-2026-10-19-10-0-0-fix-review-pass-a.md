---
name: audit-2026-10-19-10-0-0-fix-review-pass-a
description: 10.0.0 fix-delta review pass A (3ce68d9..add665c: #226 #227 #229 #230 #238) — findings reported, survivor seeds, what held, harness
metadata:
  type: project
---

Review of the fixes for the part-A findings, 2026-10-19, target add665c. Baseline green: core 1374, NodaTime 236,
conventions 399, EF 285, EF-Noda 83, AspNetCore 92, integration 265 (~19 s), InfinityDisabled 4. Pack + ApiCompat vs 9.1.0 clean.

**Reported (check GH before re-reporting):**
- #219 sibling missed: LocalDateTimeRange.Split(Period.FromNanoseconds(1e18)) over [0001,9001) -> 10 pieces, last ~8700 y
  (NodaPeriods.Times multiplies nanoseconds in long; Steps has no afterPrevious there). PR #226 said NodaTime can't overflow.
- #223 new rule: one-day/short LocalDateRange shifted by months/years becomes Empty ([2024-02-28].Shift(P1Y), [2024-03-30].Shift(P1M));
  PG and LocalDateTimeRange agree (empty) but R28 "keep the shape" says otherwise; old rule gave a 1-day range.
- #227: rewriter matches only `op 0`; EF also rewrites CompareTo(x) ==1 / >=1 / >-1 / !=-1 -> 0 rows for null operand (memory all).
  Also a NULL receiver column now matches CompareTo(null) > 0 (was excluded).
- #238: Shift onto 9999-12-30 (DateRange/LocalDateRange) or onto MaxValue is absorbing: Shift(1).Shift(-1) != r (R28); live PG
  row [x,9999-12-30) comes back [x,9999-12-31). Upper end at MinValue treated as infinity ([Min,Min].Shift(5) unchanged).
- RangeOrder.TypeName: foreign arg of nested generic type (List<int>.Enumerator) -> ArgumentOutOfRangeException message.
- YearMonthRange column holding daterange [x,infinity) (exclusive) fails to load (InvalidOperationException, partial month) — loud, pre-existing.
- claims.json: R42 prefix used twice (#227 and #238); prefix dupes pre-existing elsewhere.

**Seed survivors:** LocalDateRange day-before-max rule removed (EndIsInfinity `>= MaxIso`) — all suites pass incl. live.
Benign survivors: dropping `!= 0` arm (EF's own null semantics already right), ReferenceEqual->Equal, non-null-constant
branch (inline factory operands never arrive as ConstantExpression). Caught: freeze-finite-bound, DateRange day-before-max,
CompareObject null sign, YearMonth/DTO min extreme, RangeSet unmatched, Int64 fallback +1, LocalDate old EndMoved.

**Held:** Int64/decimal fallback exact vs BigInteger (20k+5k random), floats contiguous+clipped (40k); CompareTo rewrite
under Any/All/Count over captured lists holding null, compiled query, ExecuteUpdate/Delete, CASE operand, nullable column
operand, negation, inline variant constant; month rule == LocalDateTimeRange == PG for every day 2023-12..2025-03;
Kind/offset kept beside an extreme; 21-row live Shift there-and-back over all 7 temporal columns; no PR test/claim lost in merges.

**Harness:** python seed script writing originals back (no git checkout needed); python stdout to file is buffered — results
only at the end. Probe EF tests: own DB via CREATE DATABASE on ContainerLifecycle.ConnectionString. Related: [[audit-2026-10-18-10.0.0-part-a]].
