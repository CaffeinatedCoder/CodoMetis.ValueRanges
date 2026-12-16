---
section: Fixed
packages: efcore
---
- EF Core: a part of a `DateTimeRange` or `DateTimeOffsetRange` bound, such as `Year` or `Hour`, and `DateTime.SpecifyKind` or `TimeOnly.FromDateTime` of one, runs in a query, where it threw `UnreachableException` or `InvalidOperationException` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/efcore.md#what-runs-where), [#1054](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1054)).
