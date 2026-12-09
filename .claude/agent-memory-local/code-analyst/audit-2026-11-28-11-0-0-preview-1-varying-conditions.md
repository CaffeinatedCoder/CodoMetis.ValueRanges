---
name: audit-2026-11-28-11-0-0-preview-1-varying-conditions
description: Varying-conditions lens at f81ab0a (11.0.0-preview.1, Npgsql 11 GA): ar-SA culture leaks, PGTZ harness noise, run recipe and timings
metadata:
  type: project
---

Reported 2026-11-28 (both also in 10.4.0):
- EF translator `$"... {DateOnly.MaxValue:yyyy-MM-dd}"` in ValueRangesMethodCallTranslator (IsoWeek arms, two sites): ar-SA throws ArgumentOutOfRange at translation, th-TH writes 10542-12-31 into the raise text. EF caches the SQL per shape, so a probe must use a shape not translated before (distinct Take).
- Core RangeArithmetic.Finite interpolates `{moved}` with current culture: DateRange.Shift onto the sentinel throws ArgumentOutOfRange instead of the documented OverflowException under ar-SA.

**How to apply:** ar-SA (UmAlQura, 1900–2077) is the culture that finds these; de-DE/tr-TR ran clean. Grep `$"` messages that interpolate a DateOnly/DateTime without invariant.

Run recipe: integration suite 368 tests ~35 s with Workers=4, build ~3 s incremental; culture via LANG/LC_ALL=ar_SA.UTF-8, session zone via PGTZ (Npgsql reads it). PGTZ=America/St_Johns fails 6 tests that compare PostgreSQL's ::text output (harness noise, not consumer bugs). ar-SA also fails many harness Show()/interval-text helpers — check frames for src/ before reporting.
