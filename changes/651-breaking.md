---
section: Breaking
packages: efcore, efcore-nodatime
---
- EF Core: a final `Select` that calls `Any`, `All` or `Count` on a range column's `Values()` runs in the database. A lambda that can't run as SQL throws `InvalidOperationException`, and an unbounded range fails with `PostgresException` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-questions-about-a-sets-elements-in-a-final-select), [#651](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/651)).
