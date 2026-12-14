---
section: Changed answers
packages: efcore, efcore-nodatime
---
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` that copies a date range or range set from one property inside a JSON column into another fails (`22P02`) where the range reaches past the last day. It wrote the copy, and the row no longer loaded. A document ending on `9999-12-31]` is copied as before ([#921](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/921), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
