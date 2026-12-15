---
section: Changed answers
packages: efcore, efcore-nodatime
---
- EF Core: `ExecuteUpdate` refuses a JSON property that may be null on some row copied into a required date or float range or range set, as for other range types. 10.7.0 wrote JSON `null`, and the row no longer loaded ([#939](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/939), [#984](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/984), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#check-executeupdate-setters-that-can-write-null-into-a-range-inside-a-json-column)).
