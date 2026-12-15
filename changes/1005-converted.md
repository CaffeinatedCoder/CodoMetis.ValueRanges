---
section: Changed answers
packages: efcore, efcore-nodatime
---
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` throws `InvalidOperationException` before it runs for a converted value, a struct or `NpgsqlRange<DateOnly>` stored as a date range ending on the last day, even in a `CASE` arm no row takes. It was written, and the row no longer loaded ([#910](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/910), [#1005](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1005), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
