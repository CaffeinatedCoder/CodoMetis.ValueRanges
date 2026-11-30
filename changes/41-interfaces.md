---
section: Breaking
packages: core, nodatime
---
- Ranges: `IRangeFactory<TRange, T>`, `IRangeSetFactory<TSet, TRange, T>` and `IValueSetFactory<TSet, T>` extend `ISpanFormattable` and `IUtf8SpanFormattable`, with no default, so a range type of your own that implements `IRangeFactory` needs both `TryFormat` methods. Only the shipped types can implement the other two ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#if-you-implement-irangefactory-yourself), [#41](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/41)).
