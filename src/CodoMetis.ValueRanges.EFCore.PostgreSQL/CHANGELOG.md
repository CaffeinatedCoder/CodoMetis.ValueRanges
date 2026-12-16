# Changelog — CodoMetis.ValueRanges.EFCore.PostgreSQL

The changes that affect the EF Core (Npgsql) package. The [root changelog](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/CHANGELOG.md)
covers all five packages, which share one version number and release together.

## [11.0.0]

No change in this package.

## [11.0.0-preview.5] — 2026-12-12

One query throws where it ran in the database: [Migration from v10.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v10x).

### Breaking

- EF Core: a `Float32Range.Length` compared with a `double` `NaN`, inlined or as a parameter, throws `ArgumentException`, as one compared with `float.NaN` does. Through the conversion to `double` it ran in SQL, where `NaN` sorts above every number, and matched every row ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-float32rangelength-compared-with-a-double-nan), [#734](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/734)).

### Fixed

- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` checks only the properties a modified entity writes for a date range ending on the last day. An attached entity holding one in a property that wasn't modified threw, though EF Core doesn't write that column ([#733](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/733)).
- EF Core: a `null` test of `ToDateSet()` and its siblings over a nullable column builds the list, alone or beside other conditions, so a range set with an unbounded range fails with `Cannot enumerate`, as memory throws. The test read only the column and answered. Over a required column EF Core still answers it with a constant ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#list-the-values-of-a-range-set-with-toint32set), [#736](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/736)).
- EF Core: `LongCount` over a value set's `Values`, a range set, a range's `Values()` or its `Split(step)` reads `count(*)` as the `bigint` it is, where it cast the count to `integer` and raised past 2,147,483,647 elements ([#739](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/739)).
- EF Core: a question over `Split(step)` whose `TimeSpan` or `Duration` step is an `interval` or `time` read from the row, `b.Opening.Split(b.Opening.Length!.Value).Any()`, runs as SQL. In a filter it didn't translate, and inside a range set's question PostgreSQL refused it. A step column stored another way throws `InvalidOperationException` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#740](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/740)).
- EF Core: a question over a value set's `Values`, a range set, a range's `Values()` or its `Split(step)` named with query syntax's `let` (`let codes = b.Codes.Values where codes.Any(…)`) runs as SQL, as the direct question does, where it didn't translate ([#741](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/741)).
- EF Core: a question over `Split(step)` of a `DateTimeRange` or `DateTimeOffsetRange` holding only `MinValue`, stored `[-infinity,-infinity]`, sees the one piece memory cuts, where it saw none ([#742](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/742)).
- EF Core: a question over the `Values` of a decimal or float set sees the first copy of each value, as the set loads. Over a column another tool wrote `{1.0,1.00}`, a lambda that reads the scale (`v.ToString() == "1.00"`) matched the second copy, which the loaded set doesn't have ([#743](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/743)).
- EF Core: `Split(step)` of a `DecimalRange` in a question answers where a step lands exactly on the range's end, which it refused, and refuses a range where `decimal` rounds `n × step`, where it answered with boundaries memory doesn't have ([#744](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/744)).
- Docs: a question over a date range's `Values()` sees the first and last date as `-infinity` and `infinity`. A lambda reading their `Day`, `Month`, `DayOfWeek` or `DayOfYear` counts them out in the database, `Year` fails the query (`22003`), and `==` agrees with memory ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#730](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/730)).
- Docs: scaling a `TimeSpan` length by a number in a query, as in `Length!.Value / 2` or a `Split` step built from it, throws (`InvalidCastException`), because Npgsql gives the number the `interval` mapping ([npgsql/efcore.pg#4189](https://github.com/npgsql/efcore.pg/issues/4189)). Move the number to the other side of a comparison, or add and subtract a `TimeSpan`, which runs as SQL ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#771](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/771)).

## [11.0.0-preview.4] — 2026-12-09

Some questions in a final `Select` now run in the database, and some writes throw with infinity conversions off: [Migration from v10.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v10x).

### Breaking

- EF Core: a final `Select` that calls `Any`, `All` or `Count` on a range set runs in the database. Without a lambda it loaded the set and answered in memory; with one it failed, as it still does for a lambda that can't run as SQL ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-questions-about-a-sets-elements-in-a-final-select), [#94](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/94)).
- EF Core: a final `Select` that calls `Any`, `All` or `Count` on a value set's `Values` runs in the database. Without a lambda it loaded the set and answered in memory; with one it failed, as it still does for a lambda that can't run as SQL ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-questions-about-a-sets-elements-in-a-final-select), [#95](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/95)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` refuses a `DateRange`, `LocalDateRange` or `YearMonthRange` that ends inclusively on the last day its type holds, and a range set holding one, with `InvalidOperationException`. The row was saved and never loaded again, because PostgreSQL stores that end as 10000-01-01 ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off), [#627](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/627)).
- EF Core: `ToInt32Set()`, `ToInt64Set()`, `ToDateSet()`, `ToLocalDateSet()` and `ToYearMonthSet()` run in the database, so a filter over them translates, and a final `Select` of them runs there too. A range set with an unbounded range fails with a `PostgresException` where it threw `NotSupportedException`. Call `AsEnumerable()` first for the in-memory answer ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#list-the-values-of-a-range-set-with-toint32set), [#650](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/650), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-a-final-select-of-toint32set-and-its-siblings)).
- EF Core: a final `Select` that calls `Any`, `All` or `Count` on a range column's `Values()` runs in the database. A lambda that can't run as SQL throws `InvalidOperationException`, and an unbounded range fails with `PostgresException` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-questions-about-a-sets-elements-in-a-final-select), [#651](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/651)).
- EF Core: a final `Select` that calls `Any`, `All` or `Count` on a range column's `Split(step)` runs in the database. A lambda that can't run as SQL throws `InvalidOperationException`, and an unbounded range fails with `PostgresException`, as do the steps memory alone can cut ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-questions-about-a-sets-elements-in-a-final-select), [#652](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/652)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` refuses a `DateRange`, `LocalDateRange` or `YearMonthRange` that ends inclusively on the last day its type holds, and a range set holding one, as `SaveChanges` does, with `InvalidOperationException` and the row unchanged. It wrote the row, which never loaded again ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off), [#710](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/710)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` also refuses a date range ending inclusively on the last day when it sets a property inside a JSON column or writes it through a condition. Inside a JSON column it wrote `10000-01-01` into the document, which then never loaded ([#731](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/731)).

### Added

- EF Core: `Any`, `All`, `Count` and `LongCount` over a range set's ranges, with or without a lambda and after `Where`, run as SQL over `unnest`. A lambda that can't run as SQL throws a message that says how to ask the question in memory: select the set, and ask it after `AsEnumerable()` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#94](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/94)).
- EF Core: `Any`, `All`, `Count` and `LongCount` over a value set's `Values`, with or without a lambda and after `Where` and `Select`, run as SQL over `unnest`. A lambda that can't run as SQL throws a message that says how to ask the question in memory: select the set, and ask it after `AsEnumerable()` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#95](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/95)).
- EF Core: `ExecuteUpdate` sets a nullable range, range set or value set inside a JSON column to `null`, writing JSON `null` as `SaveChanges` does. It failed with `42804` or was refused. On a property that isn't nullable it is refused ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#put-a-range-or-set-inside-a-json-column), [#327](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/327), [#72](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/72)).
- EF Core: `CreateFiniteStrict()` over columns translates to the range constructor without `CreateFinite()`'s guard, so a row whose start is after its end raises `22000`, as memory throws. Over a NULL element the range is NULL ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#query-ranges-with-linq), [#429](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/429)).
- EF Core: a wrapper set column whose element implements `IStoredValueRebuild<TSelf, TPrimitive>` over its family's primitive is read, checked on write and bound through `FromStored`, without the element's rules. A set inside a JSON column still runs `Parse` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md#load-stored-values-after-a-rule-tightens), [#488](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/488)).
- EF Core: `Any`, `All`, `Count` and `LongCount` over `Values()` and `Values(step)` of a discrete range column, with or without a lambda, run as SQL over `generate_series`. An unbounded range or a step of zero or less fails the query ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#651](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/651)).
- EF Core: `Any`, `All`, `Count` and `LongCount` over `Split(step)` of a range column, with or without a lambda, run as SQL over `generate_series`, one row per piece, on `Int32Range`, `Int64Range`, `DecimalRange`, `DateRange`, `YearMonthRange`, `TimeRange`, `DateTimeRange`, `DateTimeOffsetRange` and `InstantRange`. `Split` by a function or a `Period`, and on `Float64Range` and `Float32Range`, runs in memory ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#652](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/652)).
- EF Core: `Length` on `TimeRange` and `DecimalRange` runs as SQL, so a query can filter and sort by how long a window is or how wide a price band is. A `DecimalRange` length is rounded in the database to the digits a `decimal` holds, as .NET's subtraction rounds it, and is `null` where that subtraction overflows ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#669](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/669)).
- EF Core: `Length` on `DateTimeRange`, `DateTimeOffsetRange` and the NodaTime `InstantRange` runs as SQL, so a query can filter and sort by how long a booking is. A range with a bound at `infinity` or `-infinity` measures `null` in the database as it does in memory ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#684](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/684)).
- EF Core: `Length` on `DateRange` and the NodaTime `LocalDateRange` runs as SQL, so a query can filter and sort by how many days a range covers. A range with a bound at `infinity` or `-infinity`, or one that loads as starting on 0001-01-02 or ending on 9999-12-30, measures `null` in the database as it does in memory ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#689](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/689)).
- EF Core: `Length` on the NodaTime `YearMonthRange` runs as SQL, so a query can filter and sort by how many months a range covers. A range that starts at `-infinity` or ends in 9999-12 measures `null` in the database as in memory, and so does a row that isn't month-aligned ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#691](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/691)).
- EF Core: `Length` on `Float64Range` and `Float32Range` runs as SQL, so a query can filter and sort by how wide a band is. The database returns memory's `double` or `float` bit for bit, and `Infinity` where the difference overflows, where PostgreSQL fails with an overflow error. A query that compares a float length with `NaN` throws ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#693](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/693)).

### Fixed

- EF Core: a NodaTime date or timestamp in year 0 or earlier inside a JSON column is written in PostgreSQL's era form, `0006-03-01 BC`. With the ISO text, every query casting out of the document failed with `22007` or `22008`, on every row. Documents 10.x wrote still load; rewrite them for queries ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rewrite-json-documents-that-hold-a-nodatime-date-before-year-1), [#712](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/712)).
- EF Core: a question over a range's `Values()` or `Split(step)` whose lambda can't run as SQL throws the plugin's `InvalidOperationException`, not "No coercion operator". The message and the guide now say to select the set and ask after `AsEnumerable()`: their advice, `ToArray()` before the operator, failed too ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#729](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/729)).
- EF Core: `ExecuteUpdate` refuses a `null` written through a condition (`r => r.Id > 0 ? null : r.Doc.Period`) into a range or range set inside a JSON column that isn't nullable, as it refuses a `null` constant. It wrote JSON `null`, and the row no longer loaded ([#732](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/732)).

## [11.0.0-preview.3] — 2026-11-30

### Fixed

- Docs: the EF Core packages say that a compiled model works with every type and that its Native AOT form (`--nativeaot`, and `--precompile-queries`, which needs it) does not, with the error it fails with ([Use a compiled model](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#use-a-compiled-model), [#209](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/209)).
- EF Core: a set built inline in a query from an array, `Int32Set.From(new[] { 1, 2 })`, translates as the set it builds. Since C# 14 that call takes a span, and EF Core threw while evaluating it. An array of captured variables is refused with what to write instead ([#583](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/583)).
- EF Core: a range set column projected as `IReadOnlyList<TRange>`, `IReadOnlyCollection<TRange>`, `IEnumerable<TRange>` or `IRangeSet<TRange, T>`, by a cast or a DTO member of that type, loads the set. It failed on the server with `42846: cannot cast type datemultirange to daterange[]` ([#585](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/585)).

## [11.0.0-preview.2] — 2026-11-30

The property type of a multirange column was renamed, and some queries and stored string sets answer differently: [Migration from v10.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v10x).

### Breaking

- EF Core: a multirange column is mapped from the range's own set type, `DateRangeSet` where it was `RangeSet<DateRange, DateOnly>`. Rename the property types. Migrations and the model snapshot need no change, since they name the provider type. Column types and SQL are unchanged, so no new migration follows ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rename-rangesettrange-t-to-the-ranges-own-set-type)).
- EF Core: a final `Select` of `ToRangeSet()` runs in the database, where it ran in memory and returned the range set. A set holding `int.MaxValue` or `long.MaxValue` fails there with `integer out of range`, and a few results at a date type's ends don't load or count one range more. Call `AsEnumerable()` first for the in-memory answer ([#487](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/487), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-a-final-select-of-torangeset-at-the-ends-of-a-domain)).
- EF Core: a `StringSet` or `StringSet<TElement>` row that 10.x stored with an emoji beside a character from U+E000 to U+FFFF is in the old order, in a `text[]` column and inside a JSON column. Until you rewrite it, `==` against a set built in 11.0.0 is `false` in the database. One `UPDATE` for each rewrites those rows ([#479](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/479), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rewrite-stored-string-sets-that-are-in-the-old-order)).

### Added

- EF Core: `ToRangeSet()` on `Int32Set`, `Int64Set` and `DateSet` runs as SQL, so a set column can go under the range operators, as in `b.Days.ToRangeSet().IsContainedBy(b.Stay)` ([Ask a range question of a set](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#ask-a-range-question-of-a-set-with-torangeset)).
- EF Core: `Union`, `Add`, `Intersect` and `Except` on `StringSet` and `StringSet<TElement>` give the deduplicated, sorted set in SQL, sorted by `convert_to(x, 'UTF8')`. So `GroupBy`, `Distinct`, `OrderBy`, a `Union` of queries, `Contains` over several sets and an `ExecuteUpdate` value run over one, where they threw ([Combine sets with `Union`](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#combine-sets-with-union)).
- EF Core: the package is tested beside `CodoMetis.EFCore.SchemaKit.PostgreSQL` 11.0.0-preview.3, the EF Core 11 successor of `EFCore.ComplexIndexes`. Its exclusion constraints and GiST indexes work over a `DateRange`, a range set and a `TimeRange` column, declared with `WithUncheckedOperator(x => x.Period, "&&")` ([Reject overlapping rows with an exclusion constraint](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-an-exclusion-constraint)).

### Fixed

- EF Core: `migrations add` works a second time for a model with a `TimeRange`, `Float64Range` or `Float32Range` column, or a range set of one. It failed with a `NullReferenceException`, because nothing mapped the `NpgsqlRange<T>` property a snapshot records for a custom range type. `MapRange` is no longer needed ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#use-migrations-with-a-custom-range-type), [#561](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/561)).
- EF Core: `DateRange.IsoWeek` over a column translates under every culture. Under `ar-SA` translation threw `ArgumentOutOfRangeException`, and under `th-TH` the message the SQL raises named the year 10542. EF Core caches the SQL, so the first culture to translate a query decided its text ([#552](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/552)).

## [11.0.0-preview.1] — 2026-11-28

The first preview of the 11 line: the same public API as 10.4.0, on .NET 11, EF Core 11 and Npgsql 11. The 10.x line stays on .NET 10.

### Breaking

- Targets `net11.0` and references EF Core 11.0.0 and `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0, which brings the Npgsql 11 driver. PostgreSQL 16 or later, as in 10.x.
- EF Core: `EFCore.ComplexIndexes.PostgreSQL` 5.x stays on EF Core 10 and can't be installed beside the 11 packages. Its successor, `CodoMetis.EFCore.SchemaKit.PostgreSQL`, is a preview and not tested beside this package yet ([#333](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/333)). Until then, stay on 10.x for exclusion constraints or add them with explicit SQL. Temporal keys are Npgsql's own on EF Core 11 ([Exclusion constraints](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-an-exclusion-constraint)).
- EF Core: `LowerBound()` and `UpperBound()` in a query are `NULL` for an empty range or set and on an unbounded side, as in memory. So `== null` selects those rows, where it selected none on a required column, and `?? fallback` returns the fallback, where the row was missing ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-bound-comparisons-with-null-in-queries)).
- EF Core: a range, multirange or value set predicate over a NULL column is `false`, so its negation keeps the row, as EF Core does for `string` and `string[]`. `!b.Period.Overlaps(p)` dropped the NULL rows, and a projected predicate threw ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-predicates-over-a-null-range-or-a-null-column)).
- EF Core: `Contains(T)` on a range or multirange is `false` in a query when the element is NULL: a column of a missing child in an outer join, or a nullable column read with `.Value`. Its negation dropped the row, and a projection threw ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-predicates-over-a-null-range-or-a-null-column)).
- EF Core: `CreateFinite`, `CreateUnboundedStart` and `CreateUnboundedEnd` over a NULL element are NULL in a query, as EF Core's own `AddDays` is. They built `empty` or `(,)`, so `Contains(v)` selected a row without the element ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-predicates-over-a-null-range-or-a-null-column)).
- EF Core: a value set `Union` with a NULL set, or `Remove` with a NULL set or element, is NULL in a query, as `Where(… == null)` already said. A `Select` loaded the other set instead, for a nullable column, a missing outer-join child or a `null` parameter ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-value-set-union-and-remove-over-null-in-queries)).
- EF Core: any `Compare(x, y)` over ranges or sets, `RangeLowerBoundComparer.Compare` and every other `IComparer` included, runs in memory only in a query, as the method called. A filter or an ordering fails translation. In SQL it compared in the range order, so `Compare(r.Period, p) == 0` missed rows with the same lower bound ([#464](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/464), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#move-rangelowerboundcomparer-out-of-queries)).
- EF Core: a `StringSet` or `StringSet<TElement>` property with a collation that may not compare bytes throws when the model is built, and so does `EF.Functions.Collate` over one in a query. Under a case-insensitive collation, `Contains("a")` matched `{A}` and `Remove("a")` deleted `A`, unlike in memory ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-string-set-columns-with-a-collation)).
- EF Core: a query that compares a `StringSet` or `StringSet<TElement>` with a value whose column has a collation that may not compare bytes, or with `EF.Functions.Collate(value, …)` under one, throws and names the collation. PostgreSQL compares under the collation of either side, so `Contains(g.Owner)` matched `{A}` for `"a"` on a case-insensitive `Owner`, and `Remove(g.Owner)` in `ExecuteUpdate` deleted `A` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-string-set-columns-with-a-collation)).
- EF Core: on a `DateRange` and its multirange, `LowerBound()`, `UpperBound()`, `LowerBoundInclusive()` and `Clamp` read an exclusive `infinity` or `-infinity` one day inside in a query, as the row loads. On `[2026-01-01,infinity)`, which another tool or the database's own `Except` writes, `UpperBound()` returned 9999-12-31 where memory gives 9999-12-30, and on `(-infinity,2026-01-01)` `LowerBound()` returned 0001-01-01 and `LowerBoundInclusive()` `false` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-date-bounds-at-an-exclusive-infinity-in-queries)).

### Added

- EF Core: Npgsql 11's own temporal keys accept the range and multirange columns this package maps. `HasKey(…).WithoutOverlaps()` and `WithPeriod()` foreign keys work over a `DateRange`, a `TimeRange` or a `RangeSet`, on PostgreSQL 18 with `SetPostgresVersion(18, 0)` ([Temporal keys](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-npgsqls-temporal-keys-postgresql-18)).
- EF Core: `Length` on `Int32Range` and `Int64Range` runs as SQL, so a query can filter and sort by it. It counts the integers as memory does: 0 for the empty range, and `null` for an unbounded side or, on `Int64Range`, a count larger than `long.MaxValue` ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `Clamp` on `Int32Range`, `Int64Range` and `DecimalRange` runs as SQL, so a query can filter and sort by the clamped value. It answers as memory does: the value inside the range, otherwise the bound it passes, and `null` for the empty range or a `null` range or value ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `Clamp` runs as SQL on every range type, no longer only on `Int32Range`, `Int64Range` and `DecimalRange`, and answers as memory does, at the extremes too. A `DateTime` stored as `timestamp with time zone` against a `DateTimeRange` runs in memory, because PostgreSQL would compare them through the session's time zone ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `DateRange.Month`, `Quarter`, `Year` and `IsoWeek` run as SQL when they read a column, so `DateRange.Month(b.Day)` works in a `Where` and an `OrderBy`. They build the range memory builds, the extremes included, and an argument memory rejects fails in PostgreSQL too. The NodaTime forms stay in memory ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `Union`, `Add`, `Intersect` and `Except` on value sets run as SQL for every set type except `StringSet` and `StringSet<TElement>`. They give the deduplicated, sorted set memory gives, so a query can compare, count, group by and store the result ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: on `StringSet` and `StringSet<TElement>`, `Intersect`, `Except` and `Add` run as SQL, left unsorted, where order and repeats don't change the answer. `Count` over them and over `Union` counts the distinct elements, and `==` and `!=` compare by mutual containment. Ordering, grouping and storing one still throw ([Combine sets with Union](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#combine-sets-with-union)).
- EF Core: `Count` on a `RangeSet` runs as SQL, so a query can filter and sort by how many separate ranges a multirange holds. It counts the ranges memory holds, and a `null` multirange gives `null`. Near the element type's extremes, a multirange the database computes can count one range more ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).

### Changed

- EF Core: an `ExecuteUpdate` that sets a nullable value set inside a JSON column to a value that may be null is refused for the JSON array alone; Npgsql 11 writes the null outcome as JSON null, so the message no longer names a whole-document NULL ([JSON columns](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#put-a-range-or-set-inside-a-json-column)).
- EF Core: an empty captured list of ranges or sets reads no rows through EF Core 11's own `SELECT … WHERE FALSE`; the SQL differs from 10.x, the answers do not ([Captured lists](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#match-a-column-against-a-list-of-sets)).
- Docs: each package's Project website link on NuGet opens the [documentation site](https://caffeinatedcoder.github.io/CodoMetis.ValueRanges/), and its README links the site and the [walkthrough](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/walkthrough.md).
- Docs: a value set over your own element type, other than `StringSet<TElement>`, needs a `CompareTo` that orders values as the underlying type does, because the database sorts the underlying values ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md#how-your-element-types-sort-and-serialize)).
- Packaging: a package's release notes on nuget.org and in Visual Studio are its version's section of its changelog, in plain text, ending with a link to the changelog at the version's tag, where they were a link to the latest changelog ([Changelog](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/CHANGELOG.md)).

### Fixed

- Docs: [What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), the READMEs and the XML docs give each in-memory operation's real reason. `Shift` and `Expand` keep a bound at `infinity`, so that reason was stale. `Length`, `Values`, `Split`, the bridge conversions and `Clamp` would take composed SQL, not a missing operator. In-memory operations run in the final `Select` only.
- Docs: the [What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where) tables list every public member a query can call. `Equals` runs as `=`. `Values` on a value set, `Count` and the indexer on a `RangeSet`, `From`, `Parse`, the NodaTime conversions, `ToString`, `GetHashCode` and `GetEnumerator` run in memory.
- Docs: an ordering by `LowerBound()` or `UpperBound()` puts the empty rows and those without that bound where PostgreSQL puts NULLs, last ascending and first descending, also on a required column. A `!= null` key in front sorts them as memory does ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#read-bounds-merge-ranges-and-aggregate)).
- EF Core: an empty captured list of ranges or sets keeps EF Core's ordering column (`_ord`, behind `FirstOrDefault` over the list) an integer, as it is when the list has elements. It was cast to the range or set type. No answer changed, but comparing that column with an integer would have failed for the empty list ([Captured lists](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#match-a-column-against-a-list-of-sets)).

## [10.8.0] — 2026-12-16

Some calls answer differently: [Changed answers in 10.8.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#changed-answers-in-1080).

### Changed answers

- EF Core: `ExecuteUpdate` refuses a value that can be `null` on some row, such as a nullable column or a nullable property of the document, copied into a range, multirange or value set inside a JSON column that isn't nullable. On Npgsql's provider 10.0.3 and later it wrote JSON `null`, and the row no longer loaded ([#838](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/838), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#changed-answers-in-1080)).
- EF Core: a `NaN` or an infinity that a query computes and passes to a float range, multirange or set, as in `r.Score.Contains(r.Reading + offset)`, fails the query (`PostgresException`, `22P02`). It ran in SQL, and `ExecuteUpdate` stored it in rows that no longer loaded ([#847](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/847), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#changed-answers-in-1080)).
- EF Core: `ExecuteUpdate` tests a value of your own type that a value converter stores as a `Float64Range` or a `Float64Set`, and fails (`PostgresException`, `22P02`) where it holds a `NaN` or an infinity. It wrote the value, and the row no longer loaded ([#856](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/856), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-float-values-a-query-computes)).
- EF Core: `ExecuteDelete` over a joined subquery that compares a string set under a collation that may not compare bytes, as in `Tags.Contains(EF.Functions.Collate(Owner, "case_insensitive"))`, throws `InvalidOperationException`, as the same query does. It deleted the rows the collation matched ([#856](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/856), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-executedelete-over-a-joined-query)).
- EF Core: a `NaN` or an infinity of the other float type fails the query (`PostgresException`, `22P02`): a `float` that a compiled query, `EF.Parameter` or `EF.Constant` hands to a `double` range or set, or a `double` cast to `float`. It was converted in SQL past the check and matched rows ([#856](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/856), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-a-float-of-the-other-type-in-a-float-query)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` and `ExecuteUpdate` refuse a `DateRange`, `LocalDateRange` or `YearMonthRange` that ends inclusively on the last day its type holds, a range set holding one, or a value of your own type that a value converter stores as either, with `InvalidOperationException`. PostgreSQL stored that end as 10000-01-01, and the row never loaded again ([#866](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/866), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: with that switch set, `ExecuteUpdate` refuses such a value wherever a setter writes it, also inside a JSON column, and a range it builds in SQL that ends on the last day or starts after it fails the statement (`PostgresException`, `22P02`), the row unchanged ([#866](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/866), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` and `ExecuteUpdate` refuse a value of your own type that a value converter writes as Npgsql's `NpgsqlRange<DateOnly>`, or an array of it into a multirange column, ending on the last day. It was stored past 9999-12-31, and the row no longer loaded ([#891](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/891), [#921](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/921), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: `ExecuteUpdate` that copies a float range, range set or set from one property inside a JSON column into another fails (`22P02` or `22003`) where the value holds a `NaN`, an infinity or a number out of range that another tool stored. It wrote the copy, and the row no longer loaded ([#898](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/898), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-float-values-a-query-computes)).
- EF Core: a `float` constant in a value a query computes for a `Float32Range` or `Float32Set`, as in `r.Lights.Contains(r.Small + 0.1f)`, is sent as `real`, so the database computes it as .NET does. It was computed in `double precision` and could answer one ulp away from memory ([#898](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/898), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-float-values-computed-with-a-constant)).
- EF Core: a string set compared with a value whose column type declares a collation that may not compare bytes, as in `HasColumnType("text COLLATE \"ci\"")` on a column or on a property of a collection inside a JSON column, throws `InvalidOperationException`, as it does for `UseCollation`. It answered under it, `{alice}` containing `ALICE` where memory answers `false` ([#912](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/912), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-string-sets-compared-with-a-column-type-that-declares-a-collation)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` refuses a date range past the last day that it writes into a domain over `daterange`, or any column whose mapping writes a range, whatever the column type is called. It was written, and the row no longer loaded. ([#919](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/919), [#921](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/921), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` that copies a date range or range set from one property inside a JSON column into another fails (`22P02`) where the range reaches past the last day. It wrote the copy, and the row no longer loaded. A document ending on `9999-12-31]` is copied as before ([#921](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/921), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: `ExecuteUpdate` that copies a JSON document, or a part of one, whole fails (`22P02`) where a float range, range set or set inside it holds a `NaN` or an infinity, or, with `Npgsql.DisableDateTimeInfinityConversions` set, a date range reaches past the last day. It wrote the copy, and the row no longer loaded ([#920](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/920), [#979](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/979), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-float-values-a-query-computes)).
- EF Core: `ExecuteUpdate` refuses a JSON property that may be null on some row copied into a required date or float range or range set, as for other range types. 10.7.0 wrote JSON `null`, and the row no longer loaded ([#939](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/939), [#984](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/984), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-executeupdate-setters-that-can-write-null-into-a-range-inside-a-json-column)).
- EF Core: with Npgsql's infinity conversions on, `ExecuteUpdate` that computes a date range or range set in SQL ending inclusively on the last day, such as from `r.Last.AddDays(1)`, or starting after it, fails (`22P02`). 10.7.0 stored `[2026-01-01,10000-01-01)`, and the row no longer loaded ([#939](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/939), [#984](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/984), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-a-statement-computes-before-the-last-day)).
- EF Core: a `float` written with `EF.Constant`, or handed to a `Float64Range`, a float range set or a `Float64Set`, as in `r.Score.Contains(r.Small + 0.1f)`, is computed in `real`, as .NET does. 10.7.0 computed it in `double precision` and could miss the value memory computes ([#927](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/927), [#985](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/985), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-float-values-computed-with-a-constant)).
- EF Core: `ExecuteUpdate` that writes a float range or range set into a JSON column fails (`22P02`) while `extra_float_digits` is below 1 and a bound would be printed as another number. 10.7.0 stored it rounded, and the row loaded as other numbers ([#938](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/938), [#991](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/991), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-ranges-executeupdate-wrote-into-a-json-column-under-another-datestyle)).
- EF Core: `ExecuteUpdate` stores a date or timestamp range or range set inside a JSON column as PostgreSQL prints it under `DateStyle = ISO` and `TimeZone = UTC`, whatever the database or role declares. 10.7.0 stored `[02.01.2026,05.03.2026)` under `German, DMY`, and the row no longer loaded ([#938](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/938), [#991](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/991), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-ranges-executeupdate-wrote-into-a-json-column-under-another-datestyle)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` throws `InvalidOperationException` before it runs for a converted value, a struct or `NpgsqlRange<DateOnly>` stored as a date range ending on the last day, even in a `CASE` arm no row takes. It was written, and the row no longer loaded ([#910](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/910), [#1005](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1005), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: `ExecuteUpdate` that copies a JSON document, a part of one or one property inside it fails (`22P02`) where a float range or set there holds what no float holds: `1E+400`, `0x1p4`, a word, a NULL in a set, JSON `null` at a required property. It wrote the copy, and the row no longer loaded ([#972](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/972), [#1005](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1005), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-float-values-a-query-computes)).
- EF Core: `dotnet ef migrations remove` works for a `TimeRange`, `Float64Range`, `Float32Range` or a `RangeSet` of them inside a `ToJson()` document, with or without `MapRange`. It failed half-way after it had deleted the migration's files, and the next migration was empty, silently. With `MapRange` left in and a `RangeSet` in the document, `Database.Migrate()` threw ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-migrations-of-a-custom-range-in-a-json-column), [#1023](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1023)).
- EF Core: a bound works as a join key and in `Equals`. `Where(r => r.Ints.LowerBound()!.Value.Equals(r.Number))` found no rows in 10.7.0, and a `Join` keyed on a bound threw `InvalidOperationException`. `Average` over the lower bound of an `Int32Range` is not cut to a whole number, and `ToString()` on most bounds is PostgreSQL's text ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-equals-on-a-bound-in-queries), [#1047](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1047)).
- EF Core: a string set compared with a collated value read from a list written in the query, `new[] { g.Owner }.Any(n => g.Members.Contains(n))`, a collated array column, or a table-valued function mapped to one column throws `InvalidOperationException`. It answered as the collation compares, `{A, b}` containing `a` ([#1049](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1049), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-string-sets-compared-with-a-collated-value-from-a-list)).
- EF Core: an `ExecuteDelete` over a `Take` or an optional navigation, and a query for the first row of a filtered collection, throw `InvalidOperationException` where they compare a string set with a collated value. They ran, and deleted or returned the rows the collation matches ([#1060](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1060), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-string-sets-compared-with-a-collated-value-from-a-list)).
- EF Core: both refuse a deterministic collation too, such as `UseCollation("en-x-icu")`, where the query answered as memory does, because a direct comparison with such a column already throws ([#1049](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1049), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-string-sets-compared-with-a-collated-value-from-a-list)).
- EF Core: a range or set compared with a column whose value converter changes the value throws `InvalidOperationException`. With money kept in cents, `Prices.Contains(r.Amount)` compared 125 where memory compares 1.25, and `ExecuteUpdate` stored such a value. EF Core's own conversions, and a converter that keeps the value, still work ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-value-converters-on-columns-you-compare-with-a-range-or-set), [#1050](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1050)).
- EF Core: a `float` sum such as `r.Small + 0.1f` that reaches a float range or set through a subquery, a list, a `Concat` or a `GroupBy` key is computed in `real`, as .NET does. It ran in `double precision` and could miss the value; through a `Concat` or a `GroupBy` key a `Float32Range` failed (`42883`) ([#1051](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1051), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-float-values-computed-with-a-constant)).
- EF Core: the rest of a statement that asks such a question computes `float` as .NET does too: its other comparisons, `Sum`, `(int)x`, conversions to `decimal` and what `ExecuteUpdate` stores. A result that overflows a `float` fails with `22003` ([#1051](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1051), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-float-values-computed-with-a-constant)).
- EF Core: `ExecuteUpdate` tests each range of an array of ranges or range sets it copies, in a column or inside a JSON document, and fails (`22P02`) when one wouldn't load. 10.7.0 wrote the array, and the row no longer loaded ([#976](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/976), [#1052](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1052), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-a-statement-computes-before-the-last-day)).
- EF Core: `SaveChanges` and `ExecuteUpdate` refuse Npgsql's `NpgsqlRange<DateTime>` in a `daterange` column when it ends inclusively on 9999-12-31 or starts exclusively on it, unless that bound is `DateTime.MaxValue` and infinity conversions are on. 10.7.0 saved it, and the row no longer loaded ([#976](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/976), [#1052](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1052), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-a-statement-computes-before-the-last-day)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` and `ExecuteUpdate` refuse Npgsql's `NpgsqlRange<DateOnly>` and `NpgsqlRange<LocalDate>` when they start after the last day, `(9999-12-31,)`. 10.7.0 saved `[10000-01-01,)`, and the row no longer loaded ([#1015](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1015), [#1052](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1052), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: `ExecuteUpdate` fails (`22P02`) when a `DateRange` or `RangeSet<DateRange, DateOnly>` it computes or copies has a bound before 0001-01-01, the first day of `DateOnly`. 10.7.0 stored it, and the row no longer loaded ([#1019](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1019), [#1052](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1052), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#start-date-ranges-a-statement-computes-on-0001-01-01-or-later)).
- EF Core: `ExecuteUpdate` fails (`22P02`) when it copies a `YearMonthRange`, or a range set of it, that another tool stored as `[2026-01-01,infinity)`. 10.7.0 copied it, and the row no longer loaded ([#976](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/976), [#1052](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1052), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-a-statement-computes-before-the-last-day)).
- EF Core: `ExecuteUpdate` refuses `r => null` for a range, range set or value set inside a JSON column that isn't nullable. With Npgsql's provider 10.0.3 and later 10.7.0 wrote JSON `null`, and the rows no longer loaded ([#892](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/892), [#1053](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1053), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-executeupdate-setters-that-copy-a-value-that-may-be-null-into-a-json-column)).
- EF Core: `ExecuteUpdate` that sets one property of a nullable JSON column to `null` keeps the rest of the document. On Npgsql's provider 10.0.0 to 10.0.2 it stored `NULL` as the whole document, for a property of any type, and a project that referenced only this package got 10.0.0 ([#1067](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1067), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#look-for-json-documents-executeupdate-cleared)).
- EF Core: an `ExecuteDelete` over an entity with an owned type in its own table, or one that uses one of two mapped functions with the same name, throws `InvalidOperationException` where it compares a string set with a collated value. It ran and deleted the rows the collation matches ([#1069](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1069), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-string-sets-compared-with-a-collated-value-from-a-list)).

### Changed

- EF Core: a JSON document that holds `null` in a required range, range set or value set fails to load with an `InvalidOperationException` that names the type, where it threw a `FormatException` about an empty string or a bare `NullReferenceException` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/efcore.md#put-a-range-or-set-inside-a-json-column), [#789](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/789), [#1053](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1053)).
- EF Core: the package requires Npgsql's EF Core provider 10.0.3 or later, and with it EF Core 10.0.4 or later. A project that pins an earlier version gets `NU1605` until it raises the pin ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#move-to-npgsqls-provider-1003-or-later), [#1067](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1067), [#1047](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1047)).

### Fixed

- EF Core: `ExecuteDelete` over a joined subquery deletes the rows the same query selects when its filter uses a value set's `Union`, `Add`, `Intersect` or `Except`, a range set's `Count` or an empty list of ranges. It failed with `42883` or with `Empty collections are not supported as inline query roots` ([#856](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/856)).
- EF Core: a default value or a seed on a `TimeRange`, `Float64Range`, `Float32Range` or `RangeSet` column no longer makes `migrations add` fail without `MapRange` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/efcore.md#use-migrations-with-a-custom-range-type), [#858](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/858)).
- EF Core: a `float` computed with a constant, as in `r.Ratio.Contains(r.Small + 0)` or `Float32Range.CreateUnboundedEnd(r.Small * 2)`, works for a `Float32Range` in a query and in `ExecuteUpdate`. PostgreSQL computes it as `double precision`, and the query failed with `42883` on finite data ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/efcore.md#float64range-and-the-custom-float8range-type), [#898](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/898)).
- EF Core: `ExecuteUpdate` tests a part of a JSON document that it writes only where the part reaches the row, not in a document that is `NULL` nor below a key the document doesn't hold as an object, such as a JSON `null`. Such a statement runs, as in 10.7.0 ([#992](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/992), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-float-values-a-query-computes)).
- EF Core: `ExecuteUpdate` sets a value set inside a JSON document that a value converter stores as text. It was refused as the JSON array `to_jsonb` writes for a set; for such a set `to_jsonb` writes the converter's text, which the document holds ([#1025](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1025)).
- EF Core: a `GroupBy` that ends the query and is keyed on `Length`, `Clamp` or a bound works when a row has no value there, and groups those rows under `null`. `GroupBy(r => r.Seats.Length).ToListAsync()` threw for a range without an end ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/efcore.md#read-bounds-merge-ranges-and-aggregate), [#1047](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1047)).
- EF Core: a string set compared with a value from a `Concat` of two columns, one under `UseCollation("C")` and one case-insensitive, runs where it was refused. PostgreSQL compares bytes there, as memory does ([#1049](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1049), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-string-sets-compared-with-a-collated-value-from-a-list)).
- EF Core: a property inside a JSON column whose value converter stores your own type as a range, range set or value set can be saved, loaded and updated, where `SaveChanges` threw `InvalidCastException` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/efcore.md#put-a-range-or-set-inside-a-json-column), [#892](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/892), [#1053](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1053)).

## [10.7.0] — 2026-12-12

Some calls answer differently: [Changed answers in 10.7.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1070).

### Changed answers

- EF Core: `ExecuteUpdate` refuses a `null` written through a condition (`r => r.Id > 0 ? null : r.Doc.Period`) into a range or multirange inside a JSON column that isn't nullable. On Npgsql's provider 10.0.3 and later it wrote JSON `null`, and the row no longer loaded ([#774](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/774), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1070)).

### Fixed

- EF Core: a NodaTime date or timestamp in year 0 or earlier inside a JSON column is written in PostgreSQL's era form, `0006-03-01 BC`. With the ISO text, every query casting out of the document failed with `22007` or `22008`, on every row. Documents written before still load; rewrite them for queries ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rewrite-json-documents-that-hold-a-nodatime-date-before-year-1), [#722](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/722)).

## [10.6.0] — 2026-12-08

### Fixed

- EF Core: a NodaTime date or timestamp in year 0 or earlier finds its row when EF Core writes it into the SQL as a constant, in a range, range set, value set or as an element. PostgreSQL refused the ISO year with `22008` or `22007`, or `22009` for 4714 BC; the constant now uses PostgreSQL's `BC` form ([#697](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/697)).

## [10.5.0] — 2026-11-30

### Fixed

- EF Core: a range set column projected as `IReadOnlyList<TRange>`, `IReadOnlyCollection<TRange>` or `IEnumerable<TRange>`, by a cast or a DTO member of that type, loads the set. It failed on the server with `42846: cannot cast type datemultirange to daterange[]` ([#608](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/608)).
- EF Core: a set built inline in a query from an array, `Int32Set.From(new[] { 1, 2 })`, translates as the set it builds. Since C# 14 that call takes a span, and EF Core threw while evaluating it. An array of captured variables is refused with what to write instead ([#607](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/607)).
- EF Core: `UseValueRanges()`, `UseValueRangesNodaTime()` and `AddEntityFrameworkNpgsqlValueRanges()` throw an `InvalidOperationException` naming the 11.x packages when the application loads EF Core 11 or another major. The application restored and built without a warning and failed at the first context with a `TypeLoadException` that named an Npgsql type ([#543](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/543)).
- EF Core: `migrations add` works a second time for a model with a `TimeRange`, `Float64Range` or `Float32Range` column, or a `RangeSet` of one. It failed with a `NullReferenceException`, because nothing mapped the `NpgsqlRange<T>` property a snapshot records for a custom range type. `MapRange` is no longer needed ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#use-migrations-with-a-custom-range-type), [#561](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/561)).
- EF Core: `DateRange.IsoWeek` over a column translates under every culture. Under `ar-SA` translation threw `ArgumentOutOfRangeException`, and under `th-TH` the message the SQL raises named the year 10542. EF Core caches the SQL, so the first culture to translate a query decided its text ([#552](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/552)).
- Docs: the EF Core packages say that a compiled model works with every type and that its Native AOT form (`--nativeaot`, and `--precompile-queries`, which needs it) does not, with the error it fails with ([Use a compiled model](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#use-a-compiled-model), [#209](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/209)).

## [10.4.0] — 2026-10-26

Some calls answer differently: [Changed answers in 10.4.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1040).

### Changed answers

- EF Core: a `StringSet` or `StringSet<TElement>` property with a collation that may not compare bytes throws when the model is built, and so does `EF.Functions.Collate` over one in a query. Under a case-insensitive collation, `Contains("a")` matched `{A}` and `Remove("a")` deleted `A`, unlike in memory ([#496](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/496), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1040)).
- EF Core: a query that compares a `StringSet` or `StringSet<TElement>` with a value whose column has a collation that may not compare bytes, or with `EF.Functions.Collate(value, …)` under one, throws, because the database compares under it: `Contains(g.Owner)` matched `{A}` for `"a"` on a case-insensitive `Owner`, and `Remove(g.Owner)` in `ExecuteUpdate` deleted `A` ([#512](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/512), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1040)).
- EF Core: on a `DateRange` and its multirange, `LowerBound()`, `UpperBound()`, `LowerBoundInclusive()` and `Clamp` read an exclusive `infinity` or `-infinity` in a query as the row loads. On `[2026-01-01,infinity)`, `UpperBound()` returned 9999-12-31 where memory gives 9999-12-30, and on `(-infinity,2026-01-01)` `LowerBound()` returned 0001-01-01 ([#502](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/502), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1040)).

### Added

- EF Core: `Clamp` runs as SQL on every range type, no longer only on `Int32Range`, `Int64Range` and `DecimalRange`, and answers as memory does, at the extremes too. A `DateTime` stored as `timestamp with time zone` against a `DateTimeRange` runs in memory, because PostgreSQL would compare them through the session's time zone ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `Union`, `Add`, `Intersect` and `Except` on value sets run as SQL for every set type except `StringSet` and `StringSet<TElement>`. They give the deduplicated, sorted set memory gives, so a query can compare, count, group by and store the result ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: on `StringSet` and `StringSet<TElement>`, `Intersect`, `Except` and `Add` run as SQL, left unsorted, where order and repeats don't change the answer. `Count` over them and over `Union` counts the distinct elements, and `==` and `!=` compare by mutual containment. Ordering, grouping and storing one still throw ([Combine sets with Union](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#combine-sets-with-union)).
- EF Core: `Count` on a `RangeSet` runs as SQL, so a query can filter and sort by how many separate ranges a multirange holds. It counts the ranges memory holds, and a `null` multirange gives `null`. Near the element type's extremes, a multirange the database computes can count one range more ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).

### Changed

- Docs: a value set over your own element type, other than `StringSet<TElement>`, needs a `CompareTo` that orders values as the underlying type does, because the database sorts the underlying values ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md#how-your-element-types-sort-and-serialize)).

## [10.3.0] — 2026-10-25

Some calls answer differently: [Changed answers in 10.3.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1030).

### Changed answers

- EF Core: a value set `Union` with a NULL set, or `Remove` with a NULL set or element, is NULL in a query, as `Where(… == null)` already said. A `Select` loaded the other set instead, for a nullable column, a missing outer-join child or a `null` parameter ([#395](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/395), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1030)).
- EF Core: any `Compare(x, y)` over ranges or sets, `RangeLowerBoundComparer.Compare` and every other `IComparer` included, runs in memory only in a query, as the method called. A filter or an ordering fails translation. In SQL it compared in the range order, so `Compare(r.Period, p) == 0` missed rows with the same lower bound ([#396](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/396), [#452](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/452), [#464](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/464), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1030)).

### Added

- EF Core: `Length` on `Int32Range` and `Int64Range` runs as SQL, so a query can filter and sort by it. It counts the integers as memory does: 0 for the empty range, and `null` for an unbounded side or, on `Int64Range`, a count larger than `long.MaxValue` ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `Clamp` on `Int32Range`, `Int64Range` and `DecimalRange` runs as SQL, so a query can filter and sort by the clamped value. It answers as memory does: the value inside the range, otherwise the bound it passes, and `null` for the empty range or a `null` range or value ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `DateRange.Month`, `Quarter`, `Year` and `IsoWeek` run as SQL when they read a column, so `DateRange.Month(b.Day)` works in a `Where` and an `OrderBy`. They build the range memory builds, the extremes included, and an argument memory rejects fails in PostgreSQL too. The NodaTime forms stay in memory ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).

### Changed

- Docs: each package's Project website link on NuGet opens the [documentation site](https://caffeinatedcoder.github.io/CodoMetis.ValueRanges/), and its README links the site and the [walkthrough](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/walkthrough.md).

## [10.2.0] — 2026-10-25

### Changed answers

- EF Core: `LowerBound()` and `UpperBound()` in a query are `NULL` for an empty range or set and on an unbounded side, as in memory. So `== null` selects those rows, where it selected none on a required column, and `?? fallback` returns the fallback, where the row was missing ([#354](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/354), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1020)).
- EF Core: a range, multirange or value set predicate over a NULL column is `false`, so its negation keeps the row, as EF Core does for `string` and `string[]`. `!b.Period.Overlaps(p)` dropped the NULL rows, and a projected predicate threw ([#357](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/357), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1020)).
- EF Core: `Contains(T)` on a range or multirange is `false` in a query when the element is NULL: a column of a missing child in an outer join, or a nullable column read with `.Value`. Its negation dropped the row, and a projection threw ([#387](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/387), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1020)).
- EF Core: `CreateFinite`, `CreateUnboundedStart` and `CreateUnboundedEnd` over a NULL element are NULL in a query, as EF Core's own `AddDays` is. They built `empty` or `(,)`, so `Contains(v)` selected a row without the element ([#388](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/388), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1020)).

### Changed

- Packaging: a package's release notes on nuget.org and in Visual Studio are its version's section of its changelog, in plain text, ending with a link to the changelog at the version's tag, in place of a link to the latest changelog ([Changelog](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/CHANGELOG.md)).

### Fixed

- Docs: [What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), the READMEs and the XML docs give each in-memory operation's real reason. `Shift` and `Expand` keep a bound at `infinity`, so that reason was stale. `Length`, `Values`, `Split`, the bridge conversions, `Clamp`, `Intersect` and `Except` would take composed SQL, not a missing operator. In-memory operations run in the final `Select` only.
- Docs: the [What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where) tables list every public member a query can call. `Equals` runs as `=`. `Values` on a value set, `Count` and the indexer on a `RangeSet`, `From`, `Parse`, the NodaTime conversions, `ToString`, `GetHashCode` and `GetEnumerator` run in memory.
- Docs: two queries in 10.2.0 still return something other than the same LINQ over the loaded rows, without an error: a value set `Union` or `Remove` over NULL in a projection, and `RangeLowerBoundComparer` in a query. Each has a workaround, and its fix comes in a later 10.x minor ([#397](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/397), [EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/efcore.md#known-differences-in-1020)).
- Docs: an ordering by `LowerBound()` or `UpperBound()` puts the empty rows and those without that bound where PostgreSQL puts NULLs, last ascending and first descending, also on a required column. A `!= null` key in front sorts them as memory does ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#read-bounds-merge-ranges-and-aggregate)).
- EF Core: on EF Core 10.0.2 and later, an empty captured list of ranges or sets keeps EF Core's ordering column (`_ord`, behind `FirstOrDefault`) an integer, as with elements. It was cast to the range or set type. No answer changed, but comparing it with an integer would have failed for the empty list ([Captured lists](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#match-a-column-against-a-list-of-sets)).

## [10.1.0] — 2026-10-19

### Fixed

- EF Core: `Any` or `Count` over an empty captured list of ranges or value sets returns `false` or `0` on EF Core 10.0.2 and later, where it failed with `42883: operator does not exist: text && int4range`. The stopgap `AppContext.SetSwitch("Microsoft.EntityFrameworkCore.Issue37216", true)` also brings back EF Core's own failure on empty lists of other types ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#match-a-column-against-a-list-of-sets)).
- EF Core: `RangeSet.Contains` translates on the EF Core 10 patch that carries [dotnet/efcore#37081](https://github.com/dotnet/efcore/issues/37081), where every overload threw `ArgumentException` inside EF Core before translation. That patch, planned as 10.0.15, was not published when 10.1.0 shipped. Its stopgap `AppContext.SetSwitch("Microsoft.EntityFrameworkCore.Issue37081", true)` also gives up EF Core's own fix for `IReadOnlySet` parameters, which inline their values again ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#query-ranges-with-linq)).
- EF Core: `ExecuteUpdate` of a value set inside a JSON column is refused naming the property (`'Doc.Tags'`) on Npgsql EF 10.0.3 with `SetPostgresVersion(16, 0)` or higher, where it was refused naming the column (`'Doc'`), and the refusal no longer says that a value that may be `null` writes `NULL` as the whole document ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#put-a-range-or-set-inside-a-json-column)).
- EF Core: `a == b ? null : a` over a value set `Union` computed on the server, which EF Core writes as `NULLIF(a, b)`, is refused as value set equality, where it was refused naming no operation ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#combine-sets-with-union)).

## [10.0.0] — 2026-10-19

Nothing was removed or renamed. Some calls answer differently, and text PostgreSQL refuses is refused here too: [Migration from v9.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v9x).

### Breaking

- EF Core: the packages support PostgreSQL 16 and later. 9.x said 14 or later, but nothing older than 16 was tested ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#run-postgresql-16-or-later)).
- EF Core: `Any` and `Count` over a captured list of ranges return the in-memory answer, where a list with overlapping, adjacent or empty ranges answered differently. `EF.Parameter(list)` there throws ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-any-and-count-over-a-captured-list-of-ranges)).

### Added

- **EF Core: `Float64Range` and `Float32Range` map to custom `float8range` and `float4range` types** through `HasPostgresRange` and `EnableUnmappedTypes()`, and their sets to `double precision[]` and `real[]` ([Custom range types](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#custom-range-types)).
- **EF Core: `CompareTo` against 0** on a range or multirange runs as `<`, `<=`, `>`, `>=` or `=` ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#query-ranges-with-linq)).
- **EF Core: a range with a multirange operand** runs as the operator with the range on the left, and `RangeSet.IsContainedBy` as `<@` ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#query-ranges-with-linq)).
- **EF Core: `RangeAgg` and `RangeIntersectAgg` over a multirange column** inside a `GroupBy` projection ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#read-bounds-merge-ranges-and-aggregate)).
- **Docs: PostgreSQL 18 temporal keys over a range column** (`WITHOUT OVERLAPS`, `PERIOD`), declared through `EFCore.ComplexIndexes.PostgreSQL` ([Temporal keys](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-a-temporal-key-postgresql-18)).
- **`Gap`**, **`Gaps()`** and **`Gaps(window)`** run as SQL: `range_merge` over a multirange difference for `Gap`, and a multirange difference for `Gaps` ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#read-bounds-merge-ranges-and-aggregate)).

### Fixed

- EF Core: `Any` or `Count` with a predicate over an empty captured list of value sets, or of ranges beside a `Contains`, returns `false` or `0`, where it threw `InvalidOperationException` ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#match-a-column-against-a-list-of-sets)).
- Docs: a database query over a `NaN` or infinite float another tool stored answers in PostgreSQL's order, and a CHECK constraint keeps such values out ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#keep-nan-and-infinity-out-of-a-float-column)).

## [9.1.0] — 2026-10-17

### Added

- `wanted.Contains(b.Tags)` over a captured list, array or other collection of value sets runs as `IN (@p1, @p2, …)`, one parameter per set, and returns the same rows as in memory. It threw `InvalidCastException` in Npgsql. `EF.Parameter(wanted)` throws and says to remove it ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#match-a-column-against-a-list-of-sets)).
- `wanted.Contains(b.Seats)` over a captured list, array or other collection of ranges runs as `IN (@p1, @p2, …)`, one parameter per range, and returns the same rows as in memory. It failed with `42809`, and with `InvalidCastException` for `TimeRange`. `EF.Parameter(wanted)` there throws and says to remove it ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#match-a-column-against-a-list-of-ranges)).

### Fixed

- `ExecuteUpdate` setting a value set inside a `ToJson()` column to `null` is still refused, now for its own reason: a `NULL` there would turn the whole document into `NULL`. The message blamed the JSON array a value would write. Set it with `SaveChanges`, or replace the whole JSON property ([JSON columns](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#put-a-range-or-set-inside-a-json-column)).

## [9.0.0] — 2026-10-11

Nothing was removed or renamed. Some queries that ran now throw, and temporal values reach the database differently: [Migration from v8.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v8x).

### Breaking

- A query that builds on a server-computed value set `Union` throws `InvalidOperationException`, where it answered differently from memory: equality in a projection, `?:` or `??` around a union, `GroupBy`, `Distinct`, `OrderBy`, set operations, `Count` through `??`, and `ExecuteUpdate` to a union. Use `IsSubsetOf` and `IsSupersetOf`, or materialize first ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v8x)).
- If you replace `IRelationalParameterBasedSqlProcessorFactory` after `UseValueRanges()`, every query with a server-side `Union` fails with `valueranges_union_without_sql_guard`. Wrap the registered factory instead ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v8x)).
- Temporal SQL constants carry the value Npgsql binds, truncated to the microsecond toward 2000-01-01, with the extremes as `-infinity` and `infinity`. A constant now matches the row a parameter matched, and a temporal set whose elements are less than a microsecond apart is stored with one of them ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v8x)).
- The numeric wrapper sets read element text with their family's grammar, so an element that formats in the current culture (`1,5` under `de-DE`) is rejected instead of bound as 15.

### Changed

- A union may still feed `@>`, `<@`, `&&`, `Remove`, `IsEmpty` or the outermost projection, and `Count` in a projection still runs in memory. The check reads the final SQL, so it follows a union through `array_remove`, `CASE`, `COALESCE` and subqueries ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md)).

### Fixed

- A range, multirange or value set inside a `ToJson()` column saves, where `SaveChanges` threw `NullReferenceException`, and its operators translate (`CAST(doc ->> 'Period' AS daterange) @> @day`). The document holds the store's text, a persisted format: `"{a,b}"` for a value set. Temporal values in it follow the constant rule above ([JSON columns](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md)).
- A compiled model (`dotnet ef dbcontext optimize`) saves and queries these JSON columns, through the public `LiteralJsonValueReaderWriter<TValue>`. `--nativeaot` generation fails at design time and isn't supported yet.
- `ExecuteUpdate` of a value set inside a `ToJson()` column throws, however the setter reaches it, because EF Core would store a JSON array the row could no longer load from. Ranges, multiranges, a whole complex property holding a set, and the whole JSON property can be set ([JSON columns](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md)).
- A range built in a query from values that don't depend on it, such as `r.Period == DateRange.CreateFinite(…)`, translates, where it threw "does not have a type mapping assigned".
- A temporal range's element operand gets the range's own mapping. `DateTimeOffsetRange.Contains(dto)` threw for any non-UTC offset, and `DateTimeRange.Contains` for a UTC `DateTime`.
- A `DateTimeSet<T>` element keeps its wall clock on the way to the column, even one the machine's time zone skips.
- From the core package: the JSON converters, `TypeConverter`s and the culture-free literal of 9.0.0 apply to every mapped type.

## [8.0.0] — 2026-08-17

No signature changed, and one query that ran now throws: [Migration from v7.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v7x).

### Breaking

- `==`, `!=` and `Equals` over a server-computed value set `Union` fail translation in a filter, where they returned wrong rows: `array_cat` keeps duplicates and the operands' order. Use `Contains`, `Overlaps`, `IsSubsetOf` or `IsSupersetOf`, or call `AsEnumerable()` first ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v7x)).

### Changed

- The wrapper-set bridge rejects an element type it doesn't know, instead of writing its `ToString()`.
- `RangeSet.Except` with an infinite range now gives the same empty set in memory that the SQL translation always gave.

### Fixed

- Docs: this package's README linked to anchors the root README doesn't have. They now point to `docs/efcore.md`.

## [7.0.0] — 2026-08-17

Nothing was removed or renamed: [Migration from v6.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v6x).

### Added

- **Mappings for the new wrapper sets**: `Int16Set<T>` to `smallint[]`, `DecimalSet<T>` to `numeric[]`, `DateSet<T>` to `date[]`, `TimeSet<T>` to `time[]`, `DateTimeSet<T>` to `timestamp[]` and `DateTimeOffsetSet<T>` to `timestamptz[]`, found automatically ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md)).
- **`SetTypeRegistry.RegisterFamily`**, for a package that adds wrapper set families.

### Changed

- The temporal wrapper sets bind elements in round-trip form and parse them strictly, so an element that ignores the format specifier is rejected instead of stored truncated to the second. `StringSet<T>`, `GuidSet<T>`, `Int32Set<T>` and `Int64Set<T>` are unchanged.
- `DateTimeSet<T>` and `DateTimeOffsetSet<T>` normalize as their closed sets do: `Unspecified` for `timestamp`, UTC for `timestamptz`.
- The core package's fixes to `Contains` with an empty range and to `IsStrictlyLeftOf` and `IsStrictlyRightOf` bring memory in line with the SQL, which was right. No translation changed.
- Docs: `Count` on a value set, like `==`, assumes every row is canonical. A row another tool stored as `{b,a,b}` counts 3 in SQL and loads as `{a,b}`. No behaviour changed ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md)).

### Fixed

- `Int64Range.Contains(25)` and `RangeSet<Int64Range, long>.Contains(25)` with a constant run, where PostgreSQL rejected them (`42883: operator does not exist: int8range @> integer`). The constant now carries `::bigint`, and no other SQL changed.

## [6.3.0] — 2026-08-16

### Added

- **`RangeSet.IsFinite()` translates** to `NOT lower_inf(x) AND NOT upper_inf(x) AND NOT isempty(x)`.
- **`RangeSet.IsInfinity()` translates** to equality with the infinite multirange (`x = '{(,)}'::datemultirange`), not to `lower_inf(x) AND upper_inf(x)`, which a multirange with a gap also satisfies ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).

## [6.2.1] — 2026-08-16

No change in this package. `IsAdjacentTo` always translated to `-|-` correctly; the core package's 6.2.1 fix makes memory agree.

## [6.2.0] — 2026-08-16

### Fixed

- `Count` over `Union(…).Remove(x)` fails translation in a filter and runs in memory in a projection, where it counted shared elements twice.

## [6.1.0] — 2026-08-15

No change in this package.

## [6.0.0] — 2026-08-14

No breaking changes.

### Added

- **Value set columns**: the core value sets map to native arrays (`StringSet` → `text[]`, `GuidSet` → `uuid[]`, …), and wrapper sets such as `StringSet<YourKey>` are found automatically ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md)).
- **Set operations in SQL**: `Contains` → `@> ARRAY[value]`, so a GIN index serves it, `Overlaps` → `&&`, `IsSubsetOf` → `<@`, `IsSupersetOf` → `@>`, `Union` → `array_cat`, `Remove` → `array_remove`, `Count` and `IsEmpty` → `cardinality`. `Count` over a `Union` fails translation.

## [5.0.0] — 2026-08-13

No breaking changes.

### Added

- **`TimeRange` mapping** to the custom `timerange` type, which needs `HasPostgresRange` and `EnableUnmappedTypes` ([TimeRange](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#timerange-and-the-custom-timerange-type)).

## [4.1.0] — 2026-08-12

### Changed

- Range types are registered through `RangeTypeRegistry.Register`, so other packages can add theirs. Your code doesn't change.

## [4.0.0] — 2026-08-10

### Added

- **Bound accessors in SQL**: `LowerBound()`, `UpperBound()`, `LowerBoundInclusive()` and `UpperBoundInclusive()` → `lower`, `upper`, `lower_inc` and `upper_inc`, so `OrderBy(b => b.Period.LowerBound())` is `ORDER BY lower("Period")`.
- **`Merge`** → `range_merge`, and **`RangeAgg` and `RangeIntersectAgg`** → `range_agg` and `range_intersect_agg` inside a `GroupBy`.
- **`RangeSet` in SQL**: every operator and state check translates to its multirange form, `==` to `=`.

## [3.1.0] — 2026-06-17

No change in this package.

## [3.0.0] — 2026-06-11

The first release of this package.

### Added

- **Range columns**: the range types map to `int4range`, `int8range`, `numrange`, `daterange`, `tsrange` and `tstzrange`, and `RangeSet<TRange, T>` to the matching multirange, with no value converters to write. Turn it on with `npgsql.UseValueRanges()`.
- **Range operations in SQL**: `Contains`, `IsContainedBy`, `Overlaps`, `IsStrictlyLeftOf`, `IsStrictlyRightOf`, `DoesNotExtendLeftOf`, `DoesNotExtendRightOf` and `IsAdjacentTo` (`@>`, `<@`, `&&`, `<<`, `>>`, `&<`, `&>`, `-|-`), `Intersect`, `Union` and `Except`, and the factories as range constructors.
