---
section: Fixed
packages: efcore, efcore-nodatime
---
- EF Core: a `GroupBy` that ends the query and is keyed on `Length`, `Clamp` or a bound works when a row has no value there, and groups those rows under `null`. `GroupBy(r => r.Seats.Length).ToListAsync()` threw for a range without an end ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/efcore.md#read-bounds-merge-ranges-and-aggregate), [#1047](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1047)).
