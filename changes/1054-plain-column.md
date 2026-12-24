---
section: Changed answers
packages: efcore, efcore-nodatime
---
- EF Core: a step of a bound compared with the same step of a plain column, `r.Stay.UpperBound()!.Value.AddDays(-1) == r.Day.AddDays(-1)`, no longer matches the row where both hold the first or last value, and a part of a `?:` of a bound and a plain column throws `PostgresException` when the column holds the last value. 10.8.0 answered both ([#1054](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1054), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#check-a-bound-compared-with-a-plain-column-at-the-first-and-last-values)).
