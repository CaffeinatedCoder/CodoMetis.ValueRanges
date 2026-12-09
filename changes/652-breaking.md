---
section: Breaking
packages: efcore, efcore-nodatime
---
- EF Core: a final `Select` that calls `Any`, `All` or `Count` on a range column's `Split(step)` runs in the database. A lambda that can't run as SQL throws `InvalidOperationException`, and an unbounded range fails with `PostgresException`, as do the steps memory alone can cut ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-questions-about-a-sets-elements-in-a-final-select), [#652](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/652)).
