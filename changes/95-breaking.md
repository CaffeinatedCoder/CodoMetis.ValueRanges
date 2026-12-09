---
section: Breaking
packages: efcore, efcore-nodatime
---
- EF Core: a final `Select` that calls `Any`, `All` or `Count` on a value set's `Values` runs in the database. Without a lambda it loaded the set and answered in memory; with one it failed, as it still does for a lambda that can't run as SQL ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-questions-about-a-sets-elements-in-a-final-select), [#95](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/95)).
