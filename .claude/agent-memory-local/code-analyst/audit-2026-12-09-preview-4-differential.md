---
name: audit-2026-12-09-preview-4-differential
description: 2026-12-09 differential sweep of v11.0.0-preview.3..54123b9 translations (Length, ToXxxSet bridges, CreateFiniteStrict, JSON null ExecuteUpdate) — no disagreements; harness notes
metadata:
  type: project
---

Differential lens, 15-minute time box, at 54123b9. No confirmed findings.

- Generic `Diff.Agrees<TEntity,TResult>` helper (Select per row; Where == const and == closure parameter per distinct memory value, restricted to rows memory does not throw on) applied to Length on all 12 translated range types plus the ToInt32/64/Date/LocalDate/YearMonthSet bridges (and .Count). 216 + ~100 comparisons, all agreed. A copy of the probe files was kept in the session scratchpad (they may be gone).
- Harness traps: memory `r.X!.Length` on a NULL column is an NRE and the bridge extension throws ArgumentNullException, so map both to null; an unbounded row makes any whole-table Where over a bridge raise (documented), so filter Where to the ids memory accepted. A `(bool?)set.ToDateSet().Contains(x)` over a NULL column is False in SQL (EF's predicate convention, #350), not a finding.
- NodaTime seeds: LocalDate -9998-01-02 (MinIsoValue+1) and Instant (-9998, …) as an exclusive start raise 22008 on save (documented: NodaTime first date). PG lower limit is 4713 BC.
- CreateFiniteStrict (StrictFiniteIntegrationTests, all discovered types) and JSON null ExecuteUpdate (ExecuteUpdateJsonTests) already have integration coverage; not re-probed within the time box.
- Build + run of a 2-class filter: ~1 min total with `--no-build` after a build; use `--logger "console;verbosity=detailed"` to see stdout of passing tests.
