---
name: audit-2026-12-09-11-0-0-roundtrip-post-preview-3
description: Round-trip lens on 54123b9 (TryFormat #41, #44, #626, #655, #701, #488, #664) - nothing confirmed in 15 min; file-based probe recipe; BC JSON-document lead
metadata:
  type: project
---

Pre-release sweep, round-trip lens, 54123b9 (2026-12-09), 15-minute box. No confirmed findings. Step 1 (cross-version from v11.0.0-preview.3) NOT done: the box ran out on step 2/3.

- Fastest probe: a file-based app (`dotnet run p.cs`) with `#:project <scratch>/src/CodoMetis.ValueRanges.NodaTime/...csproj`, `#:property NoWarn=IL2026;IL3050`. It builds in about 1 min. `ToString(format, provider)` is an explicit interface member, so cast to IFormattable.
- Clean: TryFormat char and UTF-8 forward to the string formatter (SpanLiteral); "" format under de-DE/ar-SA equals ToString; float grammar refuses NaN/Infinity/hex/_/out of range (1e-46 for real); NodaTime BC dates round-trip as literal and JSON (ISO astronomical years, `-9998-01-01`); YearMonthSet extremes round-trip.
- Documented, not a bug: (-infinity,x) daterange loads [0001-01-02,..] and saves back as finite 0001-01-02 (docs/efcore.md ~775).
- Lead not run: PostgresEra rewrites only SQL literals; JSON documents keep ISO `-0005-..`/`0000-..`, which PG refuses (22007/22008, measured). Any SQL cast of a JSON-held NodaTime range or set to daterange/date[] would fail.

Round 2 (same day):
- Cross-version clean: preview.3 literal + STJ JSON of all 43 discovered non-generic types (930 rows) read by HEAD equal, text and JSON byte-identical. Recipe: one body.cs, `#:project` per worktree, write/read jsonl (~2 min each).
- CONFIRMED (reported): JSON-column document keeps ISO `-0005-03-01`; any query that casts out of the document (Contains, ==, even Contains(2025)) fails 22007 on PG16; plain column answers. Probe `live/l.cs` (file-based EF app, `UseValueRangesNodaTime`, ComplexProperty ToJson). First run after `docker run` hits EndOfStream (init restart), so rerun.
