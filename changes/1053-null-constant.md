---
section: Changed answers
packages: efcore, efcore-nodatime
---
- EF Core: `ExecuteUpdate` refuses `r => null` for a range, range set or value set inside a JSON column that isn't nullable. With Npgsql's provider 10.0.3 and later 10.7.0 wrote JSON `null`, and the rows no longer loaded ([#892](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/892), [#1053](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1053), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#check-executeupdate-setters-that-copy-a-value-that-may-be-null-into-a-json-column)).
