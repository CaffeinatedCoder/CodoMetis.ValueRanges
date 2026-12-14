---
section: Changed answers
packages: efcore
---
- EF Core: a `NaN` or an infinity of the other float type fails the query (`PostgresException`, `22P02`): a `float` that a compiled query, `EF.Parameter` or `EF.Constant` hands to a `double` range or set, or a `double` cast to `float`. It was converted in SQL past the check and matched rows ([#856](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/856), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#check-a-float-of-the-other-type-in-a-float-query)).
