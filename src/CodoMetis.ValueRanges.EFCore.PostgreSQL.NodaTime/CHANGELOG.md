# Changelog — CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime

The changes that affect the NodaTime EF Core package. The [root changelog](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/CHANGELOG.md)
covers all five packages, which share one version number and release together.

## [11.2.0]

No change in this package.

## [11.1.0] — 2026-12-25

Some calls answer differently: [Changed answers in 11.1.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1110).

### Changed answers

- EF Core: a query over `Split(step)` of an unbounded range `(,)` your code passes in, with the step from the row, fails as memory does, where it returned `0` or `false`. So does one over the empty range with a step of zero or less ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-split-of-an-unbounded-or-empty-range-your-code-passes-in), [#1146](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1146)).

### Fixed

- EF Core: a range or set query over a column whose value converter of your own stores another type answers again where PostgreSQL reads the stored value as the converter does, such as a `Guid` or a date stored as text. 11.0.0 threw `InvalidOperationException`; 10.8.0 answers them ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-value-converters-on-columns-you-compare-with-a-range-or-set), [#1073](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1073)).
- EF Core: `Any`, `All` and `Count` over `Split(step)` or `Values(step)` of a range your code passes in answer when the step comes from the row, as in memory. They threw `PostgresException` for a positive step too: for `Int32Range` and `Int64Range` on every PostgreSQL version, and for the other range types on PostgreSQL 18 ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#1146](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1146)).

## [11.0.0] — 2026-12-21

The first stable release for .NET 11, EF Core 11 and Npgsql 11: everything the six previews shipped, with no change in this package since preview.6. Coming from 10.x, start with [Migration from v10.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v10x).

### Breaking

- EF Core: coming from 10.8.0, a range or set query over a column whose value converter of your own stores another type throws `InvalidOperationException`, even where the converter keeps the value, such as a `Guid` stored as text. 10.8.0 answers it ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-value-converters-on-columns-you-compare-with-a-range-or-set), [#1073](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1073)).

## [11.0.0-preview.6] — 2026-12-20

Queries and `ExecuteUpdate` statements that stored a row that no longer loads, or answered differently from memory, now throw or fail: [Migration from v10.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v10x).

### Breaking

- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` rejects a date range ending on the last day anywhere in the setter, as in a subquery or `Union`. One built from columns, or starting after the last day, as in `DateRange.CreateUnboundedEnd(r.Last, false)` or an `Except`, fails with `22P02`. It was stored, and the row no longer loaded ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off), [#828](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/828), [#852](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/852)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` refuses a value of your own type that a value converter stores as a date range or range set and that ends on the last day, as it refuses a `DateRange`. The row was saved, and it no longer loaded ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off), [#872](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/872)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` refuses a date range past the last day that it writes into a domain over `daterange` or a column spelled `pg_catalog.daterange`, as into a `daterange` column. It was written, and the row no longer loaded. ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off), [#919](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/919)).
- EF Core: with Npgsql's infinity conversions on, a date range or range set that `ExecuteUpdate` computes in SQL and that ends inclusively on the last day or starts after it fails when the statement runs (`22P02`). It was stored as `[2026-01-01,10000-01-01)`, and the row no longer loaded ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#end-date-ranges-a-statement-computes-before-the-last-day), [#939](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/939)).
- EF Core: `ExecuteUpdate` refuses a nullable JSON property copied into a required date or float range or range set, as for other range types. The copy wrote JSON `null`, and the row no longer loaded ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-executeupdate-setters-that-can-write-null-into-a-range-inside-a-json-column), [#939](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/939)).
- EF Core: a part of a date or time a query reads from a bound, `Clamp` or a set's element, such as `Month`, `Year` or `AddDays(…)`, answers as memory does at the first and last values. `UpperBound()!.Value.Month == 12` matched no row at `DateOnly.MaxValue`. A step past either value gives that value ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-date-parts-of-bounds-at-the-date-extremes-in-queries), [#940](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/940)).
- EF Core: a part of a `DateTimeRange` or `DateTimeOffsetRange` bound, such as `Year`, runs, where it threw `UnreachableException`, and `DateTimeOffset.UtcDateTime` of a set's element or `Clamp`, where it threw `InvalidCastException`. With `Npgsql.DisableDateTimeInfinityConversions` set, the date and time parts of a `DateTimeSet` element, `TimeOfDay` and `Date` among them, run, where they did not translate ([#940](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/940)).
- EF Core: a query that multiplies or divides a `TimeSpan` or `Duration` `Length` throws `InvalidOperationException` before any SQL is sent. Scaled by a column it ran and rounded at the microsecond. `Total*` members of such a length return memory's `double`, where they rounded twice, and `Duration.TotalTicks` and `TotalNanoseconds` run as SQL ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#967](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/967)).
- EF Core: `ExecuteUpdate` tests each range of an array of ranges or range sets it copies or computes, in a column or inside a JSON document, and fails (`22P02`) when one wouldn't load. The array was written, and the row no longer loaded ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off), [#976](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/976)).
- EF Core: `SaveChanges` and `ExecuteUpdate` refuse Npgsql's `NpgsqlRange<DateTime>` in a `daterange` column when it ends inclusively on 9999-12-31, unless the end is `DateTime.MaxValue` and infinity conversions are on. The row was saved, and it no longer loaded ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#store-timestamp-ranges), [#976](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/976)).
- EF Core: a part of a bound or a set's element answers as memory does at the first and last values also where the query projects the value first, combines it in `??` or `?:`, or reads it from a subquery or `Distinct()`. A constant step from the last day onto the first gives the first day ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-date-parts-of-bounds-at-the-date-extremes-in-queries), [#1011](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1011)).
- EF Core: a range or set compared with a column whose value converter changes the value throws `InvalidOperationException`. With money kept in cents, `Prices.Contains(r.Amount)` compared 125 where memory compares 1.25. EF Core's own conversions, and yours where it stores the same type and keeps the value, still work. Yours storing another type is refused, which 10.8.0 answers ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-value-converters-on-columns-you-compare-with-a-range-or-set), [#1012](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1012)).
- EF Core: once a query steps by days or months from a bound or an element, or into a range or a set, all its steps from a `timestamptz` are made in UTC, as in memory. In another session `AddDays(1)` was an hour off across a daylight-saving change ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-steps-of-days-or-months-in-sessions-outside-utc), [#1013](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1013)).
- EF Core: multiplying or dividing an element of an array a query projects throws when the array holds a `Length`, as in `x.Spans[1] / x.Factor`. It ran and rounded at the microsecond. A stored `TimeSpan` in that array throws too: project it as its own column ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#1014](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1014)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` and `ExecuteUpdate` refuse Npgsql's `NpgsqlRange<DateOnly>` and `NpgsqlRange<LocalDate>` when they start after the last day, `(9999-12-31,)`. The row was saved as `[10000-01-01,)`, and it no longer loaded ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off), [#1015](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1015)).
- EF Core: a bound works as a join key and in `Equals`. `Where(r => r.Ints.LowerBound()!.Value.Equals(r.Number))` was written as `WHERE FALSE` and found no rows, and a `Join` keyed on a bound threw. `==` was right ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-equals-on-a-bound-in-queries), [#1032](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1032)).
- EF Core: `ToString()` on a bound in a final `Select`, without `.Value`, is written by PostgreSQL for decimal, `double`, `float`, `DateTime` and `DateTimeOffset` ranges and for the lower bound of `int` and `long` ones: `1.5` under `de-DE`, where .NET wrote `1,5`, and `-infinity` for `DateTime.MinValue` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-equals-on-a-bound-in-queries), [#1032](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1032)).
- EF Core: `ToString()`, a time zone change and `TimeOfDay` at the last value of a `DateTimeRange` or `DateTimeOffsetRange` bound run as SQL in a nested projection, such as the result selector of `GroupBy` or a `Select` followed by `DefaultIfEmpty()` or `Distinct()`, where 10.x computed them in memory ([#1104](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1104), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-text-and-time-zone-changes-of-bounds-in-nested-projections)).

### Changed

- EF Core: a JSON document that holds `null` in a required range, range set or value set fails to load with an `InvalidOperationException` that names the type, where it threw a `LiteralFormatException` or a `NullReferenceException` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#put-a-range-or-set-inside-a-json-column), [#789](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/789)).

### Fixed

- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` refuses a range ending on the last day only where the setter writes it as it is. As an operand of `Intersect`, what `Except` takes away, inside a `Count`, or written into a property that a value converter stores as text, it runs. It threw, though the row would load ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#store-timestamp-ranges), [#877](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/877), [#896](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/896)).
- EF Core: a property inside a JSON column whose value converter stores your own type as a range, range set or value set can be saved, loaded and updated, where `SaveChanges` threw `InvalidCastException` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#put-a-range-or-set-inside-a-json-column), [#892](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/892)).
- EF Core: `ExecuteUpdate` stores a date or timestamp range or range set inside a JSON column as PostgreSQL prints it under `DateStyle = ISO` and `TimeZone = UTC`, whatever the database or role declares. Under `German, DMY` it stored `[02.01.2026,05.03.2026)`, and the row no longer loaded ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-ranges-executeupdate-wrote-into-a-json-column-under-another-datestyle), [#938](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/938)).
- EF Core: `ExecuteUpdate` tests a part of a JSON document that it writes only where the part reaches the row, not in a document that is `NULL` nor below a key the document doesn't hold as an object. Such a statement runs, as in 10.x ([#1002](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1002), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-float-values-a-query-computes)).
- EF Core: `ExecuteUpdate` copies one property of a JSON document that a value converter stores as text as it is, as inside a whole document, also when the other side of the join is a `GroupBy`. It refused a float range, range set or set, or a date range, converted to text ([#1007](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1007), [#1024](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1024), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-float-values-a-query-computes)).
- EF Core: `ExecuteUpdate` sets a value set inside a JSON document that a value converter stores as text. It was refused as the JSON array `to_jsonb` writes for a set ([#1025](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1025)).
- EF Core: a bound less a value, and a bound with a captured `TimeSpan` added, run in a query, where they threw `InvalidCastException` ([#1027](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1027)).
- EF Core: a `GroupBy` that ends the query and is keyed on `Length`, `Clamp` or a bound works when a row has no value there, and groups those rows under `null`. It threw for a range without an end ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#read-bounds-merge-ranges-and-aggregate), [#1032](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1032)).
- EF Core: `At(time)` of a `LocalDateRange` bound runs, where it failed with `22009`, and `InZone(zone)`, `InZoneLeniently(zone)` and `InUtc()` of a bound answer in a final `Select`, where they threw. So do `SpecifyKind` and `FromDateTime` of a bound ([#1081](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1081), [Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: in a final `Select`, a time zone change or `LocalDate - LocalDate` of a step of a bound, `ToString()` and `TimeOfDay` of a `DateTime` or `DateTimeOffset` bound, and `At(time)` or `+ time` of a NodaTime date read from a bound run in memory, as in 10.x. They ran as SQL and answered differently ([#1093](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1093), [#1096](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1096), [Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- Docs: the 11.0.0 upgrade guide says that 10.7.0 already writes a NodaTime date before year 1 in a JSON document in PostgreSQL's era form, so only a document 10.6.0 or earlier wrote needs rewriting. It said 10.x wrote the ISO text ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rewrite-json-documents-that-hold-a-nodatime-date-before-year-1), [#859](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/859)).
- Docs: the upgrade guide's statements that repair a date range stored past the last day in a JSON document leave a document that loads alone. They rewrote `[2026-01-01,9999-12-31]` and `infinity`, and aborted on a year before 1. `YearMonthRange` gets its own ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off), [#876](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/876)).

## [11.0.0-preview.5] — 2026-12-12

### Fixed

- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` checks only the properties a modified entity writes for a date range ending on the last day. An attached entity holding one in a property that wasn't modified threw, though EF Core doesn't write that column ([#733](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/733)).
- EF Core: a `null` test of `ToDateSet()` and its siblings over a nullable column builds the list, alone or beside other conditions, so a range set with an unbounded range fails with `Cannot enumerate`, as memory throws. The test read only the column and answered. Over a required column EF Core still answers it with a constant ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#list-the-values-of-a-range-set-with-toint32set), [#736](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/736)).
- EF Core: `LongCount` over a value set's `Values`, a range set, a range's `Values()` or its `Split(step)` reads `count(*)` as the `bigint` it is, where it cast the count to `integer` and raised past 2,147,483,647 elements ([#739](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/739)).
- EF Core: a question over `Split(step)` whose `TimeSpan` or `Duration` step is an `interval` or `time` read from the row, `b.Opening.Split(b.Opening.Length!.Value).Any()`, runs as SQL. In a filter it didn't translate, and inside a range set's question PostgreSQL refused it. A step column stored another way throws `InvalidOperationException` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#740](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/740)).
- EF Core: a question over a value set's `Values`, a range set, a range's `Values()` or its `Split(step)` named with query syntax's `let` (`let codes = b.Codes.Values where codes.Any(…)`) runs as SQL, as the direct question does, where it didn't translate ([#741](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/741)).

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
- EF Core: a `YearMonthSet<T>` column whose element implements `IStoredValueRebuild<TSelf, YearMonth>` is read, checked on write and bound through `FromStored`, handed the month rather than the stored first-of-month date ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md#load-stored-values-after-a-rule-tightens), [#488](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/488)).
- EF Core: `Any`, `All`, `Count` and `LongCount` over `Values()` and `Values(step)` of a discrete range column, with or without a lambda, run as SQL over `generate_series`. An unbounded range or a step of zero or less fails the query ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#651](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/651)).
- EF Core: `Any`, `All`, `Count` and `LongCount` over `Split(step)` of a range column, with or without a lambda, run as SQL over `generate_series`, one row per piece, on `Int32Range`, `Int64Range`, `DecimalRange`, `DateRange`, `YearMonthRange`, `TimeRange`, `DateTimeRange`, `DateTimeOffsetRange` and `InstantRange`. `Split` by a function or a `Period`, and on `Float64Range` and `Float32Range`, runs in memory ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#652](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/652)).
- EF Core: `Length` on `DateTimeRange`, `DateTimeOffsetRange` and the NodaTime `InstantRange` runs as SQL, so a query can filter and sort by how long a booking is. A range with a bound at `infinity` or `-infinity` measures `null` in the database as it does in memory ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#684](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/684)).
- EF Core: `Length` on `DateRange` and the NodaTime `LocalDateRange` runs as SQL, so a query can filter and sort by how many days a range covers. A range with a bound at `infinity` or `-infinity`, or one that loads as starting on 0001-01-02 or ending on 9999-12-30, measures `null` in the database as it does in memory ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#689](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/689)).
- EF Core: `Length` on the NodaTime `YearMonthRange` runs as SQL, so a query can filter and sort by how many months a range covers. A range that starts at `-infinity` or ends in 9999-12 measures `null` in the database as in memory, and so does a row that isn't month-aligned ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#691](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/691)).

### Fixed

- EF Core: a NodaTime date or timestamp in year 0 or earlier finds its row when EF Core writes it into the SQL as a constant, in a range, range set, value set or as an element. PostgreSQL refused the ISO year with `22008` or `22007`; the constant now uses PostgreSQL's `BC` form ([#626](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/626)).
- EF Core: a `YearMonthSet<T>` holding -9998-01, NodaTime's first month, writes it as `-infinity` in a SQL constant and a JSON document, as `YearMonthSet` and a parameter do. PostgreSQL refused the date it wrote with `22008` or `22009`. A JSON document written before keeps that date until it is written again ([#701](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/701)).
- EF Core: a NodaTime date or timestamp in year 0 or earlier inside a JSON column is written in PostgreSQL's era form, `0006-03-01 BC`. With the ISO text, every query casting out of the document failed with `22007` or `22008`, on every row. Documents 10.x wrote still load; rewrite them for queries ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rewrite-json-documents-that-hold-a-nodatime-date-before-year-1), [#712](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/712)).

## [11.0.0-preview.3] — 2026-11-30

No change in this package.

## [11.0.0-preview.2] — 2026-11-30

The property type of a multirange column was renamed, and a final `Select` of `ToRangeSet()` runs in the database: [Migration from v10.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v10x).

### Breaking

- EF Core: a NodaTime multirange column is mapped from the range's own set type, `LocalDateRangeSet` or `YearMonthRangeSet` where it was `RangeSet<LocalDateRange, LocalDate>` or `RangeSet<YearMonthRange, YearMonth>`. Rename the property types. Migrations and the model snapshot need no change, since they name the provider type. Column types and SQL are unchanged, so no new migration follows ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rename-rangesettrange-t-to-the-ranges-own-set-type)).
- EF Core: a final `Select` of `ToRangeSet()` on a `LocalDateSet` or `YearMonthSet` runs in the database, where it ran in memory and returned the range set. A `YearMonthSet` holding -9998-01 doesn't load there, and a few results at the last date don't load or count one range more. Call `AsEnumerable()` first for the in-memory answer ([#487](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/487), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-a-final-select-of-torangeset-at-the-ends-of-a-domain)).

### Added

- EF Core: `ToRangeSet()` on `LocalDateSet` and `YearMonthSet` runs as SQL, so a set column can go under the range operators, as in `r.Holidays.ToRangeSet().IsContainedBy(r.Period)`. It gives the range set memory gives, and a `YearMonthSet` element covers its whole month ([Ask a range question of a set](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#ask-a-range-question-of-a-set-with-torangeset)).

### Fixed

- EF Core: the message for a `YearMonthSet` column that holds a day other than a first of the month names the day as ISO text, `2024-06-02`. It wrote it in the current culture's long date pattern and words ([#552](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/552)).

## [11.0.0-preview.1] — 2026-11-28

The first preview of the 11 line: the same public API as 10.4.0, on .NET 11, EF Core 11 and Npgsql 11. The 10.x line stays on .NET 10.

### Breaking

- Targets `net11.0` and references `Npgsql.EntityFrameworkCore.PostgreSQL.NodaTime` 11.0.0. PostgreSQL 16 or later, as in 10.x.
- EF Core: `LowerBound()` and `UpperBound()` of a NodaTime range or multirange column, `YearMonthRange` included, are `NULL` in a query for an empty value and on an unbounded side, as in memory. So `== null` selects those rows, where it selected none on a required column, and `?? fallback` returns the fallback, where the row was missing ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-bound-comparisons-with-null-in-queries)).
- EF Core: a range, multirange or value set predicate over a NULL column is `false`, so its negation keeps the row, as EF Core does for `string` and `string[]`. `!b.Period.Overlaps(p)` dropped the NULL rows, and a projected predicate threw ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-predicates-over-a-null-range-or-a-null-column)).
- EF Core: `Contains(T)` on a range or multirange is `false` in a query when the element is NULL: a column of a missing child in an outer join, or a nullable column read with `.Value`. Its negation dropped the row, and a projection threw ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-predicates-over-a-null-range-or-a-null-column)).
- EF Core: `CreateFinite`, `CreateUnboundedStart` and `CreateUnboundedEnd` over a NULL element are NULL in a query, as EF Core's own `AddDays` is. They built `empty` or `(,)`, so `Contains(v)` selected a row without the element ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-predicates-over-a-null-range-or-a-null-column)).
- EF Core: on a `LocalDateRange` and its multirange, `UpperBound()` and `Clamp` read an exclusive `infinity` as 9999-12-30 in a query, as the row loads, where they returned 9999-12-31, and `LowerBoundInclusive()` is `true` at an exclusive `-infinity`. `LowerBound()` there keeps `LocalDate.MinIsoValue`, because memory's -9998-01-02 isn't a PostgreSQL date ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-date-bounds-at-an-exclusive-infinity-in-queries)).
- EF Core: on a `YearMonthRange` and its multirange, `UpperBound()` and `Clamp` compare with a month in a query as in memory. They read the last day of the month, so on `[2026-01,2026-01]` `UpperBound() == 2026-01` was `false` and `UpperBound() > 2026-01` was `true` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-yearmonthrange-upper-bounds-compared-in-queries)).

### Added

- EF Core: Npgsql 11's own temporal keys accept `YearMonthRange` and the NodaTime range and multirange columns. `HasKey(…).WithoutOverlaps()` and `WithPeriod()` foreign keys work over them on PostgreSQL 18 with `SetPostgresVersion(18, 0)` ([Temporal keys](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-npgsqls-temporal-keys-postgresql-18)).
- EF Core: `Union`, `Add`, `Intersect` and `Except` on the NodaTime value sets, their versions with your own element type and `YearMonthSet` run as SQL. They give the deduplicated, sorted set memory gives, so a query can compare, count, group by and store the result ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `Count` on a `RangeSet` of the NodaTime ranges and of `YearMonthRange` runs as SQL, so a query can filter and sort by how many separate ranges a multirange holds ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `Clamp` runs as SQL on `LocalDateRange`, `LocalDateTimeRange`, `InstantRange` and `YearMonthRange`, so a query can filter and sort by the clamped value. It answers as memory does, at the element types' extremes too ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).

### Changed

- Docs: each package's Project website link on NuGet opens the [documentation site](https://caffeinatedcoder.github.io/CodoMetis.ValueRanges/), and its README links the site and the [walkthrough](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/walkthrough.md).
- Packaging: a package's release notes on nuget.org and in Visual Studio are its version's section of its changelog, in plain text, ending with a link to the changelog at the version's tag, where they were a link to the latest changelog ([Changelog](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/CHANGELOG.md)).

### Fixed

- Docs: [What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), the READMEs and the XML docs give each in-memory operation's real reason. `Shift` and `Expand` keep a bound at `infinity`, so that reason was stale. `Length`, `Values`, `Split`, the bridge conversions and `Clamp` would take composed SQL, not a missing operator. In-memory operations run in the final `Select` only.
- Docs: the [What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where) tables list every public member a query can call. `Equals` runs as `=`. `Values` on a value set, `Count` and the indexer on a `RangeSet`, `From`, `Parse`, the NodaTime conversions, `ToString`, `GetHashCode` and `GetEnumerator` run in memory.

## [10.8.0] — 2026-12-16

Some calls answer differently: [Changed answers in 10.8.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#changed-answers-in-1080).

### Changed answers

- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` and `ExecuteUpdate` refuse a `DateRange`, `LocalDateRange` or `YearMonthRange` that ends inclusively on the last day its type holds, a range set holding one, or a value of your own type that a value converter stores as either, with `InvalidOperationException`. PostgreSQL stored that end as 10000-01-01, and the row never loaded again ([#866](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/866), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: with that switch set, `ExecuteUpdate` refuses such a value wherever a setter writes it, also inside a JSON column, and a range it builds in SQL that ends on the last day or starts after it fails the statement (`PostgresException`, `22P02`), the row unchanged ([#866](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/866), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` and `ExecuteUpdate` refuse a value of your own type that a value converter writes as Npgsql's `NpgsqlRange<DateOnly>`, or an array of it into a multirange column, ending on the last day. It was stored past 9999-12-31, and the row no longer loaded ([#891](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/891), [#921](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/921), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` refuses a date range past the last day that it writes into a domain over `daterange`, or any column whose mapping writes a range, whatever the column type is called. It was written, and the row no longer loaded. ([#919](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/919), [#921](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/921), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` that copies a date range or range set from one property inside a JSON column into another fails (`22P02`) where the range reaches past the last day. It wrote the copy, and the row no longer loaded. A document ending on `9999-12-31]` is copied as before ([#921](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/921), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: `ExecuteUpdate` that copies a JSON document, or a part of one, whole fails (`22P02`) where a float range, range set or set inside it holds a `NaN` or an infinity, or, with `Npgsql.DisableDateTimeInfinityConversions` set, a date range reaches past the last day. It wrote the copy, and the row no longer loaded ([#920](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/920), [#979](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/979), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-float-values-a-query-computes)).
- EF Core: `ExecuteUpdate` refuses a JSON property that may be null on some row copied into a required date or float range or range set, as for other range types. 10.7.0 wrote JSON `null`, and the row no longer loaded ([#939](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/939), [#984](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/984), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-executeupdate-setters-that-can-write-null-into-a-range-inside-a-json-column)).
- EF Core: with Npgsql's infinity conversions on, `ExecuteUpdate` that computes a date range or range set in SQL ending inclusively on the last day, such as from `r.Last.AddDays(1)`, or starting after it, fails (`22P02`). 10.7.0 stored `[2026-01-01,10000-01-01)`, and the row no longer loaded ([#939](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/939), [#984](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/984), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-a-statement-computes-before-the-last-day)).
- EF Core: `ExecuteUpdate` stores a date or timestamp range or range set inside a JSON column as PostgreSQL prints it under `DateStyle = ISO` and `TimeZone = UTC`, whatever the database or role declares. 10.7.0 stored `[02.01.2026,05.03.2026)` under `German, DMY`, and the row no longer loaded ([#938](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/938), [#991](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/991), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-ranges-executeupdate-wrote-into-a-json-column-under-another-datestyle)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` throws `InvalidOperationException` before it runs for a converted value, a struct or `NpgsqlRange<DateOnly>` stored as a date range ending on the last day, even in a `CASE` arm no row takes. It was written, and the row no longer loaded ([#910](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/910), [#1005](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1005), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: `ExecuteUpdate` that copies a JSON document, a part of one or one property inside it fails (`22P02`) where a float range or set there holds what no float holds: `1E+400`, `0x1p4`, a word, a NULL in a set, JSON `null` at a required property. It wrote the copy, and the row no longer loaded ([#972](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/972), [#1005](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1005), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-float-values-a-query-computes)).
- EF Core: a bound works as a join key and in `Equals`. `Where(r => r.Ints.LowerBound()!.Value.Equals(r.Number))` found no rows in 10.7.0, and a `Join` keyed on a bound threw `InvalidOperationException`. `Average` over the lower bound of an `Int32Range` is not cut to a whole number, and `ToString()` on most bounds is PostgreSQL's text ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-equals-on-a-bound-in-queries), [#1047](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1047)).
- EF Core: a range or set compared with a column whose value converter changes the value throws `InvalidOperationException`. With money kept in cents, `Prices.Contains(r.Amount)` compared 125 where memory compares 1.25, and `ExecuteUpdate` stored such a value. EF Core's own conversions, and a converter that keeps the value, still work ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-value-converters-on-columns-you-compare-with-a-range-or-set), [#1050](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1050)).
- EF Core: `ExecuteUpdate` tests each range of an array of ranges or range sets it copies, in a column or inside a JSON document, and fails (`22P02`) when one wouldn't load. 10.7.0 wrote the array, and the row no longer loaded ([#976](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/976), [#1052](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1052), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-a-statement-computes-before-the-last-day)).
- EF Core: `SaveChanges` and `ExecuteUpdate` refuse Npgsql's `NpgsqlRange<DateTime>` in a `daterange` column when it ends inclusively on 9999-12-31 or starts exclusively on it, unless that bound is `DateTime.MaxValue` and infinity conversions are on. 10.7.0 saved it, and the row no longer loaded ([#976](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/976), [#1052](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1052), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-a-statement-computes-before-the-last-day)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` and `ExecuteUpdate` refuse Npgsql's `NpgsqlRange<DateOnly>` and `NpgsqlRange<LocalDate>` when they start after the last day, `(9999-12-31,)`. 10.7.0 saved `[10000-01-01,)`, and the row no longer loaded ([#1015](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1015), [#1052](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1052), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).
- EF Core: `ExecuteUpdate` fails (`22P02`) when a `DateRange` or `RangeSet<DateRange, DateOnly>` it computes or copies has a bound before 0001-01-01, the first day of `DateOnly`. 10.7.0 stored it, and the row no longer loaded ([#1019](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1019), [#1052](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1052), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#start-date-ranges-a-statement-computes-on-0001-01-01-or-later)).
- EF Core: `ExecuteUpdate` fails (`22P02`) when it copies a `YearMonthRange`, or a range set of it, that another tool stored as `[2026-01-01,infinity)`. 10.7.0 copied it, and the row no longer loaded ([#976](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/976), [#1052](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1052), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#end-date-ranges-a-statement-computes-before-the-last-day)).
- EF Core: `ExecuteUpdate` refuses `r => null` for a range, range set or value set inside a JSON column that isn't nullable. With Npgsql's provider 10.0.3 and later 10.7.0 wrote JSON `null`, and the rows no longer loaded ([#892](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/892), [#1053](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1053), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-executeupdate-setters-that-copy-a-value-that-may-be-null-into-a-json-column)).
- EF Core: `ExecuteUpdate` that sets one property of a nullable JSON column to `null` keeps the rest of the document. On Npgsql's provider 10.0.0 to 10.0.2 it stored `NULL` as the whole document, for a property of any type, and a project that referenced only this package got 10.0.0 ([#1067](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1067), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#look-for-json-documents-executeupdate-cleared)).

### Changed

- EF Core: a JSON document that holds `null` in a required range, range set or value set fails to load with an `InvalidOperationException` that names the type, where it threw a `FormatException` about an empty string or a bare `NullReferenceException` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/efcore.md#put-a-range-or-set-inside-a-json-column), [#789](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/789), [#1053](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1053)).
- EF Core: the package requires Npgsql's EF Core provider 10.0.3 or later, and with it EF Core 10.0.4 or later. A project that pins an earlier version gets `NU1605` until it raises the pin ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#move-to-npgsqls-provider-1003-or-later), [#1067](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1067), [#1047](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1047)).

### Fixed

- EF Core: `ExecuteUpdate` tests a part of a JSON document that it writes only where the part reaches the row, not in a document that is `NULL` nor below a key the document doesn't hold as an object, such as a JSON `null`. Such a statement runs, as in 10.7.0 ([#992](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/992), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/migration.md#check-float-values-a-query-computes)).
- EF Core: `ExecuteUpdate` sets a value set inside a JSON document that a value converter stores as text. It was refused as the JSON array `to_jsonb` writes for a set ([#1025](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1025)).
- EF Core: a `GroupBy` that ends the query and is keyed on `Length`, `Clamp` or a bound works when a row has no value there, and groups those rows under `null`. `GroupBy(r => r.Seats.Length).ToListAsync()` threw for a range without an end ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/efcore.md#read-bounds-merge-ranges-and-aggregate), [#1047](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1047)).
- EF Core: a property inside a JSON column whose value converter stores your own type as a range, range set or value set can be saved, loaded and updated, where `SaveChanges` threw `InvalidCastException` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.8.0/docs/efcore.md#put-a-range-or-set-inside-a-json-column), [#892](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/892), [#1053](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1053)).

## [10.7.0] — 2026-12-12

### Fixed

- EF Core: a `YearMonthSet<T>` holding -9998-01, NodaTime's first month, writes it as `-infinity` in a SQL constant and a JSON document, as `YearMonthSet` and a parameter do. PostgreSQL refused the date it wrote with `22008` or `22009`. A JSON document written before keeps that date until it is written again ([#708](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/708)).
- EF Core: a NodaTime date or timestamp in year 0 or earlier inside a JSON column is written in PostgreSQL's era form, `0006-03-01 BC`. With the ISO text, every query casting out of the document failed with `22007` or `22008`, on every row. Documents written before still load; rewrite them for queries ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rewrite-json-documents-that-hold-a-nodatime-date-before-year-1), [#722](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/722)).

## [10.6.0] — 2026-12-08

### Fixed

- EF Core: a NodaTime date or timestamp in year 0 or earlier finds its row when EF Core writes it into the SQL as a constant, in a range, range set, value set or as an element. PostgreSQL refused the ISO year with `22008` or `22007`, or `22009` for 4714 BC; the constant now uses PostgreSQL's `BC` form ([#697](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/697)).

## [10.5.0] — 2026-11-30

### Fixed

- EF Core: `UseValueRanges()`, `UseValueRangesNodaTime()` and `AddEntityFrameworkNpgsqlValueRanges()` throw an `InvalidOperationException` naming the 11.x packages when the application loads EF Core 11 or another major. The application restored and built without a warning and failed at the first context with a `TypeLoadException` that named an Npgsql type ([#543](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/543)).
- EF Core: the message for a `YearMonthSet` column that holds a day other than a first of the month names the day as ISO text, `2024-06-02`. It wrote it in the current culture's long date pattern and words ([#552](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/552)).

## [10.4.0] — 2026-10-26

Some calls answer differently: [Changed answers in 10.4.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1040).

### Changed answers

- EF Core: on a `LocalDateRange` and its multirange, `UpperBound()` and `Clamp` read an exclusive `infinity` as 9999-12-30 in a query, as the row loads, where they returned 9999-12-31, and `LowerBoundInclusive()` is `true` at an exclusive `-infinity`. `LowerBound()` there keeps `LocalDate.MinIsoValue`, because memory's -9998-01-02 isn't a PostgreSQL date ([#502](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/502), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1040)).
- EF Core: on a `YearMonthRange` and its multirange, `UpperBound()` and `Clamp` compare with a month in a query as in memory. They read the last day of the month, so on `[2026-01,2026-01]` `UpperBound() == 2026-01` was `false` and `UpperBound() > 2026-01` was `true` ([#511](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/511), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1040)).

### Added

- EF Core: `Union`, `Add`, `Intersect` and `Except` on the NodaTime value sets, their versions with your own element type and `YearMonthSet` run as SQL. They give the deduplicated, sorted set memory gives, so a query can compare, count, group by and store the result ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `Count` on a `RangeSet` of the NodaTime ranges and of `YearMonthRange` runs as SQL, so a query can filter and sort by how many separate ranges a multirange holds ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `Clamp` runs as SQL on `LocalDateRange`, `LocalDateTimeRange`, `InstantRange` and `YearMonthRange`, so a query can filter and sort by the clamped value. It answers as memory does, at the element types' extremes too ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).

## [10.3.0] — 2026-10-25

### Changed

- Docs: each package's Project website link on NuGet opens the [documentation site](https://caffeinatedcoder.github.io/CodoMetis.ValueRanges/), and its README links the site and the [walkthrough](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/walkthrough.md).

## [10.2.0] — 2026-10-25

### Changed answers

- EF Core: `LowerBound()` and `UpperBound()` of a NodaTime range or multirange column, `YearMonthRange` included, are `NULL` in a query for an empty value and on an unbounded side, as in memory. So `== null` selects those rows, where it selected none on a required column, and `?? fallback` returns the fallback, where the row was missing ([#354](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/354), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1020)).
- EF Core: a range, multirange or value set predicate over a NULL column is `false`, so its negation keeps the row, as EF Core does for `string` and `string[]`. `!b.Period.Overlaps(p)` dropped the NULL rows, and a projected predicate threw ([#357](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/357), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1020)).
- EF Core: `Contains(T)` on a range or multirange is `false` in a query when the element is NULL: a column of a missing child in an outer join, or a nullable column read with `.Value`. Its negation dropped the row, and a projection threw ([#387](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/387), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1020)).
- EF Core: `CreateFinite`, `CreateUnboundedStart` and `CreateUnboundedEnd` over a NULL element are NULL in a query, as EF Core's own `AddDays` is. They built `empty` or `(,)`, so `Contains(v)` selected a row without the element ([#388](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/388), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1020)).

### Changed

- Packaging: a package's release notes on nuget.org and in Visual Studio are its version's section of its changelog, in plain text, ending with a link to the changelog at the version's tag, in place of a link to the latest changelog ([Changelog](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/CHANGELOG.md)).

### Fixed

- Docs: [What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), the READMEs and the XML docs give each in-memory operation's real reason. `Shift` and `Expand` keep a bound at `infinity`, so that reason was stale. `Length`, `Values`, `Split`, the bridge conversions, `Clamp`, `Intersect` and `Except` would take composed SQL, not a missing operator. In-memory operations run in the final `Select` only.
- Docs: the [What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where) tables list every public member a query can call. `Equals` runs as `=`. `Values` on a value set, `Count` and the indexer on a `RangeSet`, `From`, `Parse`, the NodaTime conversions, `ToString`, `GetHashCode` and `GetEnumerator` run in memory.

## [10.1.0] — 2026-10-19

No change in this package. The NodaTime ranges and sets get the EF Core package's fixes for an empty captured list (EF Core 10.0.2 and later) and for `RangeSet.Contains` on the planned EF Core 10.0.15 (dotnet/efcore#37081).

## [10.0.0] — 2026-10-19

### Breaking

- EF Core: the packages support PostgreSQL 16 and later. 9.x said 14 or later, but nothing older than 16 was tested ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#run-postgresql-16-or-later)).

### Fixed

- Docs: a `YearMonthRange` column holding an exclusive `infinity)` or `(-infinity` throws when it loads. Ask other tools to write an absent or inclusive bound ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#rows-written-by-other-tools)).

## [9.1.0] — 2026-10-17

No change in this package.

## [9.0.0] — 2026-10-11

Nothing was removed or renamed: [Migration from v8.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v8x).

### Breaking

- `Instant`, `LocalDateTime` and `LocalTime` in a SQL constant or JSON column carry the microsecond Npgsql binds, where they carried nine fraction digits the server rounded. The extremes (`Instant.MinValue`, `MaxValue`, and the `MinIsoValue` and `MaxIsoValue` of `LocalDate` and `LocalDateTime`) are `-infinity` and `infinity`, where they were invalid SQL such as `-9998-01-01` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v8x)).
- A non-ISO element of `LocalDateSet<T>`, `LocalDateTimeSet<T>` or `YearMonthSet<T>` throws as a query operand, where it was bound as the ISO date its fields spell, so a Julian January matched rows holding ISO January.

### Fixed

- The NodaTime types inside a `ToJson()` column save and query, as the core types do. `YearMonthRange`, its multirange, `YearMonthSet` and `YearMonthSet<T>` are written as month-aligned dates (`[2026-01-01,2026-06-30]`), which the `daterange` and `date[]` casts read, and reads check the alignment ([JSON columns](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md)).
- A compiled model works through the public `YearMonthRangeJsonValueReaderWriter`, `YearMonthRangeSetJsonValueReaderWriter` and `YearMonthSetJsonValueReaderWriter`. `--nativeaot` generation isn't supported yet.
- A `LocalDateRange` or `LocalDateTimeRange` element operand in another calendar is converted to ISO, where it missed its row or threw inside Npgsql.

## [8.0.0] — 2026-08-17

No change in this package. The NodaTime ranges get the core package's `RangeSet.Except` fix.

## [7.0.0] — 2026-08-17

Nothing was removed or renamed: [Migration from v6.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v6x).

### Breaking

- The core package's three range fixes change what the NodaTime ranges answer in memory: `Contains` with an empty range, `IsStrictlyLeftOf` and `IsStrictlyRightOf` for a range unbounded at its start, and `Except` between ranges unbounded in opposite directions. No translation changed.

### Added

- **Mappings for the NodaTime wrapper sets**: `LocalDateSet<T>` to `date[]`, `LocalDateTimeSet<T>` to `timestamp[]`, `InstantSet<T>` to `timestamptz[]`, `LocalTimeSet<T>` to `time[]` and `YearMonthSet<T>` to a month-aligned `date[]`. `UseValueRangesNodaTime()` registers them.
- Each one writes and parses elements with its ISO pattern, so a corrupt element fails when stored or read. `YearMonthSet<T>` checks month alignment on read, as `YearMonthSet` does.

## [6.3.0] — 2026-08-16

No change in this package. `RangeSet<LocalDateRange, LocalDate>.IsFinite()` and `IsInfinity()` translate through the base package.

## [6.2.1] — 2026-08-16

No change in this package. The NodaTime ranges get the core package's `IsAdjacentTo` fix.

## [6.2.0] — 2026-08-16

No change in this package, but it inherits two changes.

### Breaking

- JSON: a `null` NodaTime range reads back as `null`, where it threw `JsonException`. See the NodaTime package's 6.2.0.

### Fixed

- `Count` over `Holidays.Union(other).Remove(d)` fails translation in a filter and runs in memory in a projection, where it counted shared elements twice.

## [6.1.0] — 2026-08-15

No change in this package.

## [6.0.0] — 2026-08-14

No breaking changes.

### Added

- **NodaTime value set columns**: `LocalDateSet` → `date[]`, `LocalDateTimeSet` → `timestamp[]`, `InstantSet` → `timestamptz[]`, `LocalTimeSet` → `time[]` (no `CREATE TYPE` needed) and `YearMonthSet` → a month-aligned `date[]`, with the set operations in SQL as for the core sets.

## [5.0.0] — 2026-08-13

No breaking changes.

### Added

- **`YearMonthRange` columns**, stored as a month-aligned `daterange`, so no custom database type is needed and every operator runs in SQL.

## [4.1.0] — 2026-08-12

The first release of this package.

### Added

- **NodaTime range columns**: `LocalDateRange` to `daterange`, `LocalDateTimeRange` to `tsrange` and `InstantRange` to `tstzrange`, and their multiranges, through `Npgsql.EntityFrameworkCore.PostgreSQL.NodaTime`, with the range operations in SQL as for the core types.
- Turn it on with `npgsql.UseValueRangesNodaTime()`, which also turns on `UseNodaTime()` and `UseValueRanges()`.
