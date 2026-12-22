---
section: Changed answers
packages: efcore, efcore-nodatime
---
- EF Core: a query over `Split(step)` of an unbounded range `(,)` your code passes in, with the step from the row, fails as memory does, where it returned `0` or `false`. So does one over the empty range with a step of zero or less ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-split-of-an-unbounded-or-empty-range-your-code-passes-in), [#1146](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1146)).
