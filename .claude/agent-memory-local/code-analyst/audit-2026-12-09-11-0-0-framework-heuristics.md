---
name: audit-2026-12-09-11-0-0-framework-heuristics
description: 2026-12-09 framework-heuristics sweep of #41 span formatting, #488, #149 at 54123b9; ILogger joins range sets as IEnumerable
metadata:
  type: project
---

Framework-heuristics lens, 15-min box, main at 54123b9.

- Reported (Confirmed): Microsoft.Extensions.Logging message templates join any IEnumerable with ", " before
  looking at IFormattable, so every range set (IReadOnlyList<TRange>) logs as `[1,5], [7,10]`, and an empty set
  as nothing, not `{…}`. Predates preview.3 (not a #41 regression). docs/serialization.md lists "logging templates"
  among paths that give the literal. Value sets are not IEnumerable, so unaffected. No issue existed.
- Clean: every BCL span path (`$"{x}"`, alignment, string.Format, string.Create, StringBuilder handlers,
  Utf8.TryWrite, MemoryExtensions.TryWrite, too-small buffers) over all range shapes, range sets and value sets
  under de-DE, th-TH, ar-SA, fa-IR. #41 TryFormat is ToString-and-copy, so parity is by construction.
- Probe home: test/CodoMetis.ValueRanges.AspNetCore.Tests (has the logging framework, links RangeProbes/SetProbes/Reflect);
  build+run of one class ~1-2 min. Not checked: step 4 translator name-arity arms, OpenAPI array heuristic for range sets.

**How to apply:** don't re-sweep the BCL span paths unless SpanLiteral changes; check whether the logging issue was filed.
