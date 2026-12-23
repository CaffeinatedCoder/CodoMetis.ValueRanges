# Entity Framework Core (PostgreSQL)

With the EF Core package you store ranges, range sets and value sets in native PostgreSQL columns,
and your LINQ queries over them run as SQL. A query gives the same answer in the database as the
same code gives in memory.

```bash
dotnet add package CodoMetis.ValueRanges.EFCore.PostgreSQL
```

The 10.x packages work with Npgsql's EF Core provider 10.0.3 or later, which needs EF Core 10.0.4 or later, on .NET 10 or .NET 11. For
EF Core 11, use the 11.x packages: `UseValueRanges()` and `UseValueRangesNodaTime()` throw an
`InvalidOperationException` that names them when the application loads another EF Core major. NuGet
doesn't stop that pairing, because the dependency on the provider has no upper bound.

## Map ranges to PostgreSQL columns

Turn the package on with one line:

```csharp
options.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges());
```

You don't configure value converters, comparers or column types. Every range type maps to its
PostgreSQL range column, and every `RangeSet<TRange, T>` maps to the matching multirange column,
by convention:

| Property type                    | Column type      |
|----------------------------------|------------------|
| `Int32Range`                     | `int4range`      |
| `RangeSet<Int32Range, int>`      | `int4multirange` |
| `DateRange`                      | `daterange`      |
| `RangeSet<DateRange, DateOnly>`  | `datemultirange` |
| `TimeRange`                      | `timerange` ([custom type](#custom-range-types)) |
| `Float64Range`                   | `float8range` ([custom type](#custom-range-types)) |
| `Float32Range`                   | `float4range` ([custom type](#custom-range-types)) |
| … and so on for all types        |                  |

Good to know:

- **The package bridges to Npgsql through `NpgsqlRange<T>`.** The conversion happens at the
  provider boundary, and your properties keep the range types.
- **Scaffolding gives you `NpgsqlRange<T>`.** `dotnet ef dbcontext scaffold` maps range columns to
  `NpgsqlRange<T>`, not to these types, because the package provides no design-time services.
  Change the property types by hand after scaffolding.
- **A property's type picks its mapping, before any column type.** `HasColumnType("int4range")` on
  an `NpgsqlRange<int>` property keeps Npgsql's own mapping. On an `Int32Range` property, the column
  type of another range, such as `int8range`, fails when EF Core builds the model
  (`InvalidOperationException`).
- **A range or multirange column type on its own maps to these types.** Ask EF Core's
  `IRelationalTypeMappingSource` for `FindMapping("int4range")` with no property type, and you get
  the `Int32Range` mapping, or `RangeSet<Int32Range, int>` for `int4multirange`. With
  `UseValueRangesNodaTime`, which turns on Npgsql's NodaTime plugin, that plugin takes `daterange`,
  `tsrange` and `tstzrange` first (`DateInterval`, `NpgsqlRange<LocalDateTime>`, `Interval`). The
  multiranges still map to the core types.
- **An array column type on its own stays Npgsql's.** `text[]` is also the column type of every
  `string[]` and `List<string>` property, so a value set maps only from a property typed as one.

## Query ranges with LINQ

The full range algebra runs as SQL:

```csharp
var day = new DateOnly(2024, 6, 15);

// b."Period" @> @day
bookings.Where(b => b.Period.Contains(day));

// b."Period" && b."Blocked", b."Period" << @other, b."Period" -|- @other, ...
bookings.Where(b => b.Period.Overlaps(other));

// b."Period" * @other                                   (intersection)
bookings.Select(b => b.Period.Intersect(other));

// datemultirange(b."Period") + datemultirange(@other)   (union -> multirange)
bookings.Select(b => b.Period.Union(other));

// b."BlockedDays" @> @day, multirange + - * operators, complement, ...
bookings.Where(b => b.BlockedDays.Contains(day));
bookings.Select(b => b.BlockedDays | b.Period);

// CASE WHEN b."From" <= b."To" THEN daterange(b."From", b."To", '[]') ELSE 'empty' END
bookings.Where(b => DateRange.CreateFinite(b.From, b.To).Contains(day));
```

Each method becomes one PostgreSQL operator or function call:

- **`Contains`, `Overlaps` and `IsContainedBy`** become `@>`, `&&` and `<@`.
- **`IsStrictlyLeftOf`/`RightOf`** become `<<` and `>>`.
- **`DoesNotExtendLeftOf`/`RightOf`** become `&<` and `&>`.
- **`IsAdjacentTo`** becomes `-|-`.
- **`CompareTo` against 0** becomes `<`, `<=`, `>`, `>=` or `=`, for a range and a multirange, in the
  order `OrderBy` sorts by ([Sort ranges](ranges.md#sort-ranges)).
- **`Intersect`** becomes `*`.
- **`Union` and `Except`** turn both ranges into multiranges first, then use `+` and `-`. That
  matches their `RangeSet` return type. A union of two ranges that don't touch is a real
  two-element multirange, never an error.
- **`CreateFinite`, `CreateUnboundedStart` and `CreateUnboundedEnd`** become range constructor
  calls inside a guard. As in memory, a start after the end gives you an empty range. Over a NULL
  element, such as a column of a missing child in an outer join, the range is NULL, as EF Core's own
  `AddDays` is.

Since v4 the eight predicates above (`Contains` through `IsAdjacentTo`) also work on a `RangeSet`,
with either a range or a multirange on the other side. Since 10.0.0 they also work on a range with a
multirange on the other side, as the operator with the range on the left
(`b."Period" &< b."Blocked"`), and `RangeSet.IsContainedBy` runs as `<@`.

On a nullable column, a predicate over a NULL value is `false`, and its negation `true`. That is what
EF Core does for a `string` or `string[]` column, and what the methods return in memory for a `null`
range. So `!b.Period.Overlaps(other)` keeps the rows whose `Period` is NULL, as
`!b.Name.StartsWith("a")` keeps the rows whose `Name` is NULL. The SQL adds
`b."Period" IS NULL OR NOT (…)` for a nullable column and nothing for a required one. Value set
predicates follow the same rule in a query, though in memory they throw for a `null` set. So does
`Contains(day)` when `day` is NULL, as it is for a column of a missing child in an outer join or a
nullable column read with `.Value`.
`CompareTo` keeps its own rule for a NULL column ([Sort ranges](ranges.md#sort-ranges)).

### Read bounds, merge ranges and aggregate

Since v4 you can also read bounds, merge ranges, aggregate per group and compare multiranges:

```csharp
// ORDER BY lower(b."Period") — bound accessors: lower / upper / lower_inc / upper_inc
// A row with no lower bound, or an empty one, sorts last (see "Good to know" below)
bookings.OrderBy(b => b.Period.LowerBound());

// range_merge(b."Period", @other) and range_merge(b."BlockedDays")
bookings.Select(b => b.Period.Merge(other));
bookings.Select(b => b.BlockedDays.Merge());

// range_merge((datemultirange(range_merge(b."Period", @other)) - datemultirange(b."Period"))
//             - datemultirange(@other))                          (the gap between them)
bookings.Where(b => !b.Period.Gap(other).IsEmpty());

// datemultirange(range_merge(b."BlockedDays")) - b."BlockedDays"   and
// datemultirange(@month) - b."BlockedDays"                         (the free slots)
bookings.Select(b => b.BlockedDays.Gaps());
bookings.Select(b => b.BlockedDays.Gaps(month));

// range_agg(b."Period") / range_intersect_agg(b."Period") per group
bookings.GroupBy(b => b.CustomerId)
        .Select(g => g.Select(b => b.Period).RangeAgg());

// range_agg(b."BlockedDays") / range_intersect_agg(b."BlockedDays") over a multirange column
bookings.GroupBy(b => b.CustomerId)
        .Select(g => g.Select(b => b.BlockedDays).RangeIntersectAgg());

// isempty / lower_inf / upper_inf on multirange columns
bookings.Where(b => !b.BlockedDays.IsEmpty());

// Value equality on multirange columns — b."BlockedDays" = @set
bookings.Where(b => b.BlockedDays == someSet);
```

Merging ranges and finding gaps run as functions over multiranges:

- **`Merge`** becomes `range_merge`.
- **`Gap`** becomes `range_merge` of the hull minus both ranges, computed on multiranges. PostgreSQL
  has no gap function, and subtracting one range from another fails when two ranges would remain.
- **`Gaps()` and `Gaps(window)`** on a `RangeSet` become the hull minus the set, and the window
  minus the set.

The state checks on a range become PostgreSQL functions:

- **`IsEmpty()`** becomes `isempty`.
- **`IsUnboundedStart()`** becomes `lower_inf`.
- **`IsUnboundedEnd()`** becomes `upper_inf`.
- **`IsInfinity()`** becomes `lower_inf AND upper_inf`.
- **`IsFinite()`** becomes `NOT lower_inf AND NOT upper_inf AND NOT isempty`.

Good to know:

- **On a `RangeSet`, `IsInfinity()` is an equality check.** The other state checks use the
  multirange forms of the same functions. `IsInfinity()` instead becomes an equality with the
  infinite multirange: `x = '{(,)}'::datemultirange`. `lower_inf AND upper_inf` is right for a
  range but wrong for a multirange, because a multirange can be unbounded at both ends and still
  have a gap. PostgreSQL normalizes multiranges the same way this library does, so the equality is
  exact ([verified against live PostgreSQL](../README.md#verified-against-postgresql)).
- **`LowerBound()` and `UpperBound()` return `T?`.** PostgreSQL's `lower` and `upper` return `NULL`
  for an unbounded or empty range, and the in-memory methods match that. So `== null`, `HasValue`
  and `??` on a bound select the same rows in a query as in memory, on a range or a `RangeSet`
  column. A bound is also a join key,
  `bookings.Join(days, b => b.Period.LowerBound()!.Value, d => d.Date, …)`, where a row without
  that bound joins nothing. A `GroupBy` that ends the query puts the rows without the bound in a group
  under `null`, as in memory.
- **Ordering by a bound puts the rows without it where PostgreSQL puts NULLs.**
  `OrderBy(b => b.Period.LowerBound())` sorts the empty rows and the rows with no lower bound last,
  and `OrderByDescending(b => b.Period.UpperBound())` sorts those with no upper bound first. That
  holds on a required column too, because the bound is NULL there. In memory, `null` sorts first
  ascending and last descending. To sort as memory does, put a `!= null` key in front:
  `OrderBy(b => b.Period.LowerBound() != null).ThenBy(b => b.Period.LowerBound())`, or
  `OrderByDescending` and `ThenByDescending` for the other direction. To sort open starts first, as a
  range's own order does, order by the range: `OrderBy(b => b.Period)`
  ([Sort ranges](ranges.md#sort-ranges)).
- **Discrete upper bounds are adjusted for you.** For `int4range`, `int8range` and `daterange`,
  PostgreSQL normalizes to the half-open form `[lower, upper)`. This library normalizes to the
  closed form `[lower, upper]`. So `UpperBound()` becomes `upper(x) - 1`.
  `UpperBoundInclusive()` becomes `NOT upper_inf(x) AND NOT isempty(x)`, and
  `LowerBoundInclusive()` becomes `NOT lower_inf(x) AND NOT isempty(x)`. The database always
  returns the same results as memory
  ([verified against live PostgreSQL](../README.md#verified-against-postgresql)). On a date range,
  an exclusive `infinity` or `-infinity` is read one day inside, as the row loads
  ([Rows written by other tools](#rows-written-by-other-tools)). On a `YearMonthRange`, `UpperBound()`
  steps back a month instead of a day ([Store a YearMonthRange](#store-a-yearmonthrange)).
- **Aggregates over zero rows differ.** In SQL the aggregates return `NULL` for zero input rows,
  which is standard PostgreSQL aggregate behaviour. The in-memory `RangeAgg()` returns the empty set.
  `RangeIntersectAgg()` returns `null` in both.
- **The factory flags must be constants.** To run as SQL, the bound-inclusiveness flags of the
  factory methods must be compile-time constants, because they pick the bounds literal, such as
  `'[]'`. In practice they always are, because the flags take their default at the call site.

### Match a column against a list of ranges

```csharp
var wanted = new List<Int32Range> { Int32Range.CreateFinite(1, 5), Int32Range.CreateFinite(10, 20) };

// b."Seats" IN (@wanted1, @wanted2)   — one parameter per range
bookings.Where(b => wanted.Contains(b.Seats));
```

Each range in your list goes to PostgreSQL as its own parameter, and `Contains` runs as `IN`. You
get exactly the rows whose range equals one in your list, the same rows as in memory. This works
for a list, an array or any other collection you capture, and for every range type, `TimeRange`
and the NodaTime ranges included.
`Any` and `Count` over the list read the ranges from `VALUES`, so overlapping, adjacent, duplicate
and empty ranges stay what they are. An empty list matches nothing: `Contains` is `false`, `Any`
with a condition is `false` and `Count` with a condition is `0`.

Good to know:

- **`EF.Parameter(wanted)` throws.** It asks for the whole list as one parameter, and Npgsql would
  send that as a multirange rather than as an array of ranges. Remove `EF.Parameter`, and the list
  goes out one parameter per range.
- **Before 9.1.0 a captured list failed.** PostgreSQL rejected the parameter
  (`42809 op ANY/ALL (array) requires array on right side`), and for `TimeRange` Npgsql threw
  (`InvalidCastException`). A constant list and an inline `new[] { … }` already worked.
- **Before 10.0.0, `Any` or `Count` alone over a captured list returned a different answer from
  memory.** Without a `Contains` in the same query, the list went out as one parameter that
  PostgreSQL read as a multirange, which merges overlapping and adjacent ranges and drops empty
  ones. `wanted.Count(w => w.Overlaps(b.Seats))` over `[1,5]` and `[3,8]` was 1 where memory says
  2. If you wrapped the list in `EF.Constant` to avoid that, you can remove the wrapper; it still
  works.
- **A list of `RangeSet` values needs nothing.** It goes out as one array of multiranges, which is
  what it is.

## Store timestamp ranges

Here is what happens to the bounds of `DateTimeRange` and `DateTimeOffsetRange` on the way to the
column:

- **`DateTimeRange` keeps the wall-clock time.** Its bounds are written as `timestamp` with
  `DateTimeKind.Unspecified`. A UTC `DateTime` is read as wall-clock time, not converted.
- **`DateTimeOffsetRange` keeps the instant, not the offset.** Its bounds are converted to UTC for
  `timestamptz`. Values you read back carry the offset `+00:00`. They still compare equal to what
  you wrote, because `DateTimeOffset` equality compares instants.
- **A single value you pass is converted the same way.** `range.Contains(dto)` takes a
  `DateTimeOffset` with any offset, and `range.Contains(dt)` takes a `DateTime` of any `Kind`.
- **`DateTime.MaxValue` becomes `infinity`.** By default Npgsql maps `DateTime.MinValue` and
  `MaxValue` to PostgreSQL's `-infinity` and `infinity`. So a *finite* bound of `DateTime.MaxValue`
  becomes an explicit `infinity` bound in the database. That is still different from an
  *unbounded* end (`upper_inf` stays `false`), so the shape checks behave consistently.
- **A date at the extreme is adjacent to nothing in the database.** Npgsql also writes
  `DateOnly.MinValue` and `MaxValue`, and `LocalDate.MinIsoValue` and `MaxIsoValue`, as
  `-infinity` and `infinity`, and no date is next to those. So `IsAdjacentTo` returns `false` in
  SQL for `[0001-01-01,0001-01-01]` and `[0001-01-02,)`, and `true` in memory, where 0001-01-01 is
  a day like any other. One day inside the extremes the two sides agree. If you set
  `Npgsql.DisableDateTimeInfinityConversions`, the extremes stay dates and the two sides agree
  there too.
- **With `Npgsql.DisableDateTimeInfinityConversions` set, a date range can't end on the last day.**
  PostgreSQL stores `[2026-01-01,9999-12-31]` as `[2026-01-01,10000-01-01)`, and no .NET date type
  holds 10000-01-01, so the row would never load again. `SaveChanges` refuses such a `DateRange`,
  `LocalDateRange` or `YearMonthRange` (one ending on 9999-12), a range set holding one, and a type of
  your own that a value converter stores as one, with an `InvalidOperationException`. `ExecuteUpdate` throws the same exception when you set a column to such
  a value, and the row stays as it was. It also throws for such a property inside a JSON column, where
  the document would get PostgreSQL's `10000-01-01`, and for a value anywhere else in the setter that
  is written as it is, as in `r => r.Id > 0 ? range : r.Period` or `r => r.Blocked.Union(range)`. As an
  operand of `Intersect`, as what `Except` takes away, or inside a number such as `Count`, the range
  isn't written, so `r => r.Blocked.Except(range)` and `r => r.Blocked.Union(range).Count` run and
  store what memory has. A range that a value converter stores as text isn't a date range in the
  database, so `ExecuteUpdate` writes it as it is, and the row loads. A range the statement builds
  from other columns is tested when it runs. If it ends on the last day, the statement fails
  (`PostgresException`, `22P02`) and the row stays as it was, also for a property inside a JSON
  column. A range copied from one property inside a JSON column into another is tested the same way,
  and so is one inside a document, a complex property or a collection that a setter copies whole.
  That includes a column declared `json`, and a JSON column you fill from part of another, as in
  `SetProperty(x => x.R.Doc, x => x.O.Outer.Inner)`. The error message names the property's type and
  the range that failed, such as `DateRange cannot reach past the last day […]; ExecuteUpdate would
  store [2026-01-01,10000-01-01)`.
  So does one that starts after the last day, as in `DateRange.CreateUnboundedEnd(r.Last, false)`
  or `r.Days.Except(DateRange.CreateFinite(start, r.Last, true, true))` where `r.Last` is 9999-12-31:
  PostgreSQL stores it as `[10000-01-01,)`. End the range exclusively on the last day,
  `[2026-01-01,9999-12-31)`, or leave its end open, `[2026-01-01,)`. A query with such a range still runs.
  Npgsql's own `NpgsqlRange<DateOnly>` can also start after the last day: `(9999-12-31,)` is stored as
  `[10000-01-01,)`, so `SaveChanges` and `ExecuteUpdate` throw the same exception for it. A `DateRange`
  with those bounds is empty, and is written as `empty`.
  Rows an earlier release stored that way are found and repaired with the statements in
  [End date ranges before the last day](migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off).
- **With the conversions on, a date range a statement computes can't end on the last day either.** A
  date you pass is sent as `infinity` when it is the last day, so `[2026-01-01,9999-12-31]` is stored
  as `[2026-01-01,infinity]` and loads. A date the statement computes, such as `r.Last.AddDays(1)`
  where `r.Last` is 9999-12-30, is the real 9999-12-31, and PostgreSQL would store
  `[2026-01-01,10000-01-01)`. `ExecuteUpdate` tests a `DateRange`, `LocalDateRange` or range set it
  computes when it runs, also for a property inside a JSON column. If the range ends on that day or starts
  after it, the statement fails (`PostgresException`, `22P02`), the message says the range would store
  `[2026-01-01,10000-01-01)`, and the row stays as it was. Pass `DateOnly.MaxValue` as a value instead,
  or leave the end open. A range that ends earlier, a range with an open end and a range that ends at
  `infinity` are written as before. Rows an earlier release stored that way are found and repaired with
  the statements in [End date ranges a statement computes before the last day](migration.md#end-date-ranges-a-statement-computes-before-the-last-day).
- **A date range a statement computes can't start before 0001-01-01.** PostgreSQL's dates go back to
  4713 BC, and `DateOnly` starts in year 1. So `DateRange.CreateUnboundedEnd(r.Day.AddDays(-2))`, where
  `r.Day` is 0001-01-02, would store `["0001-12-31 BC",)`, which no `DateOnly` holds. The statement
  fails the same way (`PostgresException`, `22P02`), and the row stays as it was. In memory `AddDays`
  throws. A `LocalDateRange` holds those dates, so it is written. This doesn't depend on the infinity
  conversions.
- **Each range of an array is tested too.** `ExecuteUpdate` fails for a `daterange[]` column, or an array
  inside a JSON document, when one range in the value it copies or computes wouldn't load. The same holds
  for an array or list of range sets, such as a `RangeSet<DateRange, DateOnly>[]` in a `datemultirange[]`
  column.
- **A `daterange` column you read as `NpgsqlRange<DateTime>` follows the same rules.** Npgsql sends only
  `DateTime.MaxValue` as `infinity`. An inclusive end at any other time on 9999-12-31 is sent as that
  day, so `SaveChanges` and `ExecuteUpdate` throw `InvalidOperationException` for it with the
  conversions on or off. They do so for an exclusive start on that day as well, such as
  `(9999-12-31,)`. `ExecuteUpdate` reads the value before the statement runs, so `r => r.Stay ?? last`
  throws even when no row takes `last`.

## Indexing a range column, and preventing overlaps

A GiST index over a range column is ordinary EF configuration, and the package isn't involved:

```csharp
modelBuilder.Entity<Booking>()
    .HasIndex(b => b.Period)
    .HasMethod("gist");
```

The index serves `&&`, `@>`, `<@` and the positional operators. It does *not* stop two overlapping
rows from being written, and your application code can't close that gap on its own. Checking for an
overlap and then inserting is a read-then-write race, so under concurrency two requests can both
find the slot free. Only a database constraint is atomic.

### Reject overlapping rows with an exclusion constraint

PostgreSQL's tool for this is an exclusion constraint.
[`EFCore.ComplexIndexes.PostgreSQL`](https://www.nuget.org/packages/EFCore.ComplexIndexes.PostgreSQL)
declares one from your model. It accepts a range column mapped by this package exactly as it accepts
an `NpgsqlRange<T>`. That works because the constraint is declared over the *column*, and these
types map as ordinary scalars:

```csharp
modelBuilder.Entity<Booking>().HasExclusionConstraint(ex => ex
    .WithEquality(b => b.RoomId)     // same room …
    .WithOverlaps(b => b.Period)     // … must not overlap in time
    .HasName("ex_booking_room_period"));
```

The migration creates this:

```sql
CREATE EXTENSION IF NOT EXISTS btree_gist;   -- injected automatically for the scalar `=` element
ALTER TABLE "Bookings" ADD CONSTRAINT "ex_booking_room_period"
  EXCLUDE USING gist ("RoomId" WITH =, "Period" WITH &&);
```

Now a second booking for the same room whose `Period` overlaps an existing one fails. PostgreSQL
raises `23P01` (`exclusion_violation`), and you get a `DbUpdateException` wrapping a
`PostgresException` that names the constraint.

- **Different rooms aren't affected.**
- **Adjacent periods are accepted.** `daterange` is discrete and canonical, so
  `[2024-01-01, 2024-01-10]` and `[2024-01-11, 2024-01-20]` are *adjacent, not overlapping*, and
  both are saved. That is the same distinction `IsAdjacentTo` and `Overlaps` draw in memory.

> **`EnsureCreated()` creates exclusion constraints only with `UseNpgsqlComplexIndexes()`.** A design-time service
> emits them, and `dotnet ef migrations add` loads it automatically. `EnsureCreated()` builds the
> schema through the runtime differ, which doesn't know about them. The table is created, the
> constraint silently isn't, and overlapping rows are accepted. This was verified: a table from
> `EnsureCreated()` carries zero exclusion constraints. Use migrations, add the constraint with
> explicit SQL, or call `UseNpgsqlComplexIndexes()` on the options. That registers the package's
> differ for `EnsureCreated()` too, so the constraints are created.

Everything in this section was run against PostgreSQL 17 with a `DateRange` property, including
the rejected overlap and the accepted adjacent pair.

### Reject overlapping rows with a temporal key (PostgreSQL 18)

PostgreSQL 18 has this rule built in, as a temporal key: a `UNIQUE` constraint whose last column is a
range column marked `WITHOUT OVERLAPS`. `EFCore.ComplexIndexes.PostgreSQL` declares one with
`HasTemporalConstraint`, over any range or multirange column this package maps:

```csharp
modelBuilder.Entity<Booking>()
    .HasTemporalConstraint(b => b.RoomId, b => b.Period, "uq_booking_room_period");
```

The constraint it creates reads back from PostgreSQL as:

```sql
UNIQUE ("RoomId", "Period" WITHOUT OVERLAPS)
```

The rule is the exclusion constraint's. A second booking for the same room whose `Period` overlaps
an existing one fails with a `DbUpdateException` wrapping a `PostgresException`. Its `SqlState` is
`23P01` and its `ConstraintName` is the constraint's name. Bookings for another room, and adjacent
bookings, are saved.

A temporal foreign key goes one step further. It requires each row's period to lie inside the
periods the referenced rows hold for the same key:

```csharp
modelBuilder.Entity<Availability>()
    .HasTemporalConstraint(a => a.RoomId, a => a.Period, "uq_availability_room_period");

modelBuilder.Entity<Booking>()
    .HasTemporalForeignKey<Booking, Availability>(
        b => b.RoomId, b => b.Period, a => a.RoomId, a => a.Period, "fk_booking_room_period");
```

That gives `FOREIGN KEY ("RoomId", PERIOD "Period") REFERENCES "Availabilities"("RoomId", PERIOD "Period")`.
A booking passes when the room's availabilities cover its period together, even across two adjacent
rows. A booking that runs past them, or names a room with no availability, fails with `SqlState`
`23503` (`foreign_key_violation`). PostgreSQL requires the referenced columns to carry a temporal key,
which is why `Availability` declares one.

Good to know:

- **It needs PostgreSQL 18.** Older servers reject `WITHOUT OVERLAPS` as a syntax error. On 16 and
  17, use the [exclusion constraint](#reject-overlapping-rows-with-an-exclusion-constraint) above.
- **`btree_gist` is created for you.** The constraint indexes the scalar key with GiST, which needs
  the extension, and ComplexIndexes adds `CREATE EXTENSION IF NOT EXISTS btree_gist` to the schema.
- **`EnsureCreated()` needs `UseNpgsqlComplexIndexes()`**, exactly as for the exclusion constraint.
- **The API is ComplexIndexes'.** This package adds nothing for temporal keys. They work because
  every range and multirange type here maps to a column whose store type ends in `range`, which is
  what `HasTemporalConstraint` accepts.

Everything in this section was run against PostgreSQL 18 with `EFCore.ComplexIndexes.PostgreSQL`
5.6.0, over a `DateRange`, a `RangeSet<DateRange, DateOnly>` and a `TimeRange` column for the
temporal key, and a `DateRange` column for the foreign key.

## Store a value set in an array column

The same package maps every [value set type](value-sets.md) to its native PostgreSQL array column,
by convention, with nothing to configure. Versions with your own element type, such as
`StringSet<AccessRight>`, are recognized automatically from the open generic type. There is no
registration per element type to forget.

| Property type | Column type |
|---|---|
| `StringSet`, `StringSet<TElement>` | `text[]` |
| `GuidSet`, `GuidSet<TElement>` | `uuid[]` |
| `Int32Set`, `Int32Set<TElement>` | `integer[]` |
| `DateSet` | `date[]` |
| `YearMonthSet` (NodaTime) | `date[]` (month-aligned) |
| … and so on for all types | |

The set operations run as PostgreSQL array operators:

```csharp
// b."Tags" @> ARRAY[@tag]::text[]   — containment, not = ANY: a GIN index always serves it
bookings.Where(b => b.Tags.Contains(tag));

// b."Tags" && @wanted               — order- and duplicate-insensitive, like all of these
bookings.Where(b => b.Tags.Overlaps(wanted));

// b."Tags" <@ @allowed  /  b."Tags" @> @required
bookings.Where(b => b.Tags.IsSubsetOf(allowed));
bookings.Where(b => b.Tags.IsSupersetOf(required));

// b."Tags" <@ @allowed AND NOT (b."Tags" @> @allowed)   — the negated converse, not <>,
// so proper containment stays duplicate-insensitive like everything else here
bookings.Where(b => b.Tags.IsProperSubsetOf(allowed));

// cardinality(b."Tags") > 2  /  cardinality(b."Tags") = 0
bookings.Where(b => b.Tags.Count > 2);
bookings.Where(b => b.Tags.IsEmpty);

// array_remove(b."Tags", @tag)  — preserves canonical form, so it composes freely
bookings.Where(b => b.Tags.Remove(tag).Count > 1);

// array_cat(b."Tags", @more) @> ARRAY[@tag]::text[]
bookings.Where(b => b.Tags.Union(more).Contains(tag));
```

`Union`, `Add`, `Intersect` and `Except` run as SQL too, on every set type except the two text
ones. The result is deduplicated and sorted, as in memory, so you can compare it, count it, group
by it and store it:

```csharp
// ARRAY((SELECT DISTINCT ON (vr0.x) vr0.x
//        FROM unnest(array_cat(b."Codes", @more)) WITH ORDINALITY AS vr0(x)
//        WHERE vr0.x IS NOT NULL
//        ORDER BY vr0.x, vr0.ordinality)) = @expected
bookings.Where(b => b.Codes.Union(more) == expected);

// the same subquery over unnest(b."Codes"), keeping the elements @wanted contains
bookings.Where(b => b.Codes.Intersect(wanted).Count > 1);

// stores the deduplicated, sorted set
bookings.Where(b => b.Id == id)
        .ExecuteUpdate(s => s.SetProperty(b => b.Codes, b => b.Codes.Add(code)));
```

On `StringSet` and `StringSet<TElement>`, `Union`, `Add`, `Intersect` and `Except` run as SQL
with the result left unsorted. PostgreSQL sorts `text` by the database collation rather than
ordinally, so it can't build the order your sets have in memory. They run where order and repeats
don't count, and the query throws everywhere else
([Combine sets with `Union`](#combine-sets-with-union)).

Good to know:

- **Equal values keep the first copy, as in memory.** `DecimalSet` keeps whichever of `1.0` and
  `1.00` comes first, and `Float64Set` and `Float32Set` whichever of `-0` and `0`. For a `Union`,
  the set you call it on comes first.
- **The deduplicated form costs a subquery per row.** It took about 1.5 µs a row over ten elements
  on PostgreSQL 16, roughly fifteen times a bare `array_cat`. Where order and duplicates can't
  change the answer, the query skips it: under `Contains`, `Overlaps`, the subset and superset
  methods, `IsEmpty` and a null test, and in the final `Select`, which is loaded and put in
  canonical form anyway.
- **Your own element types must sort as their underlying type does.** In the database,
  `Int32Set<OrderId>` sorts the stored integers. In memory it sorts by `OrderId.CompareTo`.
  [How your element types sort and serialize](value-sets.md#how-your-element-types-sort-and-serialize)
  says what that requires.
- **`Remove` keeps the set canonical.** `array_remove` leaves the array sorted and deduplicated,
  so you can combine it with anything. The text set operations are different, as the next section
  shows.
- **Your own element types travel as their underlying type.** An `AccessRight` parameter is bound
  as `text`, and loading a row runs the element's validation again.
- **An empty set and `NULL` stay different.** They are `{}` and `NULL` in the column. Whether the
  column allows `NULL` is up to the property.
- **A NULL set or element gives NULL.** In a query, `Union`, `Intersect` and `Except` give NULL when
  either set is NULL, and `Add` and `Remove` give NULL when the set or the element is. A `Select`
  loads `null` for those rows, and `Where(… == null)` selects them. In memory, they throw for a
  `null`.
- **A string set column compares its elements by the column's collation.** Memory compares them
  ordinally. A case- or accent-insensitive collation would make `Contains`, the subset operators,
  `==` and `Remove` answer differently in the database, and `Remove` in `ExecuteUpdate` would delete
  elements memory keeps. So building the model throws for a collation on a `StringSet` or
  `StringSet<TElement>` property unless it compares bytes: `"C"`, `"POSIX"`, `ucs_basic`,
  `pg_c_utf8` or `default`. `EF.Functions.Collate` over a string set throws the same way. A column
  that something outside your model gave a collation can't be checked, so keep that collation
  deterministic.
- **The value you compare with a string set brings its collation too.** PostgreSQL compares under the
  collation of either side. So a query throws when it compares a string set with a value from a column
  whose collation may not compare bytes, or with `EF.Functions.Collate(value, …)` under one, and the
  message names the collation. That covers `Contains`, `Add`, `Remove`, `==` and the subset operators,
  in `ExecuteUpdate` too. To compare such a value as memory does, write
  `g.Members.Contains(EF.Functions.Collate(g.Owner, "C"))`. A collation the column type declares,
  `HasColumnType("text COLLATE \"ci\"")`, counts as the column's, also for a property of a collection
  inside a JSON column, which PostgreSQL reads under it. The collation stays with a value that the
  query reads from a list, `new[] { g.Owner }.Any(n => g.Members.Contains(n))`, or from a table-valued
  function mapped to an entity with one property. One mapped to several properties gives each the
  default collation and runs. A collation that a domain brings is not seen: a column typed
  with a domain such as `CREATE DOMAIN ci_text AS text COLLATE "ci"` is compared under the domain's
  collation, without an error, so write `EF.Functions.Collate(g.Owner, "C")` there yourself. From
  11.0.0 on, a query that compares a string set with a domain-typed column is refused.
- **Plain arrays keep their own mapping.** `T[]` and `List<T>` properties keep their native Npgsql
  mapping, and both can sit next to value sets in one model. Scaffolding a database gives you plain
  arrays, because choosing a set type is a decision you make in your model.
- **The NodaTime package adds five set types.** The same `UseValueRangesNodaTime()` call registers
  them. `YearMonthSet` stores first-of-month dates, and reading checks that each date is the first
  of its month, exactly like `YearMonthRange`.

### Match a column against a list of sets

```csharp
var wanted = new List<StringSet> { StringSet.From("a", "b"), StringSet.From("c") };

// b."Tags" IN (@wanted1, @wanted2)   — one parameter per set
bookings.Where(b => wanted.Contains(b.Tags));

// EXISTS (SELECT 1 FROM (VALUES (@wanted1), (@wanted2)) AS w("Value") WHERE w."Value" && b."Tags")
bookings.Where(b => wanted.Any(w => w.Overlaps(b.Tags)));
```

Each set in your list goes to PostgreSQL as its own parameter, and `Contains` runs as `IN`. `IN`
compares the column with each set in turn. Every set is stored deduplicated and sorted, so you get
exactly the rows whose set equals one in your list, the same rows as in memory. This works for a
list, an array or any other collection you capture, and for every set type. `Any` and `Count` over
the list read the sets from `VALUES`.

Good to know:

- **`EF.Parameter(wanted)` throws.** It asks for the whole list as one parameter. A set is already
  a PostgreSQL array, so that parameter would be an array of arrays, which PostgreSQL doesn't have.
  Remove `EF.Parameter`, and the list goes out one parameter per set.
- **Your parameterized-collection setting is kept.** A context set to
  `UseParameterizedCollectionMode(ParameterTranslationMode.Constant)`, and a list wrapped in
  `EF.Constant`, still put the sets into the SQL as literals.
- **An empty list matches nothing.** `Contains` is `false`, `Any` with a condition is `false` and
  `Count` with a condition is `0`, as in memory. Before 10.0.0, `Any` and `Count` over an empty
  list threw (`InvalidOperationException`, "Empty collections are not supported as inline query
  roots").
- **Before 9.1.0 a captured list failed.** Npgsql sent it as one array parameter and threw
  (`InvalidCastException`) because it couldn't write the array of arrays. A constant list and an
  inline `new[] { … }` already worked.
- **A text set operation in the database matches one set, not a list of several.**
  `wanted.Contains(b.Tags.Union(more))` throws when `wanted` holds more than one set, because `IN`
  compares arrays as written, as the next section explains. With one set, EF Core writes `==`,
  which runs. On the other set types both run.

### Combine sets with `Union`

On every set type except the two text ones, `Union`, `Add`, `Intersect` and `Except` give the
deduplicated, sorted set shown above, and you can use them anywhere. This section is about
`StringSet` and `StringSet<TElement>`.

On text, PostgreSQL can't sort the result as memory does, because it sorts `text` by the database
collation rather than ordinally. So these four run as SQL and leave the result unsorted. `Union` is
`array_cat`, which also repeats an element both sets hold. `Add` appends the element, and
`Intersect` and `Except` filter the first set. Most uses don't depend on order or repeats, and
they run as SQL with the answer memory gives:

```csharp
bookings.Select(b => b.Tags.Union(more));                    // fine: read back deduplicated and sorted
bookings.Where(b => b.Tags.Union(more).IsSupersetOf(need));  // fine: @> ignores order and repeats
bookings.Where(b => b.Tags.Union(more).Count > 2);           // fine: counts the distinct elements
bookings.Where(b => b.Tags.Intersect(more) == expected);     // fine: compared by mutual containment
bookings.OrderBy(b => b.Tags.Union(more));                   // throws
```

`Count` counts the distinct elements, `(SELECT count(DISTINCT x) FROM unnest(…))`. `==` and `!=`
compare by mutual containment: two sets are equal when each contains the other, `a @> b AND
b @> a`, and neither order nor repeats change that. Plain array equality would get both wrong in
the database:

- **`{a,c} ∪ {a,b} = {a,b,c}` is false** because of the repeated element.
- **`{a,c} ∪ {b} = {a,b,c}` is false** because of the order alone, where nothing repeats.

Comparing two stored columns keeps `=`, which a btree index can serve
([Rows written by other tools](#rows-written-by-other-tools)).

The check runs on the **translated SQL**, right before it is sent, so it doesn't matter how you
write the query. It follows every value derived from one of these four: the operation itself,
`array_remove` over one, a conditional or `??` that may return one, and a subquery or `Concat`
column that projects one. Such a value may feed:

- **`@>`, `<@` and `&&`**, that is `Contains`, `Overlaps`, and the subset and superset methods.
- **`Remove`, `IsEmpty` and `Count`.**
- **`==` and `!=`.**
- **A null test.**
- **The outermost projection**, which is loaded and so put in canonical form.

Anything else throws, including:

- **`GroupBy`, `Distinct` and `OrderBy`.**
- **`Union`, `Intersect` and `Except` of queries.**
- **`Contains` over a list of several sets.**
- **An `ExecuteUpdate` value.** It would store the unsorted array, and from then on `==` against
  that row would be wrong for good.

Good to know:

- **Before 10.4.0, less of this ran as SQL.** `Intersect`, `Except` and `Add` on text ran in memory
  only, and `Count`, `==` and `!=` over a text `Union` computed in the database threw. In a
  projection, `Count` ran in memory on the loaded set.
- **Before 9.0.0 the check missed most cases.** A LINQ-level pattern caught only `==`/`Equals` in
  predicates and `Count` over a bare union. A projection, a conditional, a coalesce, a grouping
  key, `Distinct` and `ExecuteUpdate` all ran and returned wrong answers.
- **Keep the SQL check in place.** The check runs from a decorator around the provider's
  `IRelationalParameterBasedSqlProcessorFactory`, and it **fails closed**. A text `Union` running as
  SQL carries the placeholder name `valueranges_union_without_sql_guard` until the check builds it
  as `array_cat`, and `Add`, `Intersect` and `Except` carry `valueranges_add_without_sql_guard` and
  its siblings. Suppose something replaces that service after `UseValueRanges()`, such as a
  `ReplaceService` call or another extension that replaces it rather than decorating it. Then every
  query with one of them running as SQL fails with PostgreSQL's
  `function valueranges_union_without_sql_guard(…) does not exist`, instead of running as if the
  check weren't there. On the other set types the check also builds the deduplicated form, so
  their `Union`, `Add`, `Intersect` and `Except` fail the same way, naming
  `valueranges_canonical_union_without_sql_guard` or its `add`, `intersect` or `except` sibling.
  So does a `GroupBy` that ends the query on a bound, `Length` or `Clamp`: it carries
  `valueranges_final_grouping_key_without_sql_guard`.
  Decorate the registered factory rather than replacing it, and both keep working.
- **There is no package-specific switch for the in-memory form, on purpose.** `AsEnumerable()` is
  the framework's own boundary, and everyone reads it the same way. Its cost, fetching every
  matching row, is visible where you pay it. A marker buried inside the expression would look local
  and cheap, and still force the same full load.
- **Text can't be sorted in SQL the way your sets are.** PostgreSQL sorts `text` by the database
  collation rather than ordinally, so a sorted result would disagree with the order your sets have
  in memory, one layer down. The other set types sort the same way in both, which is why their
  `Union` is deduplicated and sorted in the database.

### Index a value set column

A GIN index is ordinary EF configuration, and the package isn't involved:

```csharp
modelBuilder.Entity<Booking>()
    .HasIndex(b => b.Tags)
    .HasMethod("GIN");
```

`Contains` runs as containment (`@>`) on purpose, rather than as `= ANY(...)`, because only
containment can use a GIN index. That gives you one code path, and it can always use the index.

### Rows written by other tools

Set equality (`==`) runs as SQL `=`, which compares arrays in order. It means set equality exactly
because every writer stores canonical form. Rows that other tools wrote in a non-canonical order
still match every *operator* above correctly: `@>`, `<@`, `&&` and the proper-containment pairs
ignore both order and duplicates. Those rows are put in canonical form when you load them.

Two members depend on every writer storing canonical form:

- **`==`**, because SQL `=` compares arrays as sequences.
- **`Count`**, because it runs as `cardinality`, which ignores order but *not* duplicates. A row
  stored as `{b,a,b}` loads as the two-element set `{a,b}`. So `set.Count` is 2 in memory, while
  `WHERE "Tags".cardinality = 2` doesn't match the row and `= 3` does.

`IsEmpty` isn't affected. An array is empty exactly when it has no elements, however many times
any of them repeats.

`Union`, `Add`, `Intersect` and `Except` don't depend on it either. On every set type except text
they deduplicate and sort whatever the row holds. On text, `Count` over them counts the distinct
elements and `==` compares by mutual containment. Either way, comparing or counting their result
gives the answer memory gives, even over such a row.

A NULL element another tool stored can't be loaded: reading the row throws. Where a query builds
the deduplicated form, `Union`, `Add`, `Intersect` and `Except` drop it, as a set never holds one.
Under the containment operators the query skips that form, and there, as on the column itself, a
NULL element never matches. `Count` on the column counts it.

A date range that another tool wrote with an exclusive infinite bound loads one day short. For
example, `daterange('2026-01-01', 'infinity')` loads as `[2026-01-01,9999-12-30]`, and
`(-infinity,2026-01-01]` as starting on 0001-01-02. `DateOnly.MaxValue` and `MinValue` stand for
`infinity` and `-infinity`, so the range can hold the extreme only when it includes the infinity.
The literal, JSON and a JSON column read the same text the same way.

In a query, the bound methods read those rows as they load. On a `DateRange` or a `RangeSet` of
them, `LowerBound()` gives 0001-01-02 and `UpperBound()` gives 9999-12-30 in the database as in
memory. `LowerBoundInclusive()` gives `true`, and `Clamp` clamps to those days. The same goes for a
bound the database computes: `(,)` minus a range that ends at `DateOnly.MinValue` starts at an
exclusive `-infinity` in the database, and on 0001-01-02 in memory.

- **A `LocalDateRange` that starts at an exclusive `-infinity` keeps the extreme in a query.** It
  loads as starting on -9998-01-02, the day after `LocalDate.MinIsoValue`, and PostgreSQL has no
  such date. So in a query `LowerBound()` and `Clamp(LocalDate.MinIsoValue)` give
  `LocalDate.MinIsoValue`. Its upper side reads 9999-12-30, as a `DateRange` does.
- **With `Npgsql.DisableDateTimeInfinityConversions` set, such a row doesn't load.** Reading it
  throws (`InvalidCastException`), and a query that returns its infinite bound throws the same way.

`Shift` and `Expand` keep a bound that stands for an infinity where it is, so a row read from
`tsrange('2026-01-01', 'infinity')`, moved and saved, still ends at `infinity`
([Move or widen a range](ranges.md#move-or-widen-a-range)). A `daterange` with an exclusive
`infinity)` is the exception on the way back: it loads as `[x,9999-12-30]`, and that saves as
`[x,9999-12-31)`, a finite date, whether or not you moved it.

If other tools write open-ended dates into your tables, have them write an absent bound
(`daterange('2026-01-01', NULL)`, which loads as `[2026-01-01,)`) or an inclusive one
(`'[2026-01-01,infinity]'`, which loads as `[2026-01-01,9999-12-31]`). The same holds for
`LocalDateRange` ([Domain width](architecture.md#domain-width-and-the-boundary)).

A `YearMonthRange` column can't load the exclusive form at all. `[2026-01-01,infinity)` holds every
day up to 9999-12-30, which ends part-way through a month, so the query throws
`InvalidOperationException`, as it does for any range that covers part of a month. `(-infinity,x)`
fails the same way at its start. The absent and the inclusive forms work: `[2026-01-01,infinity]`
loads as `[2026-01,9999-12]`, and `daterange('2026-01-01', NULL)` as `[2026-01,)`.

The difference comes from reading rows normalized while leaving them as written. The alternatives
are rewriting other tools' rows on read, or not translating `Count` at all, and neither is worth it
for the common case. If you query `Count` on a table that other tools also write, put the data in
canonical form when it comes in.

## Put a range or set inside a JSON column

A range, multirange or value set can sit inside a complex or owned type mapped to a `jsonb` column:

```csharp
modelBuilder.Entity<Contract>().ComplexProperty(c => c.Terms, terms => terms.ToJson());
```

**The document holds the column's text, not the API's JSON.** Each property is written as the text
of its PostgreSQL store type. A query that reaches into the document casts it to that type, so the
operators run exactly as on a plain column:

```json
{ "Period": "[2026-01-01,2026-06-30]", "Blocks": "{[2026-02-01,2026-02-28]}", "Tags": "{a,b}" }
```

```sql
WHERE CAST(c."Terms" ->> 'Period' AS daterange) @> @day
```

That text belongs to the database, and it differs from what System.Text.Json writes for the same
value in an API payload:

| Value | API JSON | Inside the document |
|---|---|---|
| a value set | `["a","b"]` | `"{a,b}"` |
| a `YearMonth` range or set (wrapper arity too) | `"[2026-01,2026-06]"`, `["2026-01"]` | month-aligned dates: `"[2026-01-01,2026-06-30]"`, `"{2026-01-01}"` — the cast reads dates |
| a temporal value | every tick (BCL) or nanosecond (NodaTime) | the store's microsecond, truncated toward 2000-01-01 as Npgsql truncates a parameter |
| `MinValue` / `MaxValue` of `DateTime`, `DateTimeOffset`, `DateOnly`, and `Instant`, `LocalDate`, `LocalDateTime` extremes | the extreme value | `-infinity` / `infinity`, as Npgsql sends them |
| a NodaTime date or timestamp in year 0 or earlier | `"[-0005-03-01,2026-01-01]"` | PostgreSQL's era form, `"[0006-03-01 BC,2026-01-01]"` — the cast reads it, and the ISO form fails it |

This text is also a **stored format**. Changing it later would mean migrating stored documents, not
recompiling. The temporal rule keeps the three copies of a value in agreement:

- **A document loads to the same value a native column would.**
- **A query that casts out of the document compares the value a parameter carries.**

If the document held every digit and let the server round them, `Doc.Period == period` would miss
the row it was saved from. `TemporalStoreParityTests` checks the rule against a live server.

**What works inside the document** (measured against PostgreSQL 17):

| Operation | |
|---|---|
| `SaveChanges`: insert, tracked change (to and from `null` too), nested complex types, replacing the whole document | ✓ — a complex type rewrites the whole document; an owned type writes a lone changed property with `jsonb_set`, and rewrites the document when several change |
| `null` and empty, kept apart | ✓ |
| the range and set operators, bounds, `Count`, projections | ✓ |
| `ExecuteUpdate` of the whole JSON property, a JSON-to-JSON copy, a range or multirange | ✓ — a range is then stored in PostgreSQL's own text form under `DateStyle = ISO` and `TimeZone = UTC`, whatever `DateStyle` or `TimeZone` the database or role declares, so it reads back on every connection. A float range or range set **fails** (`22P02`) while `extra_float_digits` is below 1, where one of its bounds would be printed as another number |
| `ExecuteUpdate` of a value set | **refused** — EF Core would write it with `to_jsonb`, a JSON array the document cannot hold, and the row would no longer load. Recognized in the translated `UPDATE`, so it holds however the setter reaches the property (a join, `EF.Property`, a nested complex type). A value set a value converter stores as text of its own runs: `to_jsonb` writes the converter's text, which is what the document holds |
| `ExecuteUpdate` of a whole complex property that contains a value set | ✓ — EF serializes the complex value through the plugin's writer |
| `ExecuteUpdate` setting a property to `null` | depends on how you write it. A value that is `null`, as in `SetProperty(r => r.Doc.MaybePeriod, none)`, fails for every type: a range or multirange in PostgreSQL (`42804`, the untyped `NULL` in `to_jsonb(NULL)`), and a value set is refused before the statement is sent, for the same reason. `r => null` writes JSON `null` into a nullable property and keeps the rest of the document, and is **refused** (`InvalidOperationException`) for one that isn't nullable. A `null` behind a condition, as in `r => r.Id > 0 ? null : r.Doc.Period`, is **refused** for a range or multirange that isn't nullable: it would write JSON `null`, and the row would no longer load. A value that can be `null` on some row is refused the same way: a nullable column, a nullable property of a document, a property inside a nullable part of one, or a subquery that may find no row. Give it a fallback, as in `r => r.MaybePeriod ?? DateRange.Empty` |
| `ExecuteUpdate` on an owned JSON type | refused by EF Core |

Good to know:

- **A filter inside the document doesn't use the column's index.** It casts out of the document
  first. If such a query is hot, keep the value in a plain column of its own as well.
- **A type of your own works there too.** Give the property a value converter to the range or set, as on a
  column: `terms.Property(t => t.Stay).HasConversion(s => s.Range, r => new Stay(r))`. The document holds
  the same text as for the range itself, and the table above applies. Up to 10.7.0 `SaveChanges` threw an
  `InvalidCastException`.
- **A document that holds JSON `null` in a property that isn't nullable doesn't load.** You get an
  `InvalidOperationException` that names the type: `The JSON document holds null where the model requires a
  value of type 'RangeSet<DateRange, DateOnly>'`. Write a value into the document, or make the property
  nullable.
- **Before 9.0 these types couldn't be saved in a `ToJson()` type.** `SaveChanges` threw a
  `NullReferenceException` from inside EF, because the package's type mappings had no JSON reader
  or writer.

## Custom range types

Three range types map to a PostgreSQL range type the database doesn't ship. You create it once, from
your model, and the rest works as for the built-in ones:

| .NET type | Column types | Create it with | Good to know |
|---|---|---|---|
| `TimeRange` | `timerange`, `timemultirange` | `HasPostgresRange("timerange", "time")` | No `24:00:00`, see [below](#timerange-and-the-custom-timerange-type) |
| `Float64Range` | `float8range`, `float8multirange` | `HasPostgresRange("float8range", "double precision")` | Finite values only, and no `subtype_diff`, see [below](#float64range-and-the-custom-float8range-type) |
| `Float32Range` | `float4range`, `float4multirange` | `HasPostgresRange("float4range", "real")` | Finite values only, see [below](#float64range-and-the-custom-float8range-type) |

All three also need `EnableUnmappedTypes()` on the Npgsql data source, so Npgsql can send a type it
doesn't know by name. The value sets need nothing extra: `Float64Set` is a native `double
precision[]` column, and `Float32Set` a native `real[]` column.

### Use migrations with a custom range type

From 10.5.0 on, migrations need no extra call. `migrations add` works every time for a
`TimeRange`, `Float64Range` or `Float32Range` column, and for a `RangeSet` column of these types.

From 10.8.0 on that holds inside a `ToJson()` document as well, for `migrations remove` too, and a
default value or a seed on such a column needs no `MapRange` either. In 10.5.0 to 10.7.0,
`migrations remove` throws half-way for a custom range in a document, after it has deleted the
migration's files, and the next migration is empty; with `MapRange` left in and a `RangeSet` in the
document, `Database.Migrate()` throws `Cannot create multirange type mapping`. A default or a seed
fails `migrations add` with `Cannot scaffold C# literals of type 'NpgsqlRange`1[...]'`; add the
`MapRange` call below for it.

Earlier versions (10.4.0 and before) scaffold the first migration, and the next one that changes
anything fails (`NullReferenceException`) and writes no migration. In those versions, add one `MapRange` call for each custom range type in your model:

```csharp
options.UseNpgsql(connectionString, npgsql => npgsql
    .UseValueRanges()
    .MapRange<TimeOnly>("timerange")     // for TimeRange columns
    .MapRange<double>("float8range")     // for Float64Range columns
    .MapRange<float>("float4range")      // for Float32Range columns
    .ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));
```

Good to know:

- **The call covers only the range columns there.** In those versions a `RangeSet` column of these
  types fails with or without `MapRange`. Upgrade to get migrations for such a column.
- **You can leave the call in after you upgrade.** With it, the migration and the database are the
  same, and your properties keep this package's mapping.
- **A property of your own typed `NpgsqlRange<double>`, `<float>` or `<TimeOnly>`.** With a `MapRange`
  call for its element type it keeps Npgsql's mapping, under the store type you chose. An
  `NpgsqlRange<double>[]` property of yours maps to `float8multirange` even when you mapped the single
  range to a type name of your own: Npgsql cannot map the array of a range you defined.
- **Why it failed.** A migration snapshot records a `TimeRange` property under Npgsql's own type,
  `NpgsqlRange<TimeOnly>`, with the column type `timerange`. Nothing mapped that pair, so EF Core
  failed when it compared your model with the snapshot. This package maps the pair now
  ([#561](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/561)).

## TimeRange and the custom timerange type

`timerange` isn't built into PostgreSQL. To use `TimeRange` columns you need two one-line additions
beyond `UseValueRanges()`:

```csharp
// 1. The database needs the type — this generates
//    CREATE TYPE timerange AS RANGE (SUBTYPE = time) in your migrations
//    (PostgreSQL auto-creates timemultirange alongside it):
modelBuilder.HasPostgresRange("timerange", "time");

// 2. Npgsql needs permission to resolve the unmapped type on the wire:
options.UseNpgsql(connectionString, npgsql => npgsql
    .UseValueRanges()
    .ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));
// (call EnableUnmappedTypes() on your own NpgsqlDataSourceBuilder instead
//  if you pass a pre-built NpgsqlDataSource to UseNpgsql)
```

Everything else works on its own. All of PostgreSQL's range and multirange operators, functions
and aggregates are polymorphic (`anyrange`/`anymultirange`). So every LINQ query runs as SQL on the
custom type exactly as on the built-in ones
([verified against live PostgreSQL](../README.md#verified-against-postgresql)).

Good to know:

- **`TimeOnly` has no `24:00:00`.** PostgreSQL's `time` accepts the special value `24:00:00`, which
  `TimeOnly` can't represent. To say "until the end of the day", use an unbounded end or an
  inclusive `TimeOnly.MaxValue` bound.
- **A stored `24:00:00` bound fails to load.** If another tool wrote one, such as `[22:00,24:00)`,
  loading the row throws `ArgumentOutOfRangeException` from Npgsql's `time` read, and so does a
  query that selects the bound. Rewrite such rows to an unbounded end:
  `UPDATE … SET hours = timerange(lower(hours), NULL)`.

## Float64Range and the custom float8range type

Create the type without a `subtype_diff`, and turn on unmapped types as for `timerange`:

```csharp
// CREATE TYPE float8range AS RANGE (SUBTYPE = double precision) in your migrations;
// PostgreSQL creates float8multirange alongside it.
modelBuilder.HasPostgresRange("float8range", "double precision");

options.UseNpgsql(connectionString, npgsql => npgsql
    .UseValueRanges()
    .ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));
```

Every LINQ query on a `Float64Range` or `RangeSet<Float64Range, double>` column runs as SQL, as on
the built-in types. A constant you write in the query, such as `r.Score.Contains(0.5)`, is sent as
`'0.5'::double precision`, the exact `double` you wrote.

Good to know:

- **Leave out `subtype_diff`.** The usual `subtype_diff = float8mi` overflows when PostgreSQL builds
  a GiST index over very large values, and the insert or `CREATE INDEX` fails (`22003`). Without it,
  the index builds and serves the range operators.
- **Only finite values load.** A row that another tool wrote with `NaN` or an infinity in a bound
  throws when you load it (`ArgumentException`). A `NaN` or infinite parameter throws before the query
  runs. A query over such a row still runs, though, in PostgreSQL's order: see [Keep NaN and infinity
  out of a float column](#keep-nan-and-infinity-out-of-a-float-column).
- **A value the query computes is checked in the database.** When you pass a computed value, as in
  `r.Score.Contains(r.Reading + offset)`, the SQL tests the result where it is used. A `NaN` or an
  infinity fails the query (`PostgresException`, `22P02`), and the message says
  `operands are finite numbers only`. The same goes for a value from a list that the query builds or a
  subquery computes, as in `limits.Any(v => r.Score.Contains(v))`, and for an element of your own
  wrapper type, as in a `Float64Set<Score>`. So does a `float` that a compiled query, `EF.Parameter` or `EF.Constant` hands to a
  `double` range or set, which the query converts in SQL. A `float` constant in such a value, as in
  `r.Small + 0.1f` or `r.Small + EF.Constant(k)`, is sent as `real`, also when the value goes to a `double`
  range or set, so the database computes `float` arithmetic in it as .NET does. A value you convert to
  an integer on the way is computed as EF Core writes it.
  The rest of such a query computes `float` as .NET does too, so `x.V == x.Small + 0.1f` beside
  `x.Ratio.Contains(x.V)` finds the rows memory finds, and a `Sum` of `float` values adds in `double` and rounds once.
  `(int)x.V` truncates, as C# does, where PostgreSQL rounds. This
  holds for every query and `ExecuteUpdate` that asks a float range or set about a column or a computed
  value. With such a question in a query filter (`HasQueryFilter`), that is every query on the entity. A query
  that doesn't ask one is sent as EF Core writes it.
  A `float` result too large or too small for a `float` fails the query, as in `r.Small * 10f` at `3e38f`
  (`PostgresException`, `22003`), where .NET gives infinity or a very small number. To let it through, compute in
  `double`: `(double)r.Small * 10`. The SQL holds the expression twice, so a volatile function in it
  runs twice. In a `Where`, PostgreSQL may check another condition first. A row that condition already
  excludes doesn't fail the query.
- **`ExecuteUpdate` stores finite values only.** A value you write into a float range, range set or
  set column is tested as a whole before it is stored, also when it comes from a column that another
  tool wrote. If it holds a `NaN` or an infinity, the statement fails (`PostgresException`, `22P02`)
  and no row changes. The same goes for a float range or range set
  you write into a property of a JSON column. A float range, range set or set copied from one property
  of a JSON column into another is tested the same way, and so is one inside a document, a complex
  property or a collection that a setter copies whole. That includes a column declared `json`, and a
  JSON column you fill from part of another, as in `SetProperty(x => x.R.Doc, x => x.O.Outer.Inner)`.
  Inside a JSON document another tool can also store text that no float holds, such as `1E+400`,
  `1e-400`, `1e39` in a `Float32Range`, `0x1p4` or a word, and such a copy fails the same way, at every
  item of a collection. So does a set that holds a NULL or a second dimension, and JSON that isn't a
  string, unless it is `null` at a nullable property. Text that holds a finite number, such as the subnormal `5e-324`, is copied as it is.
  Reading every element costs time: copying whole documents over 200,000 rows took 5.4 s on
  PostgreSQL 16, 2.3 times the 2.3 s it took when only `NaN` and the infinities were looked for,
  while a copy of one property costs about the same as before (2.5 s against 2.4 s).
  A chain of part setters of one JSON column repeats the earlier setters' tests: three chained parts
  over 200,000 rows took 2.68 s on PostgreSQL 16, against 1.70 s without that repetition, and a whole
  document with one part about 15% more.
  The error message names the property's type and the value that failed, such as `Float64Set holds
  finite numbers only; ExecuteUpdate would store {1,NaN}`. A range or set that a value converter stores as text
  isn't a float range in the database, so it is written as it is.
- **`Float32Range` works the same way over `float4range`.** Create it with
  `HasPostgresRange("float4range", "real")`. There is no `subtype_diff` to leave out: `float4mi`
  returns `real`, and PostgreSQL accepts only a function that returns `double precision`.
- **The text is PostgreSQL's.** `ToString()`, a SQL literal and JSON all print a `double` the way
  PostgreSQL does, so `1e23` is `9.999999999999999e+22` and `1e15` is `1e+15`. A `float` prints as
`real` does: `1e6f` is `1e+06`, and `0.1f` is `0.1`, never the `0.10000000149011612` of the same value
as a `double`.

### Keep NaN and infinity out of a float column

The finite-only rule covers every value your code creates, binds or loads. It can't cover a row that
another tool writes into the same column. A query that runs in the database over such a row answers
in PostgreSQL's order, where `NaN` sorts above every number, and only loading the entity throws:

| Another tool stored | Your query | Result |
|---|---|---|
| `Score = '[0,NaN)'` | `Where(r => r.Score.Contains(1e308))` | the row matches |
| `Ratio = 'NaN'` in a `double` column | `Where(r => r.Score.Contains(r.Ratio))` on `[0,)` | the row matches |
| `Weights = '{1,NaN}'` | `Select(r => r.Weights.Count)` | 2 |

A value read from a table answers this way as a column, as an element of an array column, as in
`r.Limits.Any(v => r.Score.Contains(v))` or `r.Score.Contains(r.Limits[0])`, and as a property that
only one type of a TPC hierarchy has. A slice of an array column, as in `r.Limits.Skip(1)`, and a
value that a subquery picks are checked like a value the query computes. The columns of an entity
that you map to a table-valued function with `HasDbFunction` are taken for stored values, so a
function that computes a `NaN` answers in PostgreSQL's order too.

`ExecuteDelete` deletes the rows that the same query selects. `ExecuteUpdate` is the one place where
such a row doesn't pass: copying its value into a float range, range set or set column fails, because
the row it wrote would never load.

To keep these values out of the database, give each float column a CHECK constraint:

```csharp
modelBuilder.Entity<Reading>().ToTable(table =>
{
    // A range: both bounds. lower and upper return NULL for an unbounded side and the empty range,
    // and a CHECK that is NULL passes.
    table.HasCheckConstraint("CK_Reading_Score_Finite",
        """lower("Score") NOT IN ('NaN', 'Infinity', '-Infinity') AND upper("Score") NOT IN ('NaN', 'Infinity', '-Infinity')""");

    // A multirange: its text. Its lower and upper are only the outer bounds, so {(,-Infinity],[1,2)}
    // would pass the range check above. A finite float never prints these letters.
    table.HasCheckConstraint("CK_Reading_Bands_Finite",
        """"Bands"::text !~* '(nan|inf)'""");

    // An array: no element in common with the three values.
    table.HasCheckConstraint("CK_Reading_Weights_Finite",
        """NOT ("Weights" && '{NaN,Infinity,-Infinity}')""");
});
```

The same three expressions work for `float4range`, `float4multirange` and `real[]`. For a range,
multirange or array column, they reject `NaN`, `Infinity` and `-Infinity` and accept every finite
value, an unbounded side, the empty range and `NULL`. On a column that already holds such rows,
adding the constraint fails until you fix them.

## Store a YearMonthRange

The NodaTime package stores `YearMonthRange` as a **month-aligned `daterange`**. For example,
`[2024-01, 2024-03]` becomes `[2024-01-01, 2024-04-01)`. You need no custom database type, and
every operator, bound accessor and aggregate runs as SQL and agrees with the in-memory results.
In a query, `UpperBound()` reads the first day of the end month, which is how a `YearMonth` you pass
in is sent. So `r.BillingPeriod.UpperBound() == month` and `r.BillingPeriod.Clamp(month)` compare
with a month in a filter as they do in memory. The last month, 9999-12, is stored as `infinity` and
reads as 9999-12-01 too.

Reading checks month alignment. A `daterange` that covers part of a month fails loudly, instead of
silently shifting the boundaries.

There is one restriction. Months are coarser than the `date` type underneath, so the
`CreateFinite`/`CreateUnbounded*` factories can't build a range *in SQL from column values*.
Constant and parameter ranges work as usual. A factory call that depends on a column fails
translation with a clear error. In practice that only matters when a query builds the range *from
a column*:

```csharp
// Factories over constants and locals never reach the translator — EF evaluates
// them client-side and the result renders as a month-aligned daterange literal:
// r."BillingPeriod" && '[2024-01-01,2024-06-30]'::daterange
var from = new YearMonth(2024, 1); var to = new YearMonth(2024, 6);
reservations.Where(r => r.BillingPeriod.Overlaps(YearMonthRange.CreateFinite(from, to)));

// Building the range from a column would need month arithmetic in SQL — a closed
// upper bound must expand to first-of-next-month, which the element-wise bound
// conversion cannot express. Fails with the standard EF translation error:
reservations.Where(r => YearMonthRange.CreateUnboundedEnd(r.Day.ToYearMonth())
                                      .Contains(month));  // ⛔ InvalidOperationException
```

To build a range from a column, use a `LocalDateRange` built from the date column instead. Building
a `daterange` in SQL is fully supported there.

## Use a compiled model

A compiled model works with every range, range set and value set type, as a column or inside a JSON
column:

```bash
dotnet ef dbcontext optimize
```

The Native AOT form doesn't work yet. `dotnet ef dbcontext optimize --nativeaot`, and
`--precompile-queries`, which needs it, fail before they write any code when the model has one of
these types:

```
System.InvalidOperationException: The type mapping used is incompatible with a compiled model.
The mapping type must have a 'public static readonly ValueRangeTypeMapping<DateRange, DateOnly> ValueRangeTypeMapping<DateRange, DateOnly>.Default' property.
```

Good to know:

- **The standard compiled model resolves the mappings at run time.** It names your property types
  and asks the package for their mappings when the context starts, as the model EF Core builds does.
- **The EF Core packages don't claim Native AOT support.** The core and NodaTime packages do
  ([Native AOT](serialization.md#native-aot)); #547 tracks the Native AOT compiled model.

## What runs where

Most of the API runs as SQL and gives the same answers in the database as in memory. That is the
point of the library, and the [live-PostgreSQL suite](../README.md#verified-against-postgresql)
checks it. The rest runs in memory. For some of it, composed SQL or a subquery could give the same
answers, and the table says what it would take; `Gap` and `Gaps` show that a missing operator alone
doesn't stop a translation. For the rest, SQL would answer differently from memory in cases the
library can't rule out. These two tables are the whole picture.

**Runs as SQL.** You can use these in `Where`, `OrderBy` and `Select`, on columns and on
parameters. On text, `Union`, `Add`, `Intersect` and `Except` compose only where order and repeats
don't count; see [Combine sets with `Union`](#combine-sets-with-union).

`ExecuteUpdate` and `ExecuteDelete` check and build these as a query does, also when the `Where`
filters a joined table or subquery. Given a float operand, a set operation, a range set's `Count`,
a list of ranges or a string compared under a collation, they change the rows that the same query
selects, or fail as it does.

| Surface | Operations | PostgreSQL |
|---|---|---|
| Ranges | `Contains`, `IsContainedBy`, `Overlaps`, `IsAdjacentTo` | `@>`, `<@`, `&&`, `-\|-` |
| | `IsStrictlyLeftOf`/`RightOf`, `DoesNotExtendLeftOf`/`RightOf` | `<<`, `>>`, `&<`, `&>` |
| | `CompareTo` against 0, `OrderBy` | `<`, `<=`, `>`, `>=`, `=`, `ORDER BY` |
| | `Intersect`, `Union`, `Except`, `Merge` | `*`, `+`, `-`, `range_merge` |
| | `Gap` | `range_merge` over the multirange difference of the hull and both ranges |
| | `IsEmpty`, `IsUnboundedStart`/`End`, `IsInfinity`, `IsFinite` | `isempty`, `lower_inf`, `upper_inf`, and combinations |
| | `LowerBound`/`UpperBound`, `LowerBoundInclusive`/`UpperBoundInclusive` | `lower`, `upper`, `lower_inc`, `upper_inc` |
| | `Length` on `Int32Range` and `Int64Range` | `upper(x) - lower(x)` after a widening cast, and 0 for the empty range |
| | `Clamp(value)` | `LEAST(GREATEST(value, lower(x)), upper(x))`, one step back from a discrete type's exclusive upper bound, and NULL for the empty range |
| | `CreateFinite`/`CreateUnboundedStart`/`CreateUnboundedEnd` | range constructor functions |
| | `DateRange.Month`, `Quarter`, `Year` and `IsoWeek` with an argument read from a column | `daterange(first, last, '[]')`, the days from `date_trunc` or `make_date`, and an error where memory throws |
| | `RangeAgg`, `RangeIntersectAgg`, over ranges or sets | `range_agg`, `range_intersect_agg` |
| `RangeSet` | the same operations over multirange columns, plus `Complement` and `IsContainedBy` | the multirange forms, and `'{(,)}' - x` |
| | `Gaps()`, `Gaps(window)` | `multirange(range_merge(x)) - x`, `multirange(window) - x` |
| | `Count` | `(SELECT count(*) FROM unnest(x))`, and NULL for a NULL multirange |
| Value sets | `Contains`, `Overlaps`, `IsSubsetOf`, `IsSupersetOf`, and the proper variants | `@>`, `&&`, `<@` |
| | `Count`, `IsEmpty` | `cardinality` |
| | `Union`, `Add`, `Intersect`, `Except`, except on text | `ARRAY(SELECT DISTINCT ON … FROM unnest(…) WITH ORDINALITY …)`, deduplicated and sorted; `array_cat` or a plain filter where order and duplicates can't change the answer |
| | `Union`, `Add`, `Intersect` and `Except` on text | `array_cat` or a filter of the first set, left unsorted; under `Count`, `count(DISTINCT …)`, and under `==` and `!=`, `@>` both ways |
| | `Remove` | `array_remove` |
| Both families | `==`/`!=` and `Equals` on a column | `=`, `<>` |

**Runs in memory only.** These compute the right answer in memory. In a predicate they fail
translation, and in the final projection EF runs them in memory instead:

| Operation | Why it runs in memory |
|---|---|
| `Length` on the other range types | Not translated. A temporal range open to `infinity` differs: PostgreSQL fails (`cannot subtract infinite dates`) where memory returns a finite length. On `Int32Range` and `Int64Range` it runs as SQL. |
| `Values()` and `Values(step)` on a discrete range, `Split` on any range | Not translated. Each returns a sequence, which in SQL would be `generate_series` wrapped in `ARRAY(SELECT …)`. A long range produces one element per step. |
| `ToRangeSet()` / `ToInt32Set()` and the other bridge conversions | Not translated. An array becomes a multirange through `range_agg` over one-element ranges, which needs care at the element type's extremes: `[2147483647,2147483647]` can't be built as an `int4range`. A multirange becomes an array only by enumerating it, as `Values` does. |
| `Shift`, `Expand` on any range | Not translated. Rebuilding the range from `lower(x) + d` differs from memory unless each case is handled: the empty range becomes `(,)`, `time` wraps at midnight where `TimeRange` throws, and a bound moved past the last date .NET holds throws in memory where PostgreSQL returns a later date. A bound at `infinity` stays there in both. |
| `LocalDateRange.Month`, `Quarter`, `Year` and `IsoWeek`, and `YearMonthRange.Quarter` and `Year`, with an argument read from a column | Not translated. PostgreSQL has no dates before 4714-11-24 BC, so the month and the year that hold its first day have no start, and the database would fail where memory returns a range. That holds with Npgsql's infinity conversions on or off. Built from values your code passes in, the range is computed in memory and sent as one constant, so comparing a column against a month runs as SQL. On `DateRange` these run as SQL. |
| `Clamp(value)` on a `DateTimeRange`, with a `DateTime` stored as `timestamp with time zone` | Not translated. Npgsql stores a `DateTime` property as `timestamp with time zone` unless you map it otherwise, and a `DateTimeRange` as a `tsrange`. `GREATEST` and `LEAST` would compare the two through the session's time zone, while memory compares the clock times. Map the property with `HasColumnType("timestamp without time zone")` and `Clamp` runs as SQL. |
| The value set indexer, `set[0]` | Subscripting reads the stored array, which is canonical only for rows this library wrote ([Rows written by other tools](#rows-written-by-other-tools)). PostgreSQL arrays also start at 1, and an index past the end is `NULL` where memory throws. |
| `Values` on a value set | It is the loaded array itself. In a query, use the set's own members, such as `Contains` and `Count`. |
| The indexer on a `RangeSet`, `set[0]` | Not translated. It would read the ranges `unnest(x)` returns, but an index past the end is `NULL` there, where memory throws. |
| `Compare` on `RangeLowerBoundComparer`, `RangeSet.LowerBoundComparer`, any other `IComparer` of ranges or sets, and any other `Compare(x, y)` over them | EF Core reads every `Compare(x, y)` as the natural order of `x` and `y`, whatever the comparer. In SQL the lower-bound comparer would compare in the range order. What counts is what you compare, not the type the comparer is declared over: an `IComparer<IRange<T>>`, a non-generic `IComparer` and a comparer of value sets run in memory too. So do a `Compare` method on a class that isn't a comparer and a static `Compare`. The query runs the method you called, so a class whose public `Compare` differs from its `IComparer<T>.Compare` gets the public one, as in memory. For the range order in SQL, call `x.CompareTo(y)`. |
| `From` and `Parse` on any range or set | They build a value in .NET. Given values your code passes in, EF Core runs them before the query and sends the result as a parameter. |
| `ToInstantRange`, `ToInterval`, `ToLocalDateRange`, `ToDateInterval` and `ToYearMonthRange` (NodaTime package) | They convert in .NET: between NodaTime's `Interval` or `DateInterval` and a range type, or between `LocalDateRange` and `YearMonthRange`. |

Good to know:

- **A value you compare with a range or set can come from a column with a value converter, if the
  converter keeps the value.** `HasConversion<string>()`, `HasConversion<decimal>()` and EF Core's other
  conversions between numbers, text and `Guid` keep it. So does a converter of your own when PostgreSQL
  reads the stored value as the converter does, such as `v => v.ToUniversalTime()` or an ID type's
  `v => v.Value`. A `DateOnly` may be stored as a `DateTime` at midnight in a `date` or
  `timestamp without time zone` column, and a `DateTimeOffset` as a UTC `DateTime` in a
  `timestamp with time zone` column. The database only sees what the column stores.
  A `DateRange` asks a `date` column only: a `DateOnly` kept as text (`HasConversion<string>()` or
  `yyyy-MM-dd` of your own) or in a `timestamp without time zone` column works with a `DateSet`, and a
  range fails with `42883` (`operator does not exist: daterange @> text`).
  So when money is kept in cents, `r.Price.Contains(r.Amount)` would compare 125 with `[1,2)`, and the
  query throws (`InvalidOperationException`) before any SQL is sent. The message names the column. That
  holds for ranges, range sets and value sets, in a filter, a `Select`, `ExecuteUpdate` and
  `ExecuteDelete`, and for a year you read from a column, also where the column is part of an expression
  such as `r.Base + r.Amount`.
- **The plugin recognizes your own converter by writing and reading a few sample values through it.** One
  that changes only rare values isn't noticed, and neither is one that stores another value for `null`
  alone. One that rejects every sample is refused, unless it makes a type of your own and stores the type
  the set stores. Two more values aren't checked: a type of your own that you cast to a number, as in
  `(int)r.OrderId` or `(decimal)r.Total`, and what you pass to a database function you mapped with
  `HasDbFunction`. Both use the stored value, so a `Total` kept in cents is compared in cents.
- **The database computes with what the column stores.** A number stored as text is ordered as text, so
  `Math.Max(r.A, r.B)` or a subquery's `Max` picks `9` over `10`. A `decimal` stored as a whole number is
  added and divided as one, so `r.Total + 1.5m` loses the half. That holds for `HasConversion<string>()`
  and `HasConversion<long>()` too. `ToString()` of a value that your converter stores as another text,
  such as a `Guid` without hyphens or a number padded with zeros, throws.
- **A `double` or `float` you cast to `decimal` has the value your .NET gives it.** That holds in a query,
  `ExecuteUpdate` or `ExecuteDelete` that asks a decimal or float range or set. .NET 10 keeps 15 digits of a
  `double` and seven of a `float`. On .NET 11, `(decimal)0.1` is `0.1000000000000000055511151231`, so
  `r.Prices.Contains((decimal)r.Weight)` finds the rows that memory finds. Where the cast gives another
  number than PostgreSQL's, sums, products, quotients and `Math.Round` over it are rounded as `decimal` rounds them.
- **`Math.Acos` and its kind can differ from memory in the last digits.** PostgreSQL and .NET each compute them with
  the math library of the machine they run on. On .NET 11, if you select `(decimal)Math.Acos(r.X)`, you get every
  digit, and you see the difference. This goes for `Acos`, `Asin`, `Atan`, `Atan2`, `Cos`, `Exp`, `Log`, `Log10`,
  `Pow`, `Sin` and `Tan`.
  `Sqrt`, `Abs`, `Floor`, `Ceiling`, `Truncate`, `Round`, `Min` and `Max` of a `double` give the same on both sides.
  Round the result before you compare it, as in `Math.Round((decimal)Math.Acos(r.X), 10)`.
- **A column that stores a `decimal` as a `double` or `float` has that value where it meets a set or a `numeric`.**
  Take `Amount` with `HasConversion<float>()`. `r.Set.Contains(r.Amount)`, `r.Amount == r.Price` and
  `r.Maybe ?? r.Price` use the value your .NET gives it. On .NET 10 a column stored as a `double` is compared
  in `double precision`. A decimal range asked about either column fails (`42883`).
- **A calculation with such a column doesn't.** `r.Amount + 0.5m` and `Math.Round(r.Amount)` run in
  `double precision`, and a set gets the result with 15 digits. So on .NET 11 `r.Set.Contains(r.Amount + 0.5m)`
  can miss an element. The database also compares the stored `double` with a constant or a parameter, so
  `r.Amount == 0.1m` finds a stored `0.1`. Store a `decimal` as `numeric` if you compare it or calculate with it.
- **Some casts keep PostgreSQL's digits:** one over a database function you mapped or
  `EF.Functions.Random()`, which would be called several times, one over a function this package doesn't know,
  such as `similarity()`, and one over a window function.
- **A query with a condition that can fail keeps PostgreSQL's digits.** Take
  `r.Prices.Contains((decimal)r.Weight) && r.Total / r.Count > 1m`. The division fails for a `Count` of zero, and
  the range excludes those rows. PostgreSQL runs the cheaper condition first, and the exact conversion costs more
  than the division. So such a query is sent as before, and it can miss a value that sits exactly on a bound. What
  counts is a filter, a join, a sorting or grouping key, and a subquery in one of them.
- **These can't fail:** a comparison of numbers, text, `bool`, `Guid`, dates or times; `&&`, `||`, `?:`, `??` and tests for
  `null`; `+`, `-` and `*` with `decimal`; a `decimal` or an integer divided by a constant other than zero, as in
  `r.Total / 3m`; `Math.Round` to a constant number of digits, `Floor`, `Ceiling`, `Truncate`, `Abs`, `Max` and `Min`; a question you ask a
  range or set and its bounds; the `Count` of a value set; `Sum` and `Average` of a `decimal`, `Max`, `Min` and
  `Count`; and `StartsWith`, `EndsWith` and `Contains` with a constant text.
- **Everything else counts as something that can fail:** a division by a column or a parameter, a calculation with
  `double`, `float`, `int` or `long` or with a `decimal` stored as a `double`, `Math.Sqrt` and most other functions of
  `Math`, a cast to `int`, a text converted to a number, a database function of your own, a comparison of `TimeSpan`
  or `byte[]`, `UpperBound()` of an integer range, the `Count` of a range set, and in a JSON document a `decimal` with
  a precision or a range.
- **Calculate after the cast, not inside it.** `r.Prices.Contains((decimal)(r.Weight * 1.1))` keeps PostgreSQL's digits,
  because the product of two `double` values can overflow. `r.Prices.Contains((decimal)r.Weight * 1.1m)` uses every
  digit, because `decimal` arithmetic can't fail in the database. The two are not the same number: the first is rounded
  as a `double`, the second as a `decimal`.
- **A division you select counts beside a `Take`.** PostgreSQL may compute it for rows that it drops later. So
  `….Take(10).Select(r => r.Total / r.Count)` keeps PostgreSQL's digits. The same goes for `Skip` and `First`, for a filter on
  groups, for an aggregate over a join, and for a subquery you select. Without these,
  `Where(r => r.Prices.Contains((decimal)r.Weight)).Select(r => r.Total / r.Count)` uses every digit, because the division only
  runs for the rows that are left.
- **A cast counts wherever you write it.** `Where(r => r.Total / r.Count > 1m).Select(r => (decimal)r.Weight)` keeps
  PostgreSQL's digits too: with the longer calculation in the `Select`, PostgreSQL can choose another plan for the filter. Only what
  `ExecuteUpdate` writes doesn't count.
- **An entity mapped with `ToView`, `ToSqlQuery` or `ToFunction` keeps PostgreSQL's digits, and so does `FromSql`.** The query
  behind it can fail, and nobody but the database knows what it holds.
- **If you map a view with `ToTable` and the view itself can fail, map it with `ToView` instead.** Say the view
  divides by a column. EF Core takes it for a table, so the query uses the exact value, and the division in the view
  can run before your filter excludes a zero. The query then throws. The same goes for a foreign table over such a
  view. Declare a virtual generated column with `HasComputedColumnSql(…, stored: false)`, for the same reason. For
  `ExecuteDelete` through such a view no mapping helps, because EF Core needs a table there.
- **EF Core handles two cases of a converted column itself, and uses the stored value there.** They are a
  comparison such as `r.Price.LowerBound() == r.Amount`, and a column that a `Concat` or `Union` of two
  queries builds from columns with different converters.
- **`Length` on `Int32Range` and `Int64Range` counts in the database as it does in memory.** `[1,10]`
  measures 10, the empty range 0, and a range unbounded on either side `null`. An `Int64Range` whose
  count is larger than `long.MaxValue` measures `null` too, so you can filter and sort by `Length`.
- **`Clamp` clamps in the database as it does in memory, on every range type.** A value inside the
  range comes back as it is, and one outside comes back as the bound it passes, even an exclusive
  one. The empty range gives `null`, and so does a `null` range or value.
- **A value you pass to `Clamp` comes back at the column's precision.** PostgreSQL keeps a
  microsecond, so `TimeOnly.MaxValue` comes back as `23:59:59.999999`, as any value sent to the
  database does. A bound at a date extreme, which the database holds as an infinity, clamps to the
  extreme as in memory.
- **A part of a date or time read from a bound gives memory's answer, at the extremes too.** Npgsql
  stores the first and last values of `DateOnly`, `DateTime`, `DateTimeOffset`, `LocalDate`,
  `LocalDateTime` and `Instant` as `-infinity` and `infinity`, and PostgreSQL reads no year or month
  from those. So the plugin answers a part such as `Year`, `Month`, `DayOfWeek` or `TimeOfDay`, and a
  step such as `AddDays`, when it is read from `LowerBound()`, `UpperBound()` or `Clamp` of a range or
  from a bound of a range set: `r.Stay.UpperBound()!.Value.Month` of a range ending on
  `DateOnly.MaxValue` is 12. You can project the bound first, combine it with a column in `??` or `?:`,
  or read it from a subquery, a `Distinct()` or a `Concat`, and the answer is the same. A plain date
  column is Npgsql's, and still reads nothing from an infinity.
- **A step past the first or last value gives that value.** `DateOnly.MaxValue.AddDays(1)` throws in
  memory. In the database it is `DateOnly.MaxValue`, and a later step goes on from there. That holds
  with `Npgsql.DisableDateTimeInfinityConversions` set too.
- **A step that lands on the last value is that value.** `UpperBound()!.Value.AddDays(1)` of a range
  ending on 9999-12-30 is `DateOnly.MaxValue`, which Npgsql stores as `infinity`, so it equals
  `DateOnly.MaxValue` as it does in memory. The same step from a plain date column gives the finite
  9999-12-31, which does not.
- **Some parts of a bound run in memory, as in 10.8.0.** In SQL, `ToUniversalTime()`, `ToLocalTime()` and
  `TimeZoneInfo.ConvertTime…` read the session's time zone, `ToString()` gives PostgreSQL's text and
  `LocalDate - LocalDate` is a `Period` in days. So a final `Select` computes these in memory where they
  read a step of a bound, `UpperBound()!.Value.Date.ToUniversalTime()`, and `ToString()` of a `DateTime`
  or `DateTimeOffset` bound too, also after `Distinct()`, `Concat`, `Take` or as the key of a `GroupBy`.
  It computes `TimeOfDay` of a `DateTime` bound and `At(time)` of a NodaTime date in memory as well.
  A filter, an ordering or a grouping by one runs the SQL a plain column runs. Of the bound itself,
  `ToUniversalTime()`, `LocalDateTime` and the others are Npgsql's SQL.
- **`UtcDateTime` of a `DateTimeOffsetRange` bound beside a `timestamp` column uses the session's time
  zone.** `UpperBound()!.Value.UtcDateTime > r.At`, and `ExecuteUpdate` of it into such a column, convert as
  PostgreSQL does.
- **A part of a bound takes longer on a scan.** Over 200,000 date ranges on PostgreSQL 16, with every
  bound finite:

  | Query | 10.8.0 | 10.9.0 |
  |---|---|---|
  | `UpperBound()!.Value.Month == 12` | 11 ms | 15 ms |
  | `UpperBound()!.Value.AddDays(7) > day` | 8 ms | 22 ms |
  | the last day of the bound's month, `d.AddDays(1 - d.Day).AddMonths(1).AddDays(-1)` | 23 ms | 29 ms |
  | the last day of its calendar page, a week further | 41 ms | 48 ms |

  A step computed from the value itself, such as `d.AddDays(1 - d.Day)`, reads it several times. Nest
  more than about four of them and the query runs as in 10.8.0: right, except for a bound at the first or
  last value.
- **`DateRange.Month`, `Quarter`, `Year` and `IsoWeek` over a column build the same range in the
  database as in memory.** `DateRange.Month(b.Day)` gives the month that holds each row's day, so
  you can filter, join and sort by it. The first period starts at `-infinity` and the last ends at
  `infinity`, as Npgsql writes `DateOnly.MinValue` and `MaxValue` (the days themselves with
  `Npgsql.DisableDateTimeInfinityConversions`), so they still equal a stored range.
- **An argument out of range fails in the database too.** A month outside 1 to 12, a year outside 1
  to 9999, a week its week-year doesn't have, and the ISO week that runs past 9999-12-31 throw
  `ArgumentOutOfRangeException` in memory. In a query, PostgreSQL raises an error
  (`PostgresException`). For a week, or a year other than 0, the message names the argument. For a
  month, a quarter or the year 0, it shows the date PostgreSQL was asked to build: `Quarter(2026, 5)`
  reports `2026-13-01`.
- **`Count` on a `RangeSet` counts the same ranges in the database as in memory.** PostgreSQL stores
  a multirange merged and sorted, as a `RangeSet` holds it, so you can filter and sort by how many
  separate ranges a row has. A `null` multirange gives `null`.
- **Near the element type's extremes, a multirange the database computes can count one range
  more.** `(,)` minus `[int.MinValue,0]` is `(,-2147483648),[1,)` in PostgreSQL, which counts 2. In
  memory it is `[1,)`, because no `int` lies below `int.MinValue`. A date at `DateOnly.MinValue` or
  `MaxValue` is adjacent to nothing in the database, so a union across it counts 2 there and 1 in
  memory. A stored multirange counts the same either way
  ([Domain width](architecture.md#domain-width-and-the-boundary)).
- **An in-memory operation inside a `Where` fails loudly.** EF throws rather than silently fetching
  the whole table, and that is the intended behaviour.
- **In the final `Select` it runs in memory.** EF Core evaluates the outermost projection on the
  rows it is already returning. A `Select` that a later `Where` or `OrderBy` reads from has to
  translate, so it fails there too. Each loaded row pays for the computation.
- **`ToString`, `GetHashCode` and `GetEnumerator` run in memory too.** They are for loaded values:
  the literal, hashing and `foreach`. The literal is formatted in .NET, so `ToString` gives the
  library's literal rather than PostgreSQL's text output.
- **`Count` over a text set operation counts its distinct elements.** `array_cat` repeats an element
  both sets hold, so the query counts with `count(DISTINCT …)` rather than `cardinality`. See
  [Combine sets with `Union`](#combine-sets-with-union).

### Known differences in 10.2.0

Two queries in 10.2.0 return something other than the same LINQ over the loaded rows, without an
error: a value set `Union` or `Remove` over NULL in a projection, and `RangeLowerBoundComparer` in a
query. 10.3.0 fixes both ([Changed answers in 10.3.0](migration.md#changed-answers-in-1030)).
