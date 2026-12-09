---
name: audit-2026-12-09-preview-4-long-method
description: Preview.4 long-method lens (12-min box) over RangeSeries/RangeSplit/SetElementQueryRewriter/SetElementSubquery/ValueBridge — read end to end, nothing confirmed, no probe run
metadata:
  type: project
---

Read-only pass at efa4a73 (v11.0.0-preview.3..HEAD), 12-minute box, no probe run, nothing reported as a finding.

Traced as sound (do not re-trace from scratch):
- RangeSeries date sentinels: ExclusiveInfinity.Lower is memory's load for an exclusive -infinity (0001-01-02), so `before` = 0001-01-01 and Read maps it to the -infinity constant. A finite 0001-01-01 written elsewhere reads the same way, and count(DISTINCT) / ValueBridge DISTINCT fold it. No double count.
- RangeSplit Discrete: overflow is avoided because `more` widens (int to bigint, bigint to numeric), and `next` sits only inside CASE WHEN more.
- RangeSplit Continuous: an empty range gives generate_series(NULL…) with no rows; the step<=0 arm comes first. Instant (FirstValueInDatabase false) raises on -infinity.
- Rewriter: the Stack yields the innermost Where/Select first. A 2-parameter lambda stops the walk, so the query is left as written. Float Split (a double step) and Period stay in memory.
- SetElementSubquery Count: Counted uses the raw element, not the Select projection, which is right because memory Values hold no repeats.

**How to apply:** for the next long-method pass on these files, start with live probes rather than reading. Candidate untested combinations: a timestamptz Split whose step is not whole hours, under a non-UTC session TimeZone, and DecimalRange.Split near 2^96 / 28 scale. See [[audit-2026-12-09-preview-4-differential]].

Round 2 (live, same day): I ran leads 1 and 2.
- Timestamptz Split (DateTimeOffsetRange and InstantRange; ranges across the Berlin changes on 2026-03-29 and 2026-10-25; steps of 25h, 23h, 1h, 90min and 1 day; session zones Berlin, UTC and New_York): 60 questions, all agreed with memory.
- Decimal Split: the only difference was that `[10,11)` with a step of 1/3 at 28 digits raises in SQL while memory rounds. That is documented and intended (docs/efcore.md: "fails too, where memory rounds them"), so it is not a finding.
- Traps: EF1002 is an error on an interpolated `ExecuteSqlRawAsync` (concatenate into a local and suppress the warning). `ImmutableArrayExtensions.Select` inference fails on `.Select` chained after an `await`.
