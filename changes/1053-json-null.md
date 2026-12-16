---
section: Changed
packages: efcore, efcore-nodatime
---
- EF Core: a JSON document that holds `null` in a required range, range set or value set fails to load with an `InvalidOperationException` that names the type, where it threw a `LiteralFormatException` about an empty string or a bare `NullReferenceException` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/efcore.md#put-a-range-or-set-inside-a-json-column), [#789](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/789), [#1053](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1053)).
