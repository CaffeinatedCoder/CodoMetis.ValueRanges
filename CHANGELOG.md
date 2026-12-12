# Changelog

All notable changes to CodoMetis.ValueRanges and its packages.

The five packages share one version number (the `Version` property in `Directory.Build.props`) and
are released together, so a version appears here even when a package saw no change in it. Each
package also has its own `CHANGELOG.md` with the entries that affect it. Versions follow
[Semantic Versioning](https://semver.org/). Entries are newest first.

A version's section is the GitHub release's notes. Each line is one change: what happens now, what
to do about it, and a link to the guide with the detail. [CONTRIBUTING.md](CONTRIBUTING.md#changelog)
has the rules.

## [11.0.0]

## [11.0.0-preview.5] — 2026-12-12

One query throws where it ran in the database: [Migration from v10.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v10x).

### Breaking

- EF Core: a `Float32Range.Length` compared with a `double` `NaN`, inlined or as a parameter, throws `ArgumentException`, as one compared with `float.NaN` does. Through the conversion to `double` it ran in SQL, where `NaN` sorts above every number, and matched every row ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-float32rangelength-compared-with-a-double-nan), [#734](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/734)).

### Fixed

- JSON: reading into a sealed variant (`Int32Range.Finite`) refuses a malformed literal, or one of another shape such as `"empty"`, with a `LiteralFormatException` naming the variant as its `TargetType`, as the variant's type converter does. A malformed literal named the union, and one of another shape had no inner exception ([#738](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/738)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` checks only the properties a modified entity writes for a date range ending on the last day. An attached entity holding one in a property that wasn't modified threw, though EF Core doesn't write that column ([#733](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/733)).
- EF Core: a `null` test of `ToDateSet()` and its siblings over a nullable column builds the list, alone or beside other conditions, so a range set with an unbounded range fails with `Cannot enumerate`, as memory throws. The test read only the column and answered. Over a required column EF Core still answers it with a constant ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#list-the-values-of-a-range-set-with-toint32set), [#736](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/736)).
- EF Core: `LongCount` over a value set's `Values`, a range set, a range's `Values()` or its `Split(step)` reads `count(*)` as the `bigint` it is, where it cast the count to `integer` and raised past 2,147,483,647 elements ([#739](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/739)).
- EF Core: a question over `Split(step)` whose `TimeSpan` or `Duration` step is an `interval` or `time` read from the row, `b.Opening.Split(b.Opening.Length!.Value).Any()`, runs as SQL. In a filter it didn't translate, and inside a range set's question PostgreSQL refused it. A step column stored another way throws `InvalidOperationException` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#740](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/740)).
- EF Core: a question over a value set's `Values`, a range set, a range's `Values()` or its `Split(step)` named with query syntax's `let` (`let codes = b.Codes.Values where codes.Any(…)`) runs as SQL, as the direct question does, where it didn't translate ([#741](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/741)).
- EF Core: a question over `Split(step)` of a `DateTimeRange` or `DateTimeOffsetRange` holding only `MinValue`, stored `[-infinity,-infinity]`, sees the one piece memory cuts, where it saw none ([#742](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/742)).
- EF Core: a question over the `Values` of a decimal or float set sees the first copy of each value, as the set loads. Over a column another tool wrote `{1.0,1.00}`, a lambda that reads the scale (`v.ToString() == "1.00"`) matched the second copy, which the loaded set doesn't have ([#743](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/743)).
- EF Core: `Split(step)` of a `DecimalRange` in a question answers where a step lands exactly on the range's end, which it refused, and refuses a range where `decimal` rounds `n × step`, where it answered with boundaries memory doesn't have ([#744](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/744)).
- NodaTime: `LocalDateRange.CreateFiniteStrict()` and `LocalDateTimeRange.CreateFiniteStrict()` read each bound as its ISO day before comparing them, as `CreateFinite()` does. Ordered bounds in two calendars, a Julian start and a later ISO end, threw NodaTime's `ArgumentException` ([#735](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/735)).
- NodaTime: `LocalDateRange` and `LocalDateTimeRange`, and their range sets, read an element in another calendar as its ISO value in `Contains` and the other element questions, as `LocalDateSet` does. They threw NodaTime's "same calendar system" `ArgumentException`. `YearMonthRange` refuses a non-ISO element, and `CreateFiniteStrict` a non-ISO bound, with the message `CreateFinite` gives ([#767](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/767)).
- Docs: a question over a date range's `Values()` sees the first and last date as `-infinity` and `infinity`. A lambda reading their `Day`, `Month`, `DayOfWeek` or `DayOfYear` counts them out in the database, `Year` fails the query (`22003`), and `==` agrees with memory ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#730](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/730)).
- Docs: scaling a `TimeSpan` length by a number in a query, as in `Length!.Value / 2` or a `Split` step built from it, throws (`InvalidCastException`), because Npgsql gives the number the `interval` mapping ([npgsql/efcore.pg#4189](https://github.com/npgsql/efcore.pg/issues/4189)). Move the number to the other side of a comparison, or add and subtract a `TimeSpan`, which runs as SQL ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#771](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/771)).

## [11.0.0-preview.4] — 2026-12-09

The factory interfaces grew, some calls answer differently or throw where they didn't, and some queries now run in the database: [Migration from v10.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v10x).

### Breaking

- Value sets: `StringSet` and `StringSet<T>` refuse an element holding a lone UTF-16 surrogate, as they refuse a NUL: `From` and `Add` throw `ArgumentException` and parsing fails, where JSON wrote it as U+FFFD and the set failed when saved ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md#parse-and-print-literals), [#595](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/595)).
- Ranges: `IRangeFactory<TRange, T>`, `IRangeSetFactory<TSet, TRange, T>` and `IValueSetFactory<TSet, T>` extend `ISpanFormattable` and `IUtf8SpanFormattable`, with no default, so a range type of your own that implements `IRangeFactory` needs both `TryFormat` methods. Only the shipped types can implement the other two ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#if-you-implement-irangefactory-yourself), [#41](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/41)).
- Ranges: `RangeAgg()` and `RangeIntersectAgg()` over ranges are one generic method each in `RangeAggregateExtensions`, for every range type, the NodaTime ones included, and take a source with `null` ranges without a warning. Source that calls them compiles as before; recompile, since the per-type overloads and `NodaTimeRangeAggregateExtensions` are gone ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#recompile-calls-to-rangeagg-and-rangeintersectagg-over-ranges), [#549](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/549)).
- Ranges: `Float64Range.FormatValue()` and `Float32Range.FormatValue()` read an empty format as no format and write the literal's text, as every other type does. With `""` they wrote the provider's text, such as `1,5` under `de-DE`. The range literal is unchanged ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-formatvalue-on-the-float-ranges-with-an-empty-format), [#655](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/655)).
- Ranges: `Length` is `null` for a range with a bound that stands for PostgreSQL's infinity, such as `DateOnly.MaxValue` or `DateTime.MinValue`, as `Shift` and `Expand` read it. It measured to that value, so `Length > 30` is now `false` for such a range: write `Length is null or > 30` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-length-on-a-range-that-reaches-an-infinity), [#662](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/662)).
- Ranges: a `DateRange` that starts on 0001-01-02, which is how a column holding `(-infinity,x)` loads, starts at PostgreSQL's `-infinity`, as one that ends on 9999-12-30 ends at `infinity`. Its `Length` is `null`, and `Shift` and `Expand` keep the start in place. All three read it as a date ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-length-on-a-range-that-reaches-an-infinity), [#664](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/664)).
- Ranges: `DecimalRange.Length` is `End - Start` as `decimal` subtraction gives it, and `null` exactly where that subtraction overflows. For a range whose span is within half a unit of `decimal.MaxValue` it threw `OverflowException`, as for `[-1.5,79228162514264337593543950334]`, or was `null` where the subtraction gives `decimal.MaxValue`, as for `[decimal.MinValue,0.09999997]` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-decimalrangelength-next-to-decimalmaxvalue), [#670](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/670)).
- Literals: a number too large for its element type (`[0,2147483648]` as an `Int32Range`, `{1e30}` as a `DecimalSet`) is refused as a `LiteralFormatException` holding the whole input, through `Parse`, the type converters and JSON, where it is the `JsonException`'s inner exception. `Parse` and the type converters threw a bare `OverflowException` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#catch-formatexception-for-a-number-too-large-in-a-literal), [#737](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/737)).
- EF Core: a final `Select` that calls `Any`, `All` or `Count` on a range set runs in the database. Without a lambda it loaded the set and answered in memory; with one it failed, as it still does for a lambda that can't run as SQL ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-questions-about-a-sets-elements-in-a-final-select), [#94](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/94)).
- EF Core: a final `Select` that calls `Any`, `All` or `Count` on a value set's `Values` runs in the database. Without a lambda it loaded the set and answered in memory; with one it failed, as it still does for a lambda that can't run as SQL ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-questions-about-a-sets-elements-in-a-final-select), [#95](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/95)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` refuses a `DateRange`, `LocalDateRange` or `YearMonthRange` that ends inclusively on the last day its type holds, and a range set holding one, with `InvalidOperationException`. The row was saved and never loaded again, because PostgreSQL stores that end as 10000-01-01 ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off), [#627](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/627)).
- EF Core: `ToInt32Set()`, `ToInt64Set()`, `ToDateSet()`, `ToLocalDateSet()` and `ToYearMonthSet()` run in the database, so a filter over them translates, and a final `Select` of them runs there too. A range set with an unbounded range fails with a `PostgresException` where it threw `NotSupportedException`. Call `AsEnumerable()` first for the in-memory answer ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#list-the-values-of-a-range-set-with-toint32set), [#650](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/650), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-a-final-select-of-toint32set-and-its-siblings)).
- EF Core: a final `Select` that calls `Any`, `All` or `Count` on a range column's `Values()` runs in the database. A lambda that can't run as SQL throws `InvalidOperationException`, and an unbounded range fails with `PostgresException` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-questions-about-a-sets-elements-in-a-final-select), [#651](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/651)).
- EF Core: a final `Select` that calls `Any`, `All` or `Count` on a range column's `Split(step)` runs in the database. A lambda that can't run as SQL throws `InvalidOperationException`, and an unbounded range fails with `PostgresException`, as do the steps memory alone can cut ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-questions-about-a-sets-elements-in-a-final-select), [#652](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/652)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` refuses a `DateRange`, `LocalDateRange` or `YearMonthRange` that ends inclusively on the last day its type holds, and a range set holding one, as `SaveChanges` does, with `InvalidOperationException` and the row unchanged. It wrote the row, which never loaded again ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off), [#710](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/710)).
- EF Core: with `Npgsql.DisableDateTimeInfinityConversions` set, `ExecuteUpdate` also refuses a date range ending inclusively on the last day when it sets a property inside a JSON column or writes it through a condition. Inside a JSON column it wrote `10000-01-01` into the document, which then never loaded ([#731](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/731)).

### Added

- Ranges: `CreateFiniteStrict()` on every range type and on `IRangeFactory<TRange, T>` (a `static virtual`). It answers as `CreateFinite()` does, except that a start after the end throws `ArgumentException` naming both bounds, where `CreateFinite()` gives `Empty`. In an EF Core query it is PostgreSQL's range constructor without the guard, so an inverted row raises `22000` there too ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md#create-a-range), [#429](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/429)).
- Value sets: `IStoredValueRebuild<TSelf, TPrimitive>`. A wrapper element that implements it is read from an array column through `FromStored`, without its rules, so a rule tightened after rows were written no longer stops them loading; saving and binding the element agree, and every input (the literal, JSON, a JSON column) still runs `Parse`. `YearMonthSet<T>` hands it the month ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md#load-stored-values-after-a-rule-tightens), [#488](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/488)).
- Literals: every range, range set and value set is `ISpanFormattable` and `IUtf8SpanFormattable`. `TryFormat` writes exactly the text `ToString(format, provider)` returns, in UTF-16 or UTF-8, and returns `false` with nothing counted when the destination is too small. `TryFormatValue`, a `static virtual` on `IRangeFactory<TRange, T>` and `IValueSetFactory<TSet, T>`, writes one element as `FormatValue` does ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#print-a-range-as-a-literal), [#41](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/41)).
- Literals: `LiteralFormatException`, a `FormatException` thrown for every refused literal of a range, a range set or a value set, through `Parse`, the type converters and JSON (as the `JsonException`'s `InnerException`). `Input` holds the whole literal, which the message cuts to 64 characters, and `TargetType` the type it was read as. Messages are unchanged ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#when-a-literal-does-not-parse), [#44](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/44)).
- EF Core: `Any`, `All`, `Count` and `LongCount` over a range set's ranges, with or without a lambda and after `Where`, run as SQL over `unnest`. A lambda that can't run as SQL throws a message that says how to ask the question in memory: select the set, and ask it after `AsEnumerable()` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#94](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/94)).
- EF Core: `Any`, `All`, `Count` and `LongCount` over a value set's `Values`, with or without a lambda and after `Where` and `Select`, run as SQL over `unnest`. A lambda that can't run as SQL throws a message that says how to ask the question in memory: select the set, and ask it after `AsEnumerable()` ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#95](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/95)).
- EF Core: `ExecuteUpdate` sets a nullable range, range set or value set inside a JSON column to `null`, writing JSON `null` as `SaveChanges` does. It failed with `42804` or was refused. On a property that isn't nullable it is refused ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#put-a-range-or-set-inside-a-json-column), [#327](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/327), [#72](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/72)).
- EF Core: `Any`, `All`, `Count` and `LongCount` over `Values()` and `Values(step)` of a discrete range column, with or without a lambda, run as SQL over `generate_series`. An unbounded range or a step of zero or less fails the query ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#651](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/651)).
- EF Core: `Any`, `All`, `Count` and `LongCount` over `Split(step)` of a range column, with or without a lambda, run as SQL over `generate_series`, one row per piece, on `Int32Range`, `Int64Range`, `DecimalRange`, `DateRange`, `YearMonthRange`, `TimeRange`, `DateTimeRange`, `DateTimeOffsetRange` and `InstantRange`. `Split` by a function or a `Period`, and on `Float64Range` and `Float32Range`, runs in memory ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#652](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/652)).
- EF Core: `Length` on `TimeRange` and `DecimalRange` runs as SQL, so a query can filter and sort by how long a window is or how wide a price band is. A `DecimalRange` length is rounded in the database to the digits a `decimal` holds, as .NET's subtraction rounds it, and is `null` where that subtraction overflows ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#669](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/669)).
- EF Core: `Length` on `DateTimeRange`, `DateTimeOffsetRange` and the NodaTime `InstantRange` runs as SQL, so a query can filter and sort by how long a booking is. A range with a bound at `infinity` or `-infinity` measures `null` in the database as it does in memory ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#684](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/684)).
- EF Core: `Length` on `DateRange` and the NodaTime `LocalDateRange` runs as SQL, so a query can filter and sort by how many days a range covers. A range with a bound at `infinity` or `-infinity`, or one that loads as starting on 0001-01-02 or ending on 9999-12-30, measures `null` in the database as it does in memory ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#689](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/689)).
- EF Core: `Length` on the NodaTime `YearMonthRange` runs as SQL, so a query can filter and sort by how many months a range covers. A range that starts at `-infinity` or ends in 9999-12 measures `null` in the database as in memory, and so does a row that isn't month-aligned ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#691](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/691)).
- EF Core: `Length` on `Float64Range` and `Float32Range` runs as SQL, so a query can filter and sort by how wide a band is. The database returns memory's `double` or `float` bit for bit, and `Infinity` where the difference overflows, where PostgreSQL fails with an overflow error. A query that compares a float length with `NaN` throws ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#693](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/693)).

### Changed

- Packaging: CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit references `CodoMetis.EFCore.SchemaKit.PostgreSQL` 11.0.0-preview.5 exactly, the version it was compiled and tested against ([#671](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/671)).

### Fixed

- EF Core: a NodaTime date or timestamp in year 0 or earlier finds its row when EF Core writes it into the SQL as a constant, in a range, range set, value set or as an element. PostgreSQL refused the ISO year with `22008` or `22007`; the constant now uses PostgreSQL's `BC` form ([#626](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/626)).
- EF Core: a `YearMonthSet<T>` holding -9998-01, NodaTime's first month, writes it as `-infinity` in a SQL constant and a JSON document, as `YearMonthSet` and a parameter do. PostgreSQL refused the date it wrote with `22008` or `22009`. A JSON document written before keeps that date until it is written again ([#701](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/701)).
- EF Core: a NodaTime date or timestamp in year 0 or earlier inside a JSON column is written in PostgreSQL's era form, `0006-03-01 BC`. With the ISO text, every query casting out of the document failed with `22007` or `22008`, on every row. Documents 10.x wrote still load; rewrite them for queries ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rewrite-json-documents-that-hold-a-nodatime-date-before-year-1), [#712](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/712)).
- EF Core: a question over a range's `Values()` or `Split(step)` whose lambda can't run as SQL throws the plugin's `InvalidOperationException`, not "No coercion operator". The message and the guide now say to select the set and ask after `AsEnumerable()`: their advice, `ToArray()` before the operator, failed too ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where), [#729](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/729)).
- EF Core: `ExecuteUpdate` refuses a `null` written through a condition (`r => r.Id > 0 ? null : r.Doc.Period`) into a range or range set inside a JSON column that isn't nullable, as it refuses a `null` constant. It wrote JSON `null`, and the row no longer loaded ([#732](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/732)).
- Docs: a logging template writes a range set as its ranges joined by `", "`, and the empty set as nothing, because `Microsoft.Extensions.Logging` joins any sequence. The guide said it wrote the literal; pass `set.ToString()` for that ([Print a range as a literal](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#print-a-range-as-a-literal), [#711](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/711)).

## [11.0.0-preview.3] — 2026-11-30

### Added

- Docs: a schema filter for Swashbuckle, to copy into your API, describes a range, range set or value set as it is sent, as the transformer for `Microsoft.AspNetCore.OpenApi` does ([Swashbuckle](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#swashbuckle), [#49](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/49)).
- EF Core: a fifth package, `CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit`, adds **`Overlaps`** to SchemaKit's exclusion constraints for every range and range set type, NodaTime's included. `pg.Exclusion(pg.Equal(b => b.RoomId).Overlaps(b => b.Period))` replaces `WithUncheckedOperator(b => b.Period, "&&")` and does not compile for any other property ([Reject overlapping rows](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-an-exclusion-constraint)).

### Fixed

- Docs: the EF Core packages say that a compiled model works with every type and that its Native AOT form (`--nativeaot`, and `--precompile-queries`, which needs it) does not, with the error it fails with ([Use a compiled model](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#use-a-compiled-model), [#209](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/209)).
- EF Core: a set built inline in a query from an array, `Int32Set.From(new[] { 1, 2 })`, translates as the set it builds. Since C# 14 that call takes a span, and EF Core threw while evaluating it. An array of captured variables is refused with what to write instead ([#583](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/583)).
- EF Core: a range set column projected as `IReadOnlyList<TRange>`, `IReadOnlyCollection<TRange>`, `IEnumerable<TRange>` or `IRangeSet<TRange, T>`, by a cast or a DTO member of that type, loads the set. It failed on the server with `42846: cannot cast type datemultirange to daterange[]` ([#585](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/585)).
- Docs: MVC doesn't bind a range set from a header, since it splits the header at commas, and the guide said header parameters were fine. A minimal API binds it; in MVC, take the header as a `string` and call `Parse` ([Bind a range from configuration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#bind-a-range-from-configuration), [#584](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/584)).

## [11.0.0-preview.2] — 2026-11-30

The range set type was renamed, one kind of switch stops compiling, and some calls answer differently: [Migration from v10.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v10x).

### Breaking

- Ranges: each range type has its own range set type, `Int32RangeSet`, `DateRangeSet` and so on, and the generic `RangeSet<TRange, T>` and `RangeSet.Create` are gone. Replace `RangeSet<(\w+)Range, [\w.]+>` with `$1RangeSet`; `Union` and `Except` return the new type with no type argument written, and literals and JSON are unchanged ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rename-rangesettrange-t-to-the-ranges-own-set-type)).
- Ranges: `RangeSetJsonConverter` and `RangeSetTypeConverter` name the set type first, `RangeSetJsonConverter<DateRangeSet, DateRange, DateOnly>`, and `RangeAgg` and `RangeIntersectAgg` over sets take one type argument, the set type. Generic code over a range set names it as a type parameter ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rename-rangesettrange-t-to-the-ranges-own-set-type)).
- EF Core: a multirange column is mapped from the range's own set type, `DateRangeSet` where it was `RangeSet<DateRange, DateOnly>`. Rename the property types. Migrations and the model snapshot need no change, since they name the provider type. Column types and SQL are unchanged, so no new migration follows ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rename-rangesettrange-t-to-the-ranges-own-set-type)).
- EF Core: a final `Select` of `ToRangeSet()` runs in the database, where it ran in memory and returned the range set. A set holding `int.MaxValue` or `long.MaxValue` fails there with `integer out of range`, and a few results at a date type's ends don't load or count one range more. Call `AsEnumerable()` first for the in-memory answer ([#487](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/487), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-a-final-select-of-torangeset-at-the-ends-of-a-domain)).
- Ranges: `Intersect`, `Gap`, `Merge`, `Union` and `Except` throw `ArgumentNullException` for a `null` range on either side, and so do a range set's `Union`, `Intersect`, `Except`, `Gaps(window)` and operators. Some calls returned `empty` or the other range, others threw `NullReferenceException`. `Clamp` returns `null` for a `null` range ([#350](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/350), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#guard-the-combining-methods-against-a-null-range)).
- Ranges: a switch expression over a range's five kinds that has a `null` arm and a last `_` arm no longer compiles (`CS8510`). The compiler now knows the five are all there are, so nothing is left for that arm. Remove it. A record derived from a range type no longer compiles either (`CS9382`) ([#149](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/149), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#remove-the-last-arm-of-a-switch-that-also-handles-null)).
- Value sets: `StringSet` and `StringSet<TElement>` sort by Unicode code point, where they sorted by UTF-16 code unit. A set that holds a character at or above U+10000, such as an emoji, beside one from U+E000 to U+FFFF changes the order of `Values`, its literal and its JSON array ([#479](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/479), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rewrite-stored-string-sets-that-are-in-the-old-order)).
- EF Core: a `StringSet` or `StringSet<TElement>` row that 10.x stored with an emoji beside a character from U+E000 to U+FFFF is in the old order, in a `text[]` column and inside a JSON column. Until you rewrite it, `==` against a set built in 11.0.0 is `false` in the database. One `UPDATE` for each rewrites those rows ([#479](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/479), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rewrite-stored-string-sets-that-are-in-the-old-order)).
- JSON: a property declared as `IRangeFactory<TRange, T>` or `IValueSetFactory<TSet, T>` is written as the range's literal or the set's array, where it was written as `{}` with no error. The new `IRangeSetOperations<TSet>` and `IRangeSetFactory<TSet, TRange, T>` write the set's literal too. Reading into one still throws `NotSupportedException` ([#579](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/579), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-json-for-a-property-declared-as-a-factory-interface)).

### Added

- Ranges: `IRangeSet<TRange, T>`, `IRangeSetOperations<TSet>`, `IRangeSetFactory<TSet, TRange, T>` and `IRangeSetProducer<TRange, T, TSet>` let generic code read, combine and build any range set ([Generic code](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md#write-code-that-works-for-any-range-set)).
- EF Core: `ToRangeSet()` on `Int32Set`, `Int64Set`, `DateSet`, `LocalDateSet` and `YearMonthSet` runs as SQL, so a set column can go under the range operators, as in `b.Days.ToRangeSet().IsContainedBy(b.Stay)` ([Ask a range question of a set](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#ask-a-range-question-of-a-set-with-torangeset)).
- Ranges: every range type is a `closed` record (C# 15), so the compiler checks a switch over its five kinds. Five arms are complete with no `_ => throw`, and `CS8509` names a kind you left out. The check needs C# 15, the default of a `net11.0` project ([Pattern matching](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md#the-compiler-checks-that-your-switch-is-complete)).
- EF Core: `Union`, `Add`, `Intersect` and `Except` on `StringSet` and `StringSet<TElement>` give the deduplicated, sorted set in SQL, sorted by `convert_to(x, 'UTF8')`. So `GroupBy`, `Distinct`, `OrderBy`, a `Union` of queries, `Contains` over several sets and an `ExecuteUpdate` value run over one, where they threw ([Combine sets with `Union`](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#combine-sets-with-union)).
- EF Core: the package is tested beside `CodoMetis.EFCore.SchemaKit.PostgreSQL` 11.0.0-preview.3, the EF Core 11 successor of `EFCore.ComplexIndexes`. Its exclusion constraints and GiST indexes work over a `DateRange`, a range set and a `TimeRange` column, declared with `WithUncheckedOperator(x => x.Period, "&&")` ([Reject overlapping rows with an exclusion constraint](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-an-exclusion-constraint)).

### Fixed

- EF Core: `migrations add` works a second time for a model with a `TimeRange`, `Float64Range` or `Float32Range` column, or a range set of one. It failed with a `NullReferenceException`, because nothing mapped the `NpgsqlRange<T>` property a snapshot records for a custom range type. `MapRange` is no longer needed ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#use-migrations-with-a-custom-range-type), [#561](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/561)).
- Ranges: `Shift` and `Expand` throw the documented `OverflowException` under every culture when a bound would land on the day that stands for infinity. Under `ar-SA` they threw `ArgumentOutOfRangeException`, because the message formatted the day with the current culture. A message now names a value as its literal text, `9999-12-30` ([#552](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/552)).
- EF Core: `DateRange.IsoWeek` over a column translates under every culture. Under `ar-SA` translation threw `ArgumentOutOfRangeException`, and under `th-TH` the message the SQL raises named the year 10542. EF Core caches the SQL, so the first culture to translate a query decided its text ([#552](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/552)).

## [11.0.0-preview.1] — 2026-11-28

The first preview of the 11 line: the same public API as 10.4.0, on .NET 11. Nothing was removed or renamed. The 10.x line stays on .NET 10 ([Branches and releases](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/CONTRIBUTING.md#branches-and-releases)).

### Breaking

- All four packages target `net11.0` and need the .NET 11 runtime, one target framework per line; the EF Core packages reference EF Core 11.0.0 and `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0, which brings the Npgsql 11 driver. PostgreSQL 16 or later, as in 10.x.
- Ranges: `RangeAgg()` and `RangeIntersectAgg()` skip a `null` range or set, as `range_agg` and `range_intersect_agg` skip a NULL row. With a `null` after another range, `RangeIntersectAgg()` returned `empty`, or threw after `(,)`, and `RangeAgg()` threw unless an input was `(,)` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-rangeagg-and-rangeintersectagg-over-null-ranges)).
- Ranges: `RangeSet.From`, a collection expression and `RangeSet.Create` throw `ArgumentException` for a `null` range, where they built a set holding `null`, whose `IsEmpty()` was `false`. `Union` and `Except` called on a `null` range throw too ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#keep-null-out-of-a-range-set)).
- Ranges: a predicate called on a `null` range, or given a `null` range or set, returns `false`, as a query does over a NULL column. `Contains(Empty)`, `IsContainedBy((,))` and `(,).Contains(null)` returned `true`, and `Contains(T)` and a `null` set operand threw ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-predicates-over-a-null-range-or-a-null-column)).
- EF Core: `EFCore.ComplexIndexes.PostgreSQL` 5.x stays on EF Core 10 and can't be installed beside the 11 packages. Its successor, `CodoMetis.EFCore.SchemaKit.PostgreSQL`, is a preview and not tested beside this package yet ([#333](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/333)). Until then, stay on 10.x for exclusion constraints or add them with explicit SQL. Temporal keys are Npgsql's own on EF Core 11 ([Exclusion constraints](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-an-exclusion-constraint)).
- EF Core: `LowerBound()` and `UpperBound()` in a query are `NULL` for an empty range or set and on an unbounded side, as in memory. So `== null` selects those rows, where it selected none on a required column, and `?? fallback` returns the fallback, where the row was missing ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-bound-comparisons-with-null-in-queries)).
- EF Core: a range, multirange or value set predicate over a NULL column is `false`, so its negation keeps the row, as EF Core does for `string` and `string[]`. `!b.Period.Overlaps(p)` dropped the NULL rows, and a projected predicate threw ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-predicates-over-a-null-range-or-a-null-column)).
- EF Core: `Contains(T)` on a range or multirange is `false` in a query when the element is NULL: a column of a missing child in an outer join, or a nullable column read with `.Value`. Its negation dropped the row, and a projection threw ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-predicates-over-a-null-range-or-a-null-column)).
- EF Core: `CreateFinite`, `CreateUnboundedStart` and `CreateUnboundedEnd` over a NULL element are NULL in a query, as EF Core's own `AddDays` is. They built `empty` or `(,)`, so `Contains(v)` selected a row without the element ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-predicates-over-a-null-range-or-a-null-column)).
- EF Core: a value set `Union` with a NULL set, or `Remove` with a NULL set or element, is NULL in a query, as `Where(… == null)` already said. A `Select` loaded the other set instead, for a nullable column, a missing outer-join child or a `null` parameter ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-value-set-union-and-remove-over-null-in-queries)).
- EF Core: any `Compare(x, y)` over ranges or sets, `RangeLowerBoundComparer.Compare` and every other `IComparer` included, runs in memory only in a query, as the method called. A filter or an ordering fails translation. In SQL it compared in the range order, so `Compare(r.Period, p) == 0` missed rows with the same lower bound ([#464](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/464), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#move-rangelowerboundcomparer-out-of-queries)).
- EF Core: a `StringSet` or `StringSet<TElement>` property with a collation that may not compare bytes throws when the model is built, and so does `EF.Functions.Collate` over one in a query. Under a case-insensitive collation, `Contains("a")` matched `{A}` and `Remove("a")` deleted `A`, unlike in memory ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-string-set-columns-with-a-collation)).
- EF Core: a query that compares a `StringSet` or `StringSet<TElement>` with a value whose column has a collation that may not compare bytes, or with `EF.Functions.Collate(value, …)` under one, throws and names the collation. PostgreSQL compares under the collation of either side, so `Contains(g.Owner)` matched `{A}` for `"a"` on a case-insensitive `Owner`, and `Remove(g.Owner)` in `ExecuteUpdate` deleted `A` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-string-set-columns-with-a-collation)).
- EF Core: on a `DateRange`, a `LocalDateRange` and their multiranges, `LowerBound()`, `UpperBound()`, `LowerBoundInclusive()` and `Clamp` read an exclusive `infinity` or `-infinity` in a query as the row loads. On `[2026-01-01,infinity)`, `UpperBound()` returned 9999-12-31 where memory gives 9999-12-30 ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-date-bounds-at-an-exclusive-infinity-in-queries)).
- EF Core: on a `YearMonthRange` and its multirange, `UpperBound()` and `Clamp` compare with a month in a query as in memory. They read the last day of the month, so on `[2026-01,2026-01]` `UpperBound() == 2026-01` was `false` and `UpperBound() > 2026-01` was `true` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-yearmonthrange-upper-bounds-compared-in-queries)).

### Added

- EF Core: Npgsql 11's own temporal keys accept the range and multirange columns this package maps. `HasKey(…).WithoutOverlaps()` and `WithPeriod()` foreign keys work over a `DateRange`, a `TimeRange` or a `RangeSet`, on PostgreSQL 18 with `SetPostgresVersion(18, 0)` ([Temporal keys](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-npgsqls-temporal-keys-postgresql-18)).
- EF Core (NodaTime): Npgsql 11's own temporal keys accept `YearMonthRange` and the NodaTime range and multirange columns. `HasKey(…).WithoutOverlaps()` and `WithPeriod()` foreign keys work over them on PostgreSQL 18 with `SetPostgresVersion(18, 0)` ([Temporal keys](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-npgsqls-temporal-keys-postgresql-18)).
- EF Core: `Length` on `Int32Range` and `Int64Range` runs as SQL, so a query can filter and sort by it. It counts the integers as memory does: 0 for the empty range, and `null` for an unbounded side or, on `Int64Range`, a count larger than `long.MaxValue` ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `Clamp` on `Int32Range`, `Int64Range` and `DecimalRange` runs as SQL, so a query can filter and sort by the clamped value. It answers as memory does: the value inside the range, otherwise the bound it passes, and `null` for the empty range or a `null` range or value ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `Clamp` runs as SQL on every range type, no longer only on `Int32Range`, `Int64Range` and `DecimalRange`, and answers as memory does, at the extremes too. A `DateTime` stored as `timestamp with time zone` against a `DateTimeRange` runs in memory, because PostgreSQL would compare them through the session's time zone ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `DateRange.Month`, `Quarter`, `Year` and `IsoWeek` run as SQL when they read a column, so `DateRange.Month(b.Day)` works in a `Where` and an `OrderBy`. They build the range memory builds, the extremes included, and an argument memory rejects fails in PostgreSQL too. The NodaTime forms stay in memory ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- EF Core: `Union`, `Add`, `Intersect` and `Except` on value sets run as SQL for every set type except `StringSet` and `StringSet<TElement>`. They give the deduplicated, sorted set memory gives, so a query can compare, count, group by and store the result ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).
- Docs: the guides, the package READMEs, the changelog and an API reference are published as a [documentation site](https://caffeinatedcoder.github.io/CodoMetis.ValueRanges/) with one set of pages per line. It opens on the stable 10.x line, and the 11.x previews are under `/11.x/`.
- Docs: a [walkthrough](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/walkthrough.md) follows one booking through a minimal API and PostgreSQL, from the request to the stored row and back, and says what changes at each step. CI runs its sample against the packages, so the responses and SQL on the page stay true.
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
- Value sets: every set type implements `IFormattable` itself, so `ToString()` and formatting no longer run the interface's default, whose shared-generic stub traps under Native AOT with ILCompiler 11 RC2 ([Native AOT](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#native-aot)).
- Docs: an ordering by `LowerBound()` or `UpperBound()` puts the empty rows and those without that bound where PostgreSQL puts NULLs, last ascending and first descending, also on a required column. A `!= null` key in front sorts them as memory does ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#read-bounds-merge-ranges-and-aggregate)).
- EF Core: an empty captured list of ranges or sets keeps EF Core's ordering column (`_ord`, behind `FirstOrDefault` over the list) an integer, as it is when the list has elements. It was cast to the range or set type. No answer changed, but comparing that column with an integer would have failed for the empty list ([Captured lists](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#match-a-column-against-a-list-of-sets)).

## [10.7.0] — 2026-12-12

Some calls answer differently: [Changed answers in 10.7.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1070).

### Changed answers

- EF Core: `ExecuteUpdate` refuses a `null` written through a condition (`r => r.Id > 0 ? null : r.Doc.Period`) into a range or multirange inside a JSON column that isn't nullable. On Npgsql's provider 10.0.3 and later it wrote JSON `null`, and the row no longer loaded ([#774](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/774), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1070)).

### Fixed

- EF Core: a `YearMonthSet<T>` holding -9998-01, NodaTime's first month, writes it as `-infinity` in a SQL constant and a JSON document, as `YearMonthSet` and a parameter do. PostgreSQL refused the date it wrote with `22008` or `22009`. A JSON document written before keeps that date until it is written again ([#708](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/708)).
- EF Core: a NodaTime date or timestamp in year 0 or earlier inside a JSON column is written in PostgreSQL's era form, `0006-03-01 BC`. With the ISO text, every query casting out of the document failed with `22007` or `22008`, on every row. Documents written before still load; rewrite them for queries ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#rewrite-json-documents-that-hold-a-nodatime-date-before-year-1), [#722](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/722)).
- NodaTime: `LocalDateRange` and `LocalDateTimeRange`, and their range sets, read an element in another calendar as its ISO value in `Contains` and the other element questions, as `LocalDateSet` does. They threw NodaTime's "same calendar system" `ArgumentException`. `YearMonthRange` refuses a non-ISO element with the message `CreateFinite` gives ([#773](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/773)).
- Docs: a logging template writes a range set as its ranges joined by `", "`, and the empty set as nothing, because `Microsoft.Extensions.Logging` joins any sequence. The guide said it wrote the literal; pass `set.ToString()` for that ([Print a range as a literal](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#print-a-range-as-a-literal), [#721](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/721)).

## [10.6.0] — 2026-12-08

Some calls answer differently: [Changed answers in 10.6.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1060).

### Changed answers

- Ranges: `DecimalRange.Length` is `End - Start` as `decimal` subtraction gives it, and `null` exactly where that subtraction overflows. For a range whose span is within half a unit of `decimal.MaxValue` it threw `OverflowException`, as for `[-1.5,79228162514264337593543950334]`, or was `null` where the subtraction gives `decimal.MaxValue`, as for `[decimal.MinValue,0.09999997]` ([#680](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/680), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-decimalrangelength-next-to-decimalmaxvalue)).
- Ranges: `Float64Range.FormatValue()` and `Float32Range.FormatValue()` read an empty format as no format and write the literal's text, as every other type does. With `""` they wrote the provider's text, such as `1,5` under `de-DE`. The range literal is unchanged ([#695](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/695), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-formatvalue-on-the-float-ranges-with-an-empty-format)).

### Fixed

- EF Core: a NodaTime date or timestamp in year 0 or earlier finds its row when EF Core writes it into the SQL as a constant, in a range, range set, value set or as an element. PostgreSQL refused the ISO year with `22008` or `22007`, or `22009` for 4714 BC; the constant now uses PostgreSQL's `BC` form ([#697](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/697)).

## [10.5.0] — 2026-11-30

Some calls answer differently: [Changed answers in 10.5.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1050).

### Changed answers

- JSON: a property declared as `IRangeFactory<TRange, T>` or `IValueSetFactory<TSet, T>` is written as the range's literal or the set's array, where it was written as `{}` with no error. Reading into one still throws `NotSupportedException` ([#581](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/581), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-json-for-a-property-declared-as-a-factory-interface)).

### Added

- Docs: a schema filter for Swashbuckle, to copy into your API, describes a range, range set or value set as it is sent, as the transformer for `Microsoft.AspNetCore.OpenApi` does ([Swashbuckle](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#swashbuckle), [#49](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/49)).

### Fixed

- Ranges: `Shift` and `Expand` throw the documented `OverflowException` under every culture when a bound would land on the day that stands for infinity. Under `ar-SA` they threw `ArgumentOutOfRangeException`, because the message formatted the day with the current culture. A message now names a value as its literal text, `9999-12-30` ([#552](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/552)).
- EF Core: a range set column projected as `IReadOnlyList<TRange>`, `IReadOnlyCollection<TRange>` or `IEnumerable<TRange>`, by a cast or a DTO member of that type, loads the set. It failed on the server with `42846: cannot cast type datemultirange to daterange[]` ([#608](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/608)).
- EF Core: a set built inline in a query from an array, `Int32Set.From(new[] { 1, 2 })`, translates as the set it builds. Since C# 14 that call takes a span, and EF Core threw while evaluating it. An array of captured variables is refused with what to write instead ([#607](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/607)).
- EF Core: `UseValueRanges()`, `UseValueRangesNodaTime()` and `AddEntityFrameworkNpgsqlValueRanges()` throw an `InvalidOperationException` naming the 11.x packages when the application loads EF Core 11 or another major. The application restored and built without a warning and failed at the first context with a `TypeLoadException` that named an Npgsql type ([#543](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/543)).
- EF Core: `migrations add` works a second time for a model with a `TimeRange`, `Float64Range` or `Float32Range` column, or a `RangeSet` of one. It failed with a `NullReferenceException`, because nothing mapped the `NpgsqlRange<T>` property a snapshot records for a custom range type. `MapRange` is no longer needed ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#use-migrations-with-a-custom-range-type), [#561](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/561)).
- EF Core: `DateRange.IsoWeek` over a column translates under every culture. Under `ar-SA` translation threw `ArgumentOutOfRangeException`, and under `th-TH` the message the SQL raises named the year 10542. EF Core caches the SQL, so the first culture to translate a query decided its text ([#552](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/552)).
- Docs: MVC doesn't bind a range set from a header, since it splits the header at commas, and the guide said header parameters were fine. A minimal API binds it; in MVC, take the header as a `string` and call `Parse` ([Bind a range from configuration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#bind-a-range-from-configuration), [#611](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/611)).
- Docs: the EF Core packages say that a compiled model works with every type and that its Native AOT form (`--nativeaot`, and `--precompile-queries`, which needs it) does not, with the error it fails with ([Use a compiled model](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#use-a-compiled-model), [#209](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/209)).

## [10.4.0] — 2026-10-26

Some calls answer differently: [Changed answers in 10.4.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1040).

### Changed answers

- EF Core: a `StringSet` or `StringSet<TElement>` property with a collation that may not compare bytes throws when the model is built, and so does `EF.Functions.Collate` over one in a query. Under a case-insensitive collation, `Contains("a")` matched `{A}` and `Remove("a")` deleted `A`, unlike in memory ([#496](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/496), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1040)).
- EF Core: on a `DateRange`, a `LocalDateRange` and their multiranges, `LowerBound()`, `UpperBound()`, `LowerBoundInclusive()` and `Clamp` read an exclusive `infinity` or `-infinity` in a query as the row loads. On `[2026-01-01,infinity)`, `UpperBound()` returned 9999-12-31 where memory gives 9999-12-30 ([#502](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/502), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1040)).
- EF Core: on a `YearMonthRange` and its multirange, `UpperBound()` and `Clamp` compare with a month in a query as in memory. They read the last day of the month, so on `[2026-01,2026-01]` `UpperBound() == 2026-01` was `false` and `UpperBound() > 2026-01` was `true` ([#511](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/511), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1040)).
- EF Core: a query that compares a `StringSet` or `StringSet<TElement>` with a value whose column has a collation that may not compare bytes, or with `EF.Functions.Collate(value, …)` under one, throws, because the database compares under it: `Contains(g.Owner)` matched `{A}` for `"a"` on a case-insensitive `Owner`, and `Remove(g.Owner)` in `ExecuteUpdate` deleted `A` ([#512](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/512), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1040)).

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
- Docs: the guides, the package READMEs, the changelog and an API reference are published as a [documentation site](https://caffeinatedcoder.github.io/CodoMetis.ValueRanges/) with one set of pages per line. It opens on the stable 10.x line, and the 11.x previews are under `/11.x/`.
- Docs: a [walkthrough](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/walkthrough.md) follows one booking through a minimal API and PostgreSQL, from the request to the stored row and back, and says what changes at each step. CI runs its sample against the packages, so the responses and SQL on the page stay true.

### Changed

- Docs: each package's Project website link on NuGet opens the [documentation site](https://caffeinatedcoder.github.io/CodoMetis.ValueRanges/), and its README links the site and the [walkthrough](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/walkthrough.md).

## [10.2.0] — 2026-10-25

Some calls answer differently: [Changed answers in 10.2.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1020).

### Changed answers

- Ranges: `RangeAgg()` and `RangeIntersectAgg()` skip a `null` range or set, as `range_agg` and `range_intersect_agg` skip a NULL row. With a `null` after another range, `RangeIntersectAgg()` returned `empty`, or threw after `(,)`, and `RangeAgg()` threw unless an input was `(,)` ([#363](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/363), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1020)).
- Ranges: `RangeSet.From`, a collection expression and `RangeSet.Create` throw `ArgumentException` for a `null` range, where they built a set holding `null`, whose `IsEmpty()` was `false`. `Union` and `Except` called on a `null` range throw too ([#357](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/357), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1020)).
- Ranges: a predicate called on a `null` range, or given a `null` range or set, returns `false`, as a query does over a NULL column. `Contains(Empty)`, `IsContainedBy((,))` and `(,).Contains(null)` returned `true`, and `Contains(T)` and a `null` set operand threw ([#357](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/357), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1020)).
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

One call answers differently, on the .NET 11 runtime only: [Changed answers in 10.1.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1010).

### Changed answers

- Literals: a time, `DateTime` or `DateTimeOffset` element with an hour of 24 throws `FormatException` on the .NET 11 runtime too, where it returned midnight: `{24:00:00}` read as `{00:00:00}` and `T24:00:00` as the next day. On .NET 10 it always threw ([#300](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/300), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-1010)).

### Fixed

- Value sets: `ToString` on every value set, in the core and NodaTime packages, runs in a `net11.0` Native AOT consumer, where the process ended with `SIGTRAP` on the first call ([Native AOT](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#native-aot)).
- EF Core: `Any` or `Count` over an empty captured list of ranges or value sets returns `false` or `0` on EF Core 10.0.2 and later, where it failed with `42883: operator does not exist: text && int4range`. The stopgap `AppContext.SetSwitch("Microsoft.EntityFrameworkCore.Issue37216", true)` also brings back EF Core's own failure on empty lists of other types ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#match-a-column-against-a-list-of-sets)).
- EF Core: `RangeSet.Contains` translates on the EF Core 10 patch that carries [dotnet/efcore#37081](https://github.com/dotnet/efcore/issues/37081), where every overload threw `ArgumentException` inside EF Core before translation. That patch, planned as 10.0.15, was not published when 10.1.0 shipped. Its stopgap `AppContext.SetSwitch("Microsoft.EntityFrameworkCore.Issue37081", true)` also gives up EF Core's own fix for `IReadOnlySet` parameters, which inline their values again ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#query-ranges-with-linq)).
- EF Core: `ExecuteUpdate` of a value set inside a JSON column is refused naming the property (`'Doc.Tags'`) on Npgsql EF 10.0.3 with `SetPostgresVersion(16, 0)` or higher, where it was refused naming the column (`'Doc'`), and the refusal no longer says that a value that may be `null` writes `NULL` as the whole document ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#put-a-range-or-set-inside-a-json-column)).
- EF Core: `a == b ? null : a` over a value set `Union` computed on the server, which EF Core writes as `NULLIF(a, b)`, is refused as value set equality, where it was refused naming no operation ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#combine-sets-with-union)).

## [10.0.0] — 2026-10-19

Nothing was removed or renamed. Some calls answer differently, and text PostgreSQL refuses is refused here too: [Migration from v9.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v9x).

### Breaking

- Ranges: `IsUnboundedStart()` and `IsUnboundedEnd()` return `true` for the infinite range `(,)`, as PostgreSQL and `RangeSet` do, where they returned `false` in memory. Match `IUnboundedStartRange<T>` or `IUnboundedEndRange<T>` for the half-unbounded shape alone ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-isunboundedstart-and-isunboundedend-on-the-infinite-range)).
- Ranges: `RangeSet.Overlaps` on a continuous domain returns `true` when the operand ends where a later element starts and shares values with an earlier one, as `&&` does. `{[1,4),[5,8)}.Overlaps([3,5))` returned `false` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-rangesetoverlaps-on-a-continuous-element-type)).
- Ranges: a record derived from a range type throws `InvalidOperationException` when it is constructed, where it compiled and `Contains` and `Overlaps` answered `false` for it ([Pattern matching](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md#why-the-discard-arm-must-throw)).
- Value sets: every core wrapper set checks that an element's text form reads back as the same element, and throws if it doesn't, where the element was stored as a different value ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md#keep-the-text-form-of-the-underlying-type)).
- Literals: integer or decimal text with a NUL throws `FormatException`, in a range, a set and JSON, where a trailing NUL was ignored and `31\0` read as 31 ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#keep-nul-out-of-string-elements)).
- Literals: `StringSet` and `StringSet<T>` refuse an element holding a NUL: `From` and `Add` throw `ArgumentException` and parsing fails, where the set was built and failed when saved ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md#parse-and-print-literals)).
- Literals: `GuidSet` and `GuidSet<T>` read PostgreSQL's `uuid_in` grammar. `{6f96-19ff-8b86-d011-b42d-00c0-4fc9-64ff}` parses, where it threw; `{(6f9619ff-…)}` and whitespace inside a quoted element throw `FormatException`, where they parsed ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md#parse-and-print-literals)).
- Literals: a `DateTimeOffset` offset other than `Z`, `±HH`, `±HH:mm` or `±HH:mm:ss` throws `FormatException`, where `+0530` and `+5:30` were read ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#write-temporal-text-as-strict-iso-8601)).
- Literals: decimal text with more precision than `decimal` holds, such as a 29th significant digit or `1e-30`, throws `FormatException`, where it was rounded ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#parse-a-literal)).
- Literals: a range or multirange literal whose lower bound is above its upper bound, such as `[5,1)`, throws `FormatException`, where it read as `empty`. `CreateFinite` still returns `Empty` ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#parse-a-literal)).
- JSON: the integer, decimal and Guid wrapper sets read only the JSON their plain sets read: a quoted number needs `AllowReadingFromString`, and a Guid is hyphenated ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md#how-your-element-types-sort-and-serialize)).
- ASP.NET Core: a minimal-API parameter typed as one shape, such as `DateRange.Finite`, answers 400 for a literal of another shape, where it bound `null` and ran the handler ([Binding](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#bind-a-range-from-configuration)).
- EF Core: the packages support PostgreSQL 16 and later. 9.x said 14 or later, but nothing older than 16 was tested ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#run-postgresql-16-or-later)).
- EF Core: `Any` and `Count` over a captured list of ranges return the in-memory answer, where a list with overlapping, adjacent or empty ranges answered differently. `EF.Parameter(list)` there throws ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#check-any-and-count-over-a-captured-list-of-ranges)).

### Added

- **`Float64Range`, `Float64Set` and `Float64Set<T>`** over finite `double` values. `NaN` and the infinities throw, and the text is what PostgreSQL's `float8out` prints ([Why doubles are finite only](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/why.md#why-doubles-are-finite-only)).
- **`Float32Range`, `Float32Set` and `Float32Set<T>`** over finite `float` values, with the text `float4out` prints. There is no `Half` family, as PostgreSQL has no two-byte float ([Why doubles are finite only](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/why.md#why-doubles-are-finite-only)).
- **`IComparable` on every range type and on `RangeSet`**, in PostgreSQL's range and multirange order: empty first, then by lower bound, then by upper bound ([Sort ranges](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md#sort-ranges)).
- **`Parse` and `TryParse` on every shape** (`Int32Range.Finite.TryParse`, …), which accept only a literal of that shape ([Binding](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#bind-a-range-from-configuration)).
- **A range with a `RangeSet` operand** for `Contains`, `Overlaps`, `IsAdjacentTo` and the other range operators, and **`RangeSet.IsContainedBy`** ([Compare a range with a set](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md#compare-a-range-with-a-set)).
- **`RangeAgg` and `RangeIntersectAgg` over a sequence of `RangeSet`**, as PostgreSQL's `range_agg` and `range_intersect_agg` over multiranges ([Aggregates](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md#aggregate-a-sequence-of-ranges)).
- **`Gap`** between two ranges, and **`Gaps()`** and **`Gaps(window)`** on a `RangeSet`, in memory and in EF Core queries ([Ranges](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md#find-the-gap-between-two-ranges)).
- **`Shift`** and **`Expand`** on every range type, which move a range by a step or grow it on both sides, in memory only ([Ranges](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md#move-or-widen-a-range)).
- **`Split`** on every range type, by a step or at calendar period boundaries, and **`Values(step)`** on the discrete types, in memory only ([Ranges](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md#split-a-range-into-pieces)).
- **`DateRange.Month`**, **`Quarter`**, **`Year`** and **`IsoWeek`**, the same on `LocalDateRange`, and `Quarter` and `Year` on `YearMonthRange`. Weeks are ISO 8601 only, whatever the culture ([Ranges](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md#create-a-month-a-quarter-a-year-or-a-week)).
- **EF Core: `Float64Range` and `Float32Range` map to custom `float8range` and `float4range` types** through `HasPostgresRange` and `EnableUnmappedTypes()`, and their sets to `double precision[]` and `real[]` ([Custom range types](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#custom-range-types)).
- **EF Core: `CompareTo` against 0** on a range or multirange runs as `<`, `<=`, `>`, `>=` or `=` ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#query-ranges-with-linq)).
- **EF Core: a range with a multirange operand** runs as the operator with the range on the left, and `RangeSet.IsContainedBy` as `<@` ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#query-ranges-with-linq)).
- **EF Core: `RangeAgg` and `RangeIntersectAgg` over a multirange column** inside a `GroupBy` projection ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#read-bounds-merge-ranges-and-aggregate)).
- **Docs: PostgreSQL 18 temporal keys over a range column** (`WITHOUT OVERLAPS`, `PERIOD`), declared through `EFCore.ComplexIndexes.PostgreSQL` ([Temporal keys](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-a-temporal-key-postgresql-18)).

### Fixed

- Literals: integer text reads PostgreSQL 16's `0x`, `0o` and `0b` prefixes and underscores between digits, where `[0x1F,)` and `{1_000}` threw `FormatException` ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#parse-a-literal)).
- Literals: value sets read a dimension decoration such as `[0:1]={1,2}`, and `{{}}` as `{}` as PostgreSQL 17 does, where both threw `FormatException` ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md#parse-and-print-literals)).
- Literals: `DateTime` and `DateTimeOffset` text reads an offset up to ±15:59:59, as PostgreSQL does, where `+15:00` threw `FormatException` ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#dates-and-times-are-strict-iso-8601)).
- EF Core: `Any` or `Count` with a predicate over an empty captured list of value sets, or of ranges beside a `Contains`, returns `false` or `0`, where it threw `InvalidOperationException` ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#match-a-column-against-a-list-of-sets)).
- NodaTime: `LocalDateTimeRange` and `LocalDateTimeSet` read `Z` or an offset and keep the wall clock, where they threw. `InstantRange` and `InstantSet` refuse an offset beyond ±15:59:59 ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#dates-and-times-are-strict-iso-8601)).
- Docs: an exclusive `infinity` date bound excludes the date extreme, so `[2026-01-01,infinity)` is `[2026-01-01,9999-12-30]` ([Domain width](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/architecture.md#domain-width-and-the-boundary)).
- Docs: a `YearMonthRange` column holding an exclusive `infinity)` or `(-infinity` throws when it loads. Ask other tools to write an absent or inclusive bound ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#rows-written-by-other-tools)).
- Docs: a temporal literal with more than six fraction digits can be 1 µs from what PostgreSQL reads and the EF Core package stores ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#dates-and-times-are-strict-iso-8601)).
- Docs: a database query over a `NaN` or infinite float another tool stored answers in PostgreSQL's order, and a CHECK constraint keeps such values out ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#keep-nan-and-infinity-out-of-a-float-column)).

## [9.1.0] — 2026-10-17

### Added

- EF Core: `wanted.Contains(b.Tags)` over a captured list, array or other collection of value sets runs as `IN (@p1, @p2, …)`, one parameter per set, and returns the same rows as in memory. It threw `InvalidCastException` in Npgsql. `EF.Parameter(wanted)` throws and says to remove it ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#match-a-column-against-a-list-of-sets)).
- EF Core: `wanted.Contains(b.Seats)` over a captured list, array or other collection of ranges runs as `IN (@p1, @p2, …)`, one parameter per range, and returns the same rows as in memory. It failed with `42809`, and with `InvalidCastException` for `TimeRange`. `EF.Parameter(wanted)` there throws and says to remove it ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#match-a-column-against-a-list-of-ranges)).

### Fixed

- Literals: whitespace at either end of a quoted or escaped range bound is dropped, as in PostgreSQL, so `[" 2026-01-01",2026-02-01)` parses, where it threw `FormatException` ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- Literals: a date or time value set drops whitespace at either end of a quoted or escaped element, as PostgreSQL does, so `DateSet.Parse("{\" 2026-01-01\"}", null)` is `{2026-01-01}`, where it threw `FormatException`. A string set keeps the whitespace, as before ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md#parse-and-print-literals)).
- EF Core: `ExecuteUpdate` setting a value set inside a `ToJson()` column to `null` is still refused, now for its own reason: a `NULL` there would turn the whole document into `NULL`. The message blamed the JSON array a value would write. Set it with `SaveChanges`, or replace the whole JSON property ([JSON columns](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#put-a-range-or-set-inside-a-json-column)).

## [9.0.0] — 2026-10-11

Nothing was removed or renamed. What existing calls write, accept and translate changed, and the compiler can't show you where: [Migration from v8.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v8x).

### Breaking

- JSON: every range, variant, `RangeSet` and value set writes its literal with nothing registered (`"[2026-01-01,2026-06-30]"`, `["a","b"]`), where it wrote a property dump such as `{"Length":181}` that nothing could read back. `AddRangeConverters()` is now redundant, and a converter on the options or on a property still wins ([JSON](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- JSON: a converter you register on the options for a range type also handles values serialized through `object` or declared as a variant, which wrote the literal before ([JSON](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- JSON: a property declared as `IRange<T>`, a shape interface or `IValueSet<T>` writes its runtime type's literal, where it wrote `{}` or a property dump. Reading one throws `NotSupportedException`, so declare the concrete type ([JSON](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- Literals: `Parse` and `TryParse` ignore the format provider, and formatting without a format string, or with `""`, writes the invariant literal whatever the provider. `th-TH` read `2026-01-01` as the year 1483. To read culture-formatted text, parse the bounds yourself and use the factories ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- Literals: interpolating an `Int32Range`, `Int64Range` or `DecimalRange` is invariant under every culture. Under `de-DE`, `$"{range}"` wrote `[1,5,2)`, which parsed back as `[1,52)` ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- Literals: temporal bounds and elements are strict ISO 8601 in `Parse`, `TryParse`, JSON, the `TypeConverter` and configuration binding. Dotted, slashed and named-month dates, a date alone for a date-time, and a `DateTimeOffset` without an offset throw `FormatException` (`[01.02.2027,05.03.2027)` read as January 2 to May 2). `HH:mm`, a space before the time and `infinity` still parse ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- Literals: a wrapper set parses element text as its underlying type first and hands your element the round-trip form, so a lenient element `Parse` no longer sees other text. An element that ignores the format specifier fails on read, where it was truncated ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md)).
- Literals: a closed temporal set reads its JSON elements with the same ISO grammar, unless you register a converter for the element type. System.Text.Json's own converter read an offset-less `DateTimeOffset` in the machine's offset ([JSON](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- Literals: a `DateTime` bound or element with an offset keeps its wall clock as `Local` (`2026-01-01T09:30+05:30` is 09:30 on every machine), where it was converted into the parsing machine's zone. If you mean instants, use `DateTimeOffsetRange`, or convert with `ToUniversalTime()` first ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v8x)).
- Literals: decimal bounds and elements use PostgreSQL's numeric grammar, so `"1,000"`, `"(5)"` and currency symbols throw `FormatException`. This covers `DecimalRange`, `DecimalSet`, the numeric wrapper sets and their EF Core bridge (`DecimalSet<Price>.Parse("{\"1,5\"}")` was `{15}`) ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- Literals: the grammar is PostgreSQL's. A quoted-empty or blank range bound throws, where it meant unbounded (`["",5)` was `(,4]`). A backslash escapes outside quotes too (`{a\,b}` is the one element `a,b`). `{{a,b}}`, `{a}b}` and `{a"b}` throw, and only ASCII whitespace is skipped ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- NodaTime: a bare `LocalDate`, `LocalDateTime` or `YearMonth` in a non-ISO calendar throws `ArgumentException` on write, and so does such an element of `LocalDateSet<T>`, `LocalDateTimeSet<T>` or `YearMonthSet<T>`, in memory and as an EF Core operand. Both were stored thirteen days off. Convert with `WithCalendar(CalendarSystem.Iso)` first ([NodaTime](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/src/CodoMetis.ValueRanges.NodaTime/README.md)).
- NodaTime: `AddNodaTimeRangeConverters()` no longer outranks `ConfigureForNodaTime` when registered first. Any other converter for the type wins, in either order ([JSON](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#element-converters)).
- EF Core: a query that builds on a server-computed value set `Union` throws `InvalidOperationException`, where it answered differently from memory: equality in a projection, `?:` or `??` around a union, `GroupBy`, `Distinct`, `OrderBy`, set operations, `Count` through `??`, and `ExecuteUpdate` to a union. Use `IsSubsetOf` and `IsSupersetOf`, or materialize first ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v8x)).
- EF Core: if you replace `IRelationalParameterBasedSqlProcessorFactory` after `UseValueRanges()`, every query with a server-side `Union` fails with `valueranges_union_without_sql_guard`. Wrap the registered factory instead ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v8x)).
- EF Core: temporal SQL constants carry the value Npgsql binds, truncated to the microsecond toward 2000-01-01, with the extremes as `-infinity` and `infinity`. A constant now matches the row a parameter matched, and a temporal set whose elements are less than a microsecond apart is stored with one of them ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v8x)).

### Added

- **A `TypeConverter` on every type**, so configuration binding reads `"Period": "[2026-01-01,2026-06-30]"`, where it bound `null` with no error. It is always invariant, an empty string is `null`, and a variant rejects a literal of another shape ([TypeConverter](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- **Native AOT and trimming**: the core and NodaTime packages build with `IsAotCompatible`, and `RangeSet` and the wrapper sets no longer fail with "missing native code". A source-generated context lists a value set's element type as well as the set ([Native AOT](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#native-aot)).
- **Ranges and multiranges as dictionary keys**, written as the literal (`{"[2026-01-01,2026-06-30]":181}`), where they threw `NotSupportedException`. `DictionaryKeyPolicy` is not applied, and two spellings of one key collide; set `AllowDuplicateProperties = false` to reject that ([Dictionary keys](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- **`Deconstruct` on every bounded variant**: `var (start, end) = finite` on a discrete type, and `(start, end, startInclusive, endInclusive)` on a continuous one ([Ranges](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md)).
- **NodaTime: `infinity` and `-infinity`** parse as the extremes of `Instant`, `LocalDate` and `LocalDateTime`, the ones Npgsql maps them to ([NodaTime](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/src/CodoMetis.ValueRanges.NodaTime/README.md)).
- **Docs: an OpenAPI schema transformer** to copy into your API project. It describes ranges and multiranges as `type: string` with a pattern and value sets as arrays, where ASP.NET Core wrote `{}` ([OpenAPI](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md#openapi)).

### Changed

- The range interfaces (`IRange<T>`, the shape interfaces and `IRangeFactory<TRange, T>`) are not an extension point. Implementing them outside the library is unsupported, and they may gain members in a minor version ([Architecture](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/architecture.md)).

### Fixed

- EF Core: a range, multirange or value set inside a `ToJson()` column saves, where `SaveChanges` threw `NullReferenceException`, and its operators translate (`CAST(doc ->> 'Period' AS daterange) @> @day`). The document holds the store's text, a persisted format: `"{a,b}"` for a value set, month-aligned dates for a `YearMonth` type. A compiled model works; `--nativeaot` doesn't yet ([JSON columns](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md)).
- EF Core: `ExecuteUpdate` of a value set inside a `ToJson()` column throws, however the setter reaches it, because EF Core would store a JSON array the row could no longer load from. Setting the whole complex property still works ([JSON columns](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md)).
- EF Core: a range built in a query from values that don't depend on it, such as `r.Period == DateRange.CreateFinite(…)`, translates, where it threw "does not have a type mapping assigned".
- EF Core: a temporal range's element operand gets the range's own mapping. `DateTimeOffsetRange.Contains(dto)` threw for any non-UTC offset, and `DateTimeRange.Contains` for a UTC `DateTime`.
- EF Core: a `LocalDateRange` or `LocalDateTimeRange` element operand in another calendar is converted to ISO, where it missed its row or threw inside Npgsql.
- EF Core: a `DateTimeSet<T>` element keeps its wall clock on the way to the column, even one the machine's time zone skips.
- NodaTime: `HH:mm` parses for a `LocalTime`, the time of a `LocalDateTime`, and an `Instant` with its offset or `Z`, as the BCL types parse it.
- `DecimalSet<T>` reads exponent notation (`{1e3}`, a JSON `1.5e1`), as `DecimalSet` does.

## [8.0.0] — 2026-08-17

No signature changed. Some existing calls answer differently, and one query that ran now throws: [Migration from v7.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v7x).

### Breaking

- EF Core: `==`, `!=` and `Equals` over a server-computed value set `Union` fail translation in a filter, where they returned wrong rows: `array_cat` keeps duplicates and the operands' order. Use `Contains`, `Overlaps`, `IsSubsetOf` or `IsSupersetOf`, or call `AsEnumerable()` first ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v7x)).
- `RangeSet.Except(TRange)` with an infinite range returns the empty set, where it returned the whole domain, and `Complement()` of the infinite set does too.
- `YearMonthRange.NextValueAfter` and `PreviousValueBefore` reject a non-ISO calendar, where they stepped in it and returned a value the type's constructors reject.
- `RangeSet.Contains(T)` on the infinite set returns `true`, where it threw `InvalidOperationException`. `LocalDateRange`'s step functions return `null` at a Gregorian `9999-12-31`, where they threw. Only code that caught these exceptions is affected.

### Added

- **Docs: a getting-started guide**, and the migration guide covers v7 and v8 ([Getting started](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/getting-started.md)).

### Changed

- An `IRange<T>` that is none of the five shapes makes `IRangeFactory.ToString` throw, where it was formatted as `"empty"` and stored as the empty range.
- A shape dispatch with no case for a pair of shapes throws `UnreachableException` naming the pair, instead of returning a value. No reachable call changed.
- EF Core: the wrapper-set bridge rejects an element type it doesn't know, instead of writing its `ToString()`.

### Fixed

- Docs: a switch over the five range shapes needs a `_` arm, which should throw. The docs said the compiler checks the cases, and the example failed to build with CS8509 ([Pattern matching](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md)).
- Docs: the value set table lists a wrapper set for every family, and the EF Core README's links reach `docs/efcore.md`.

## [7.0.0] — 2026-08-17

Nothing was removed or renamed. Three range fixes change what existing calls answer in memory: [Migration from v6.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v6x).

### Breaking

- `Contains` and `IsContainedBy` treat the empty range as contained by every range, as PostgreSQL's `@>` does, so `[1,5].Contains(Int32Range.Empty)` is `true`. For the old meaning, write `outer.Contains(inner) && !inner.IsEmpty()` ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v6x)).
- `IsStrictlyLeftOf` and `IsStrictlyRightOf` give PostgreSQL's `<<` and `>>` answer for a range unbounded at its start: `(,5]` is left of `[10,20]`, where it returned `false`. A one-element `RangeSet` changes with it.
- `Except` subtracts when the two ranges are unbounded in opposite directions: `(,5].Except([1,))` is `{(,0]}`, where it returned `(,5]` unchanged. `RangeSet.Except` changes with it.
- JSON: `Int16Set<T>`, `Int32Set<T>`, `Int64Set<T>` and `DecimalSet<T>` honour `JsonNumberHandling.WriteAsString` and write strings, as their primitive sets do. Reads are unchanged ([Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v6x)).
- `DecimalRange.Length` returns `null` for a span wider than `decimal`, where it threw `OverflowException`.

### Added

- **A wrapper set for every family**: `Int16Set<T>`, `DecimalSet<T>`, `DateSet<T>`, `TimeSet<T>`, `DateTimeSet<T>` and `DateTimeOffsetSet<T>`, and in the NodaTime package `LocalDateSet<T>`, `LocalDateTimeSet<T>`, `InstantSet<T>`, `LocalTimeSet<T>` and `YearMonthSet<T>`, each mapped by EF Core to its array column. `DecimalSet<T>` writes JSON numbers with their scale ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md)).
- **`SetTypeRegistry.RegisterFamily`**, for a package that adds wrapper set families.

### Changed

- The temporal wrapper sets ask their elements for a round-trip format (`yyyy-MM-dd` for `DateSet<T>`, `O` for the others, the ISO pattern in NodaTime), so a hand-written element must pass its `format` argument on. One that ignores it is rejected when stored ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md)).
- JSON: a temporal wrapper set writes the same value as its primitive set but not the same bytes: seven fraction digits, and `+` escaped. Give the element its own `[JsonConverter]` if the response shape matters ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md)).
- EF Core: `DateTimeSet<T>` and `DateTimeOffsetSet<T>` normalize as their closed sets do: `Unspecified` for `timestamp`, UTC for `timestamptz`.
- EF Core docs: `Count` on a value set, like `==`, assumes every row is canonical. A row another tool stored as `{b,a,b}` counts 3 in SQL and loads as `{a,b}`. No behaviour changed ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md)).

### Fixed

- EF Core: `Int64Range.Contains(25)` with a constant runs, where PostgreSQL rejected it (`42883: operator does not exist: int8range @> integer`). The constant now carries `::bigint`, and no other SQL changed.

## [6.3.0] — 2026-08-16

### Added

- **`RangeSet.IsInfinity()` and `IsFinite()`**. `IsInfinity()` is true only for the set that covers the whole domain, which `{(,5],[10,)}` is not, though it is unbounded at both ends. Both translate ([Ranges](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md)).
- **Collection expressions for `RangeSet<TRange, T>`** (`RangeSet<Int32Range, int> set = [a, b];`), normalized as `From` normalizes. Also `From(params ReadOnlySpan<TRange>)` and the builder `RangeSet.Create<TRange, T>` ([Ranges](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md)).
- **`ISpanParsable<T>`** on every range type, `RangeSet` and every value set: `Parse` and `TryParse` over a `ReadOnlySpan<char>` ([Literals](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/serialization.md)).
- **`Length`** on every range: a count for a discrete type, both ends included, and a span for a continuous one. It is `0` for the empty range and `null` when unbounded, and runs in memory only ([Ranges](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md)).
- **`Values()`** on the discrete ranges (`Int32Range`, `Int64Range`, `DateRange`, `LocalDateRange`, `YearMonthRange`) lists the values in order. An unbounded range throws at the call ([Ranges](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md)).
- **`ToRangeSet()`** on `Int32Set`, `Int64Set`, `DateSet`, `LocalDateSet` and `YearMonthSet`, and `ToInt32Set()`, `ToDateSet()` and the others back: `{1,2,3,7}` becomes `{[1,3],[7,7]}`. In memory only ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md)).
- **`Clamp(value)`** on every range: the contained value nearest the argument, or `null` for the empty range ([Ranges](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md)).
- **An indexer** on every value set (`set[0]`).
- **`IRangeFactory<TRange, T>.IsDiscrete`**, for generic code that needs to know whether the element type has a step.
- **EF Core: `RangeSet.IsFinite()` and `IsInfinity()` translate**, to `NOT lower_inf(x) AND NOT upper_inf(x) AND NOT isempty(x)` and to equality with `'{(,)}'` ([What runs where](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#what-runs-where)).

## [6.2.1] — 2026-08-16

### Breaking

- `IsAdjacentTo` returns `true` for an unbounded range next to its neighbour, as PostgreSQL's `-|-` does: `(,0].IsAdjacentTo([1,3])` returned `false`. `RangeSet.From` and `Union` now merge such neighbours, so `From([(,0], [1,)])` is `{(,)}` ([Ranges](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/ranges.md)).
- A literal that fails to parse, through `Parse` or JSON, quotes at most 64 characters of the input and its length, and no longer chains the element parser's exception. If you match the message or read `InnerException`, update that. Exception types are unchanged.

## [6.2.0] — 2026-08-16

### Breaking

- JSON: a `null` range reads back as `null`, where it threw `JsonException`. If you relied on that to reject a null, validate it yourself. `null` and `"empty"` stay different.

### Fixed

- EF Core: `Count` over `Union(…).Remove(x)` fails translation in a filter and runs in memory in a projection, where it counted shared elements twice.

## [6.1.0] — 2026-08-15

### Breaking

- JSON: a wrapper set whose element has no `[JsonConverter]` writes the underlying values (`["users.read"]`, `[1,2]`), where it wrote objects such as `[{"Value":"users.read"}]` or `[{}]`. Reads run the element's `Parse`, and a registered converter still wins ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md)).

### Added

- **`IValueSetFactory<TSet, T>.ElementJsonConverter`**, the element converter a set uses when none is registered.
- **`RangeVariantJsonConverter<TVariant, TRange, T>`**.
- **NodaTime: `AddNodaTimeRangeConverters()`**, for bare NodaTime values next to a set. It works before or after `ConfigureForNodaTime`.

### Fixed

- JSON: the NodaTime sets write ISO 8601 elements, where they wrote objects and read back `default`.
- JSON: a `null` range property is written as `null`, where it threw `NullReferenceException`. Reading `null` still throws; write `"empty"` for the empty range.
- JSON: a range serialized through `object` works, where it threw `ArgumentException`.

## [6.0.0] — 2026-08-14

Value sets, a second type family. No breaking changes.

### Added

- **Value sets**: `StringSet`, `GuidSet`, `Int16Set`, `Int32Set`, `Int64Set`, `DecimalSet`, `DateSet`, `TimeSet`, `DateTimeSet` and `DateTimeOffsetSet`, deduplicated and sorted, with no nulls. The wrapper sets `StringSet<T>`, `GuidSet<T>`, `Int32Set<T>` and `Int64Set<T>` hold your own element types and need only BCL interfaces on them ([Value sets](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/value-sets.md)).
- **NodaTime value sets**: `LocalDateSet`, `LocalDateTimeSet`, `InstantSet`, `LocalTimeSet` and `YearMonthSet`.
- **Set operations**: `Contains`, `Overlaps`, `IsSubsetOf`, `IsSupersetOf`, `IsProperSubsetOf`, `IsProperSupersetOf`, `Union`, `Remove`, `Count` and `IsEmpty`, and `Intersect`, `Except` and `Add` in memory only. Also array literals, JSON and collection expressions.
- **EF Core: value set columns** as native arrays (`StringSet` → `text[]`, …), with wrapper sets found automatically. The operations translate to `@>`, `&&`, `<@`, `cardinality`, `array_cat` and `array_remove`; `Contains` is `@>`, so a GIN index serves it. `Count` over a `Union` fails translation ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md)).

## [5.0.0] — 2026-08-13

New range types beyond PostgreSQL's built-ins. No breaking changes.

### Added

- **`TimeRange`** over `TimeOnly`, for the custom `timerange` type. EF Core needs `HasPostgresRange` and `EnableUnmappedTypes` for it ([TimeRange](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#timerange-and-the-custom-timerange-type)).
- **NodaTime: `YearMonthRange`** over `YearMonth`, stored as a month-aligned `daterange`, with conversions to and from `LocalDateRange` and `DateInterval`. A non-ISO calendar is rejected.

## [4.1.0] — 2026-08-12

### Added

- **`CodoMetis.ValueRanges.NodaTime`**: `LocalDateRange` (`daterange`), `LocalDateTimeRange` (`tsrange`) and `InstantRange` (`tstzrange`), with conversions to and from NodaTime's `Interval` and `DateInterval`.
- **`CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime`**: maps them through `Npgsql.EntityFrameworkCore.PostgreSQL.NodaTime`, turned on with `npgsql.UseValueRangesNodaTime()`.

### Changed

- EF Core: range types are registered through `RangeTypeRegistry.Register`, so other packages can add theirs. Your code doesn't change.

## [4.0.0] — 2026-08-10

Every PostgreSQL range and multirange operator now runs in memory and in SQL: [Migration from v3.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v3x).

### Breaking

- `==` and `!=` on `RangeSet` compare values, as the range records and SQL `=` do. Use `ReferenceEquals` where you meant identity.
- `DoesNotExtendRightOf` and `DoesNotExtendLeftOf` match PostgreSQL for infinite bounds: `+∞ ≤ +∞`, so an unbounded range no longer always returns `false`.

### Added

- **Bound accessors**: `LowerBound()` and `UpperBound()` return `T?`, `null` where PostgreSQL returns `NULL`, and `LowerBoundInclusive()` and `UpperBoundInclusive()`, on ranges and `RangeSet`. EF Core translates them to `lower`, `upper`, `lower_inc` and `upper_inc`.
- **`Merge`**: the smallest range covering both, gap included (`range_merge`).
- **Aggregates**: `RangeAgg()` and `RangeIntersectAgg()`, translated to `range_agg` and `range_intersect_agg` inside a `GroupBy`.
- **`RangeSet` operators**: `Contains`, `Overlaps`, `IsAdjacentTo`, `IsStrictlyLeftOf`, `IsStrictlyRightOf`, `DoesNotExtendLeftOf`, `DoesNotExtendRightOf`, `IsEmpty()`, `IsUnboundedStart()` and `IsUnboundedEnd()`, each translated to its multirange operator.

### Fixed

- `RangeSet.Infinite.Contains(range)` and `Overlaps(range)` work for a range with a finite bound, where they threw `InvalidOperationException`.

## [3.1.0] — 2026-06-17

### Added

- **`RangeSet<TRange, T>.LowerBoundComparer`**, the set's lower-bound ordering as an `IComparer<TRange>`, also as `RangeLowerBoundComparer<TRange, T>.Instance`.

### Changed

- `RangeSet` is faster: `Contains` and `Overlaps` are O(log n), and `Union`, `Intersect` and `Except` merge two sorted lists. No result changed.

### Fixed

- A quoted range bound unescapes `\"` and `\\`, so an element whose text holds a quote or a backslash round-trips.

## [3.0.0] — 2026-06-11

[Migration from v2.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v2x).

### Breaking

- `IsEmpty`, `IsFinite`, `IsInfinity`, `IsUnboundedStart` and `IsUnboundedEnd` are methods, so add parentheses at every call. As methods they translate to SQL.

### Added

- **`CodoMetis.ValueRanges.EFCore.PostgreSQL`**: maps the range types to PostgreSQL range and multirange columns and translates the range operations to SQL, turned on with `npgsql.UseValueRanges()` ([EF Core](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md)).

## [2.0.0] — 2026-06-11

[Migration from v1.x](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v1x).

### Breaking

- `ToString()` returns the PostgreSQL literal (`[1,10]`), where it returned the record's `Finite { Start = 1, … }`. Update code that logs, displays or compares that text.

### Added

- **`Parse` and `TryParse`** for PostgreSQL range literals.

## [1.0.0] — 2026-06-10

The first release.

### Added

- **The six PostgreSQL range types** as unions of five shapes (`Finite`, `UnboundedStart`, `UnboundedEnd`, `EmptyRange`, `Infinity`), with the range operations and `RangeSet<TRange, T>`, a multirange that keeps itself normalized.

[9.0.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v9.0.0
[8.0.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v8.0.0
[7.0.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v7.0.0
[6.3.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v6.3.0
[6.2.1]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v6.2.1
[6.2.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v6.2.0
[6.1.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v6.1.0
[6.0.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v6.0.0
[5.0.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v5.0.0
[4.1.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v4.1.0
[4.0.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v4.0.0
[3.1.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v3.1.0
[3.0.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v3.0.0
[2.0.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v2.0.0
[1.0.0]: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/releases/tag/v1.0.0
