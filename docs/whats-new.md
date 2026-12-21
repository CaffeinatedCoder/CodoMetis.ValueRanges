# What's new in 11.0

ValueRanges 11.0 is the release for .NET 11, EF Core 11 and Npgsql 11. This page shows what you gain
over 10.x, with a short example for each. For the changes your code needs, follow
[Migration from v10.x](migration.md#migration-from-v10x).

The 10.x line stays on .NET 10 as the long-term support line, so you move when your project moves to
.NET 11. Both lines need PostgreSQL 16 or later.

## One range set type per range

```csharp
// 10.x
RangeSet<DateRange, DateOnly> closed = RangeSet<DateRange, DateOnly>.Empty;

// 11.0
DateRangeSet closed = DateRangeSet.Empty;

DateRangeSet holidays =
[
    DateRange.CreateFinite(new(2026, 12, 24), new(2026, 12, 26)),
    DateRange.CreateFinite(new(2026, 12, 31), new(2027, 1, 1)),
];

var december = DateRange.CreateFinite(new(2026, 12, 1), new(2026, 12, 31));
DateRangeSet open = holidays.Gaps(december);   // {[2026-12-01,2026-12-23],[2026-12-27,2026-12-30]}
```

Every range type has a range set type of its own: `Int32RangeSet`, `Int64RangeSet`,
`DecimalRangeSet`, `Float64RangeSet`, `Float32RangeSet`, `DateRangeSet`, `DateTimeRangeSet`,
`DateTimeOffsetRangeSet` and `TimeRangeSet`. The NodaTime package adds `LocalDateRangeSet`,
`LocalDateTimeRangeSet`, `InstantRangeSet` and `YearMonthRangeSet`. You no longer write the element
type, and `Union` and `Except` on two ranges return the right set type with no type argument.

The literal, the JSON and the PostgreSQL column types are the same as in 10.x. One search and replace
renames your code
([migration](migration.md#rename-rangesettrange-t-to-the-ranges-own-set-type)). For generic code over
any range set, see [Write code that works for any range set](ranges.md#write-code-that-works-for-any-range-set).

## The compiler checks your switch over a range

```csharp
string Describe(DateRange? period) => period switch
{
    null                       => "not set",
    DateRange.EmptyRange       => "empty",
    DateRange.Finite f         => $"{f.Start} to {f.End}",
    DateRange.UnboundedStart s => $"until {s.End}",
    DateRange.UnboundedEnd e   => $"from {e.Start}",
    DateRange.Infinity         => "always",
};
```

Every range type is a `closed` record, a C# 15 feature. The compiler knows the five kinds of range are
the only ones, so the five arms are a complete switch:

- **No discard arm.** You no longer write `_ => throw …` after the five kinds.
- **A missing kind is a warning that names it** (`CS8509`). In a project that treats warnings as
  errors, the build fails.
- **A `_` arm beside a `null` arm no longer compiles** (`CS8510`), because nothing is left for it.
  Remove it ([migration](migration.md#remove-the-last-arm-of-a-switch-that-also-handles-null)).

A `net11.0` project uses C# 15 unless you set `LangVersion` lower
([details](ranges.md#the-compiler-checks-that-your-switch-is-complete)).

## Build a range from two optional bounds

```csharp
DateOnly? from = new DateOnly(2026, 1, 1), until = new DateOnly(2026, 12, 31);

DateRange.CreateBetween(from, until);   // [2026-01-01,2026-12-31]
DateRange.CreateBetween(null, until);   // (,2026-12-31]
DateRange.CreateBetween(from, null);    // [2026-01-01,)
DateRange.CreateBetween(null, null);    // (,)
```

A filter form with an optional "from" and "until" maps to one call. A bound that is `null` is open.
With both bounds, `CreateBetween` is `CreateFinite` with the same defaults, so a period entered as a
first and a last day contains its last day. Every range type has it. In an EF Core query it runs in
memory only ([details](ranges.md#create-a-range)).

## String sets sort by Unicode code point, in memory and in SQL

```csharp
var tags = StringSet.From(["😀", "\uE000"]);
// 11.0: "\uE000" first, then "😀"
// 10.x: "😀" first
```

A `StringSet` sorts by Unicode code point, which is also the order of the strings' UTF-8 bytes. So
`Union`, `Add`, `Intersect` and `Except` on a string set now run in PostgreSQL and give the same
deduplicated, sorted set as memory, whatever the database's collation. A query can group by,
order by, compare or store the result, where 10.x threw
([details](efcore.md#combine-sets-with-union)).

The order changes only for a set that holds a character at or above U+10000, such as an emoji, beside
one from U+E000 to U+FFFF. A row 10.x stored with such a pair needs one `UPDATE`
([migration](migration.md#rewrite-stored-string-sets-that-are-in-the-old-order)).

## Ask range questions of a value set in SQL

```csharp
// Are all the blackout days inside the booked period?
bookings.Where(b => b.BlackoutDays.ToRangeSet().IsContainedBy(b.Period));
```

`ToRangeSet()` on an `Int32Set`, `Int64Set` or `DateSet` runs in the database, and so does it on
`LocalDateSet` and `YearMonthSet` in the NodaTime package. Each run of consecutive values becomes one
range, as in memory. So a set column can go under every range operator that runs as SQL
([details](efcore.md#ask-a-range-question-of-a-set-with-torangeset)).

In a final `Select` it runs as SQL too. A few results at the ends of an element type differ from
10.x, where it ran in memory
([migration](migration.md#check-a-final-select-of-torangeset-at-the-ends-of-a-domain)).

## Reject overlapping rows with SchemaKit

```csharp
modelBuilder.Entity<Booking>().DeclarePostgres(pg =>
[
    pg.Exclusion(
        pg.Equal(b => b.RoomId)       // same room …
          .Overlaps(b => b.Period),   // … must not overlap in time
        name: "ex_booking_room_period")
]);
```

A fifth package, `CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit`, adds `Overlaps` to the exclusion
constraints of `CodoMetis.EFCore.SchemaKit.PostgreSQL`, the EF Core 11 successor of
`EFCore.ComplexIndexes.PostgreSQL`. It compiles for every range and range set type, NodaTime's
included, and for no other property. Your migration then creates
`EXCLUDE USING gist ("RoomId" WITH =, "Period" WITH &&)`
([details](efcore.md#reject-overlapping-rows-with-an-exclusion-constraint)).

Both packages are previews on NuGet until SchemaKit's own 11.0.0, so the package names one SchemaKit
preview exactly. On PostgreSQL 18 you can also use Npgsql's own temporal keys,
`HasKey(…).WithoutOverlaps()`, over the same columns
([details](efcore.md#reject-overlapping-rows-with-npgsqls-temporal-keys-postgresql-18)).

## More set questions run in the database

```csharp
// Does every blackout day fall on a blocked day?
bookings.Where(b => b.BlockedDays.ToDateSet().IsSupersetOf(b.BlackoutDays));

// How many urgent tags does each booking have?
bookings.Select(b => b.Tags.Values.Count(t => t.StartsWith("urgent-")));
```

Two more things that ran in memory, or threw, in 10.x run as SQL in 11.0:

- **The other direction of `ToRangeSet()`.** `ToInt32Set()`, `ToInt64Set()` and `ToDateSet()`, and
  `ToLocalDateSet()` and `ToYearMonthSet()` in the NodaTime package, give every value a range set holds
  ([details](efcore.md#list-the-values-of-a-range-set-with-toint32set)).
- **`Any`, `All` and `Count` in a final `Select`**, over a value set's `Values`, a range set, or a
  range's `Values()` and `Split(step)`. With a lambda that can't run as SQL, the query now throws
  `InvalidOperationException`
  ([migration](migration.md#check-questions-about-a-sets-elements-in-a-final-select)).

## Before you upgrade

Some queries return different rows on 11.0, and the compiler can't show you where. Most of them
concern `null`: a predicate over a `null` range or a NULL column is `false` now, in memory and in
SQL, as EF Core treats `string` and `string[]`.
[Migration from v10.x](migration.md#migration-from-v10x) lists each one with its fix.

Good to know:

- **Coming from 10.8.0, check value converters.** A range or set query over a column whose value
  converter of your own stores another type throws `InvalidOperationException` on 11.0. That
  includes converters that keep the value, such as a `Guid` stored as text, which 10.8.0 queries
  ([migration](migration.md#check-value-converters-on-columns-you-compare-with-a-range-or-set),
  [#1073](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1073)).
- **`EFCore.ComplexIndexes.PostgreSQL` 5.x stays on EF Core 10.** You can't install it beside the 11
  packages. Use the SchemaKit package above, or stay on 10.x.
- **Every change is in the [changelog](../CHANGELOG.md)**, under 11.0.0 and its six previews.
