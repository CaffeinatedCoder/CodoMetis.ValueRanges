---
section: Changed answers
packages: efcore
---
- EF Core: `ExecuteUpdate` that copies a float range, range set or set from one property inside a JSON column into another fails (`22P02` or `22003`) where the value holds a `NaN`, an infinity or a number out of range that another tool stored. It wrote the copy, and the row no longer loaded ([#898](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/898), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#check-float-values-a-query-computes)).
