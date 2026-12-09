---
name: scratch-and-commands
description: How to build a release/10.x scratch copy and run EF translation probes fast; the scratchpad is shared and gets wiped by other sessions
metadata:
  type: project
---

- release/10.x scratch: `git -C <checkout> archive <sha> | tar -x -C <scratchpad>/<unique-name>`; use a UNIQUE subdir name. On 2026-10-25 another parallel session deleted `scratchpad/wt` mid-run, and a following `cd` failure made a chained command run in the caller's checkout (harmless that time: the checkout's global.json pins an SDK not installed, so dotnet refused).
- **How to apply:** always put scratch work under a unique subdir and pass absolute paths to `dotnet test`, never rely on `cd` succeeding.
- EF translation probes (no DB): `/usr/local/share/dotnet/dotnet test test/CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests --filter "ClassName~X"` from the scratch root; ~1 min incl. build. A single `Dump()` test printing ToQueryString for 20 queries is the fastest way to survey EF heuristics.
- Reported 2026-10-25 (10.3.0 framework-heuristics lens): RangeComparerRewriter (#396) misses an `IComparer<IRange<T>>` — EF translates its Compare as natural order (`WHERE x = @p`).
