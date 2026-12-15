---
section: Changed answers
packages: efcore
---
- EF Core: `ExecuteUpdate` that writes a float range or range set into a JSON column fails (`22P02`) while `extra_float_digits` is below 1 and a bound would be printed as another number. 10.7.0 stored it rounded, and the row loaded as other numbers ([#938](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/938), [#991](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/991), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#check-ranges-executeupdate-wrote-into-a-json-column-under-another-datestyle)).
