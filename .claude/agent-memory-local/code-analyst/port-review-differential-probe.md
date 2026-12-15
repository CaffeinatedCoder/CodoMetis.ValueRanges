---
name: port-review-differential-probe
description: How to run a 10.x port review's differential against published 10.7.0 and base fast (probe console app, own PG16 container), plus traps hit on 2026-12-15 (PR #1000)
metadata:
  type: project
---

Differential probe recipe that worked (PR #1000 review, 2026-12-15, ~25 min total):
- One console Program.cs, three csproj beside it: PackageReference `CodoMetis.ValueRanges.EFCore.PostgreSQL` 10.7.0 (in the NuGet cache), ProjectReference to the scratch worktree's src (PR head), and the same after `git -C <wt> checkout <base> -- src` (build with `-o out-base`, then restore src). Pin `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.0 in all three; repeat with 10.0.4 for the COALESCE path.
- Own container `docker run -d --name <unique> -p 127.0.0.1:<port>:5432 postgres:16-alpine`; one database per build; `ALTER DATABASE … SET DateStyle/extra_float_digits` for session runs.
- Conversions off: `AppContext.SetSwitch("Npgsql.DisableDateTimeInfinityConversions", true)` first line of Main works.
- Scratch worktree build of the integration test project takes seconds; a single integration class via `--filter ClassName~X` with CI=true + OrbStack DOCKER_HOST runs in ~10 s (Testcontainers).

Traps:
- `float8range` must exist before the data source loads types: create it, then rerun the process.
- A `DateRange` property with `HasColumnType("<domain>")` does not map; use a converter to `NpgsqlRange<DateOnly>` as `LastDateDomainRefusalTests` does.
- `ExecuteSqlRaw` treats `{…}` in jsonb paths as format placeholders: use NpgsqlCommand.
- The analyst hook refuses `git tag --contains` etc. in the caller's checkout; run them with `git -C <literal scratch path>`.
- release/10.x base after 10.7.0 already holds #787/#838 (nullable source into required JSON range refused, even when no row is null); 10.7.0 does not.

Reported on #1000: JsonRangeText float refusal names `RangeSet`2` on 10.x (main file copied, no `Spelled`); YearMonth `RegisterDateType` with conversions on survives every test (low impact). See [[valueranges-port-reviews]] if written later.
