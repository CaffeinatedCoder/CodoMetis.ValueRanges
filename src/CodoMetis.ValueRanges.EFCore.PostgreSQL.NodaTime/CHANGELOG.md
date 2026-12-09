# Changelog — CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime

The changes that affect the NodaTime EF Core package. The [root changelog](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/CHANGELOG.md)
covers all five packages, which share one version number and release together.

## [11.0.0-preview.4]

No change in this package.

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
