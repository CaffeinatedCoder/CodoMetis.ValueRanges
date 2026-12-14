---
section: Changed answers
packages: efcore
---
- EF Core: `ExecuteUpdate` tests a value of your own type that a value converter stores as a `Float64Range` or a `Float64Set`, and fails (`PostgresException`, `22P02`) where it holds a `NaN` or an infinity. It wrote the value, and the row no longer loaded ([#856](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/856), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#check-float-values-a-query-computes)).
