---
section: Changed answers
packages: efcore
---
- EF Core: a `float` constant in a value a query computes for a `Float32Range` or `Float32Set`, as in `r.Lights.Contains(r.Small + 0.1f)`, is sent as `real`, so the database computes it as .NET does. It was computed in `double precision` and could answer one ulp away from memory ([#898](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/898), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#check-float-values-computed-with-a-constant)).
