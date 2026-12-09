---
section: Breaking
packages: efcore, efcore-nodatime
---
- EF Core: a final `Select` that calls `Any`, `All` or `Count` with a lambda on a range set runs in the database, and a lambda that can't run as SQL throws `InvalidOperationException` where it ran in memory ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-questions-about-a-sets-elements-in-a-final-select), [#94](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/94)).
