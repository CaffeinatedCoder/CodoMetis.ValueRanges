---
section: Changed answers
packages: efcore
---
- EF Core: `ExecuteDelete` over a joined subquery that compares a string set under a collation that may not compare bytes, as in `Tags.Contains(EF.Functions.Collate(Owner, "case_insensitive"))`, throws `InvalidOperationException`, as the same query does. It deleted the rows the collation matched ([#856](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/856), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#check-executedelete-over-a-joined-query)).
