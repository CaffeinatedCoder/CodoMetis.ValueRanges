# CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit

This package lets you write an exclusion constraint over a range column with a typed `Overlaps`.
The constraint itself comes from
[CodoMetis.EFCore.SchemaKit.PostgreSQL](https://www.nuget.org/packages/CodoMetis.EFCore.SchemaKit.PostgreSQL),
and the columns from the
[CodoMetis.ValueRanges EF Core package](https://www.nuget.org/packages/CodoMetis.ValueRanges.EFCore.PostgreSQL).
SchemaKit's own `Overlaps` takes Npgsql's `NpgsqlRange<T>` only. This package adds one for every
range and range set type of CodoMetis.ValueRanges and CodoMetis.ValueRanges.NodaTime.

```sh
dotnet add package CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit
```

Turn on both packages inside `UseNpgsql`:

```csharp
options.UseNpgsql(connectionString, npgsql =>
{
    npgsql.UseValueRanges();   // or UseValueRangesNodaTime()
    npgsql.UseSchemaKit();
});
```

Then declare the constraint on the entity:

```csharp
using CodoMetis.EFCore.SchemaKit.PostgreSQL;

modelBuilder.Entity<Booking>().DeclarePostgres(pg =>
[
    pg.Exclusion(
        pg.Equal(b => b.RoomId)       // same room …
          .Overlaps(b => b.Period),   // … must not overlap in time
        name: "ex_booking_room_period")
]);
```

The migration creates this:

```sql
ALTER TABLE "Bookings" ADD CONSTRAINT ex_booking_room_period
  EXCLUDE USING gist ("RoomId" WITH =, "Period" WITH &&);
```

A second booking for the same room whose `Period` overlaps an existing one is rejected with
`23P01` (`exclusion_violation`). Adjacent periods are accepted.

## What `Overlaps` takes

`Overlaps` compiles for a property of any of these types, or of their range set types
(`DateRangeSet`, `LocalDateRangeSet` and so on, stored as multiranges):

| Package                      | Range types                                                                                                             |
|------------------------------|-------------------------------------------------------------------------------------------------------------------------|
| CodoMetis.ValueRanges        | `Int32Range`, `Int64Range`, `DecimalRange`, `DateRange`, `DateTimeRange`, `DateTimeOffsetRange`, `TimeRange`, `Float64Range`, `Float32Range` |
| CodoMetis.ValueRanges.NodaTime | `LocalDateRange`, `LocalDateTimeRange`, `InstantRange`, `YearMonthRange`                                              |

Any other property doesn't compile. That is the difference from
`WithUncheckedOperator(b => b.Period, "&&")`, which takes any type and leaves the check to
PostgreSQL when the migration runs.

You can write it in three places:

- **After `Equal`:** `pg.Equal(b => b.RoomId).Overlaps(b => b.Period)` rejects an overlap in the same room.
- **First:** `pg.Overlaps(b => b.Period)` rejects every overlap, whatever the other columns hold.
- **After another element:** `….Overlaps(b => b.Period).Overlaps(b => b.Hours)` rejects a row that
  overlaps in both.

## Good to know

- **The package writes no SQL.** Each `Overlaps` is SchemaKit's `WithUncheckedOperator(…, "&&")`
  with the type checked, so SchemaKit renders and creates the constraint.
- **A lambda SchemaKit can't write as SQL is a build error.** `Overlaps(b => b.Period.Intersect(b.Blocked))`
  fails the build on that line with `SK2005`. Give `Overlaps` a property, or write the expression in
  SQL with SchemaKit's `Sql.Raw<DateRange>("…")`.
- **It pins one SchemaKit preview.** SchemaKit's previews change API and stored form between them,
  so this package names the version it was tested with exactly. Install that one.
- **It brings CodoMetis.ValueRanges.NodaTime with it,** because the NodaTime range types are in the
  overload list.
- **A custom range type needs its type created.** A `TimeRange`, `Float64Range` or `Float32Range`
  column needs `HasPostgresRange` and `EnableUnmappedTypes`, as in the
  [EF Core guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md).
