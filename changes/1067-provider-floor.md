---
section: Changed
packages: efcore, efcore-nodatime
---
- EF Core: the package requires Npgsql's EF Core provider 10.0.3 or later, and with it EF Core 10.0.4 or later. A project that pins an earlier version gets `NU1605` until it raises the pin ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#move-to-npgsqls-provider-1003-or-later), [#1067](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1067), [#1047](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1047)).
