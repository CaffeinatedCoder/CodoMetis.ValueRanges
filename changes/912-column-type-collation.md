---
section: Changed answers
packages: efcore
---
- EF Core: a string set compared with a value whose column type declares a collation that may not compare bytes, as in `HasColumnType("text COLLATE \"ci\"")` on a column or on a property of a collection inside a JSON column, throws `InvalidOperationException`, as it does for `UseCollation`. It answered under that collation, `{alice}` containing `ALICE` where memory answers `false` ([#912](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/912), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#check-string-sets-compared-with-a-column-type-that-declares-a-collation)).
