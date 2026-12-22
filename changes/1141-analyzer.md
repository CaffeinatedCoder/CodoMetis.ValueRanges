---
section: Added
packages: efcore-schemakit
---
- EF Core: a lambda in `Overlaps` that SchemaKit can't write as SQL, such as `Overlaps(b => b.Period.Intersect(b.Blocked))`, is a build error on that line (`SK2005`), where it failed when the model was built ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-an-exclusion-constraint), [#1141](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1141)).
