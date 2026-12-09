---
name: audit-2026-12-09-11-0-0-new-checks
description: preview.3..54123b9 new-check lens: #627 last-date refusal is SaveChanges-only, ExecuteUpdate writes the unloadable row (Confirmed)
metadata:
  type: project
---
Run 2026-12-09, lens new-check-vs-invariant, v11.0.0-preview.3..54123b9, 15-min box.

- Reported (Confirmed): #627 `ValueRangesSaveChangesInterceptor` checks only ChangeTracker entries; `ExecuteUpdateAsync(SetProperty(r => r.Day, DateRange [x,9999-12-31]))` with infinity conversions off writes the row, read then throws ArgumentOutOfRangeException. Probe lives in LastDateRefusalTests (InfinityDisabled integration project).
- Leads not run: computed setter in ExecuteUpdate (runtime value, can't be refused statically); lone surrogate in a `json` (not jsonb) column.
- Checked sound: CreateFiniteStrict compares bounds as written (matches PG constructor); interceptor skips JSON-mapped entities/complex types as documented.

**Why:** next sweep of the 11.0.0 line should not re-derive these.
**How to apply:** InfinityDisabled integration probe: build+run one filter took ~2 min with OrbStack DOCKER_HOST; add the probe to an existing test class to reuse its context.
