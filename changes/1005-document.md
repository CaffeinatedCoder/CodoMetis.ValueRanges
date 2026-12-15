---
section: Changed answers
packages: efcore, efcore-nodatime
---
- EF Core: `ExecuteUpdate` that copies a JSON document, a part of one or one property inside it fails (`22P02`) where a float range or set there holds what no float holds: `1E+400`, `0x1p4`, a word, a NULL in a set, JSON `null` at a required property. It wrote the copy, and the row no longer loaded ([#972](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/972), [#1005](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1005), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#check-float-values-a-query-computes)).
