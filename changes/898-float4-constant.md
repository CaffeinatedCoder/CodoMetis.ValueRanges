---
section: Fixed
packages: efcore
---
- EF Core: a `float` computed with a constant, as in `r.Ratio.Contains(r.Small + 0)` or `Float32Range.CreateUnboundedEnd(r.Small * 2)`, works for a `Float32Range` in a query and in `ExecuteUpdate`. PostgreSQL computes it as `double precision`, and the query failed with `42883` on finite data ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/efcore.md#float64range-and-the-custom-float8range-type), [#898](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/898)).
