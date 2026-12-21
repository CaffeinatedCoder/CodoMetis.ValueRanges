---
name: audit-2026-12-21-1120-create-between
description: PR #1122 (#1120 CreateBetween) review 2026-12-21 — no consumer defect; grid has no default(T)/extreme values; outside-repo probe + AOT recipe
metadata:
  type: project
---

PR #1122 (CreateBetween on 13 range types + IRangeFactory virtual static) reviewed 2026-12-21: no consumer defect found.

- Reflection grid 1884 cells (null/low/high/equal/inverted/extremes/NaN/±inf/Julian calendar, 4 flag pairs): 0 diffs vs the switch.
- AOT publish of a generic `TRange.CreateBetween` consumer (core + NodaTime) ran clean, no IL warnings.
- EF: column args throw "could not be translated"; constant args inline `'[2026-01-01,)'::daterange`; captured args become a parameter.
- Seeds: flag drops/swaps/wrong default caught by OptionalBoundsContractTests; "default(T) read as missing" survives (probe bounds have no zero/epoch); breaking the interface default body survives (unreachable, every type declares its own).
- Reported low: float CreateBetween XML lacks the NaN/infinity `<exception>`; one-bound arms report ParamName `Start`/`End` (pre-existing in CreateUnboundedStart/End).

**How to apply:** for later factory reviews, a console project in the scratchpad (outside the repo) with a ProjectReference to the worktree's EF NodaTime satellite runs the grid and `ToQueryString` without Docker; `verdict.sh fast` took ~41 s, filtered conventions runs ~5 s. The checkout-guard hook needs a literal `git -C <path>` even inside a shell function.
