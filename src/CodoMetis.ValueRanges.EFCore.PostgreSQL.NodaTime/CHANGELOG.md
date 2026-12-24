# Changelog — CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime

The changes that affect the NodaTime EF Core package. The [root changelog](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/CHANGELOG.md)
covers all four packages, which share one version number and release together.

## [10.9.0] — 2026-12-25

Some calls answer differently: [Changed answers in 10.9.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.9.0/docs/migration.md#changed-answers-in-1090).

### Changed answers

- EF Core: a part of a bound, such as `Month`, `Year` or `AddDays(…)`, answers as memory does at the first and last values, however the query carries the bound. `UpperBound()!.Value.Month == 12` matched no row at `DateOnly.MaxValue` in 10.8.0, and `Year` threw ([#1054](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1054), [#1056](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1056), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v10.9.0/docs/migration.md#check-date-parts-of-bounds-at-the-first-and-last-values)).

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
- EF Core: `ExecuteUpdate` sets a value set inside a JSON document that a value converter stores as text. It was refused as the JSON array `to_jsonb` writes for a set; for such a set `to_jsonb` writes the converter's text, which the document holds ([#1025](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1025)).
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
