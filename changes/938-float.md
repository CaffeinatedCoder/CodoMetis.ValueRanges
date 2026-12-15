---
section: Breaking
packages: efcore
---
- EF Core: `ExecuteUpdate` that writes a float range or range set with a finite bound into a JSON column fails (`PostgresException`, `22P02`) while the session's `extra_float_digits` is below 1. PostgreSQL printed it rounded, and the row loaded as other numbers ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-ranges-executeupdate-wrote-into-a-json-column-under-another-datestyle), [#938](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/938)).
