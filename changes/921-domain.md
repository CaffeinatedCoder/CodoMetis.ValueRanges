---
section: Changed answers
packages: efcore, efcore-nodatime
---
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` refuses a date range past the last day that it writes into a domain over `daterange`, or any column whose mapping writes a range, whatever the column type is called. It was written, and the row no longer loaded. An array of ranges, such as `daterange[]`, is written as before ([#919](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/919), [#921](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/921), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
