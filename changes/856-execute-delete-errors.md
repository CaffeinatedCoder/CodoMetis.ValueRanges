---
section: Fixed
packages: efcore
---
- EF Core: `ExecuteDelete` over a joined subquery deletes the rows the same query selects when its filter uses a value set's `Union`, `Add`, `Intersect` or `Except`, a range set's `Count` or an empty list of ranges. It failed with `42883` or with `Empty collections are not supported as inline query roots` ([#856](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/856)).
