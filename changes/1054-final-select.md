---
section: Changed answers
packages: efcore, efcore-nodatime
---
- EF Core: in a final `Select`, `Second` of a `DateTimeOffsetRange` bound and a bound joined to a text with `+` or read with `ToString()` are .NET's. 10.8.0 returned 31 for 30.75 seconds, and PostgreSQL's text, `2026-03-31 12:00:30.75` ([#1054](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1054), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#check-second-and-dates-joined-to-a-text-in-a-final-select)).
