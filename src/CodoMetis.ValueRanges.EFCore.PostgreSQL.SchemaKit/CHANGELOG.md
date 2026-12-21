# Changelog — CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit

The changes that affect the SchemaKit package. The [root changelog](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/CHANGELOG.md)
covers all five packages, which share one version number and release together.

## [11.1.0]

No change in this package.

## [11.0.0] — 2026-12-21

Not published as 11.0.0: this package stays at 11.0.0-preview.6 until `CodoMetis.EFCore.SchemaKit.PostgreSQL` is stable, and ships with the first 11.x minor after that ([#541](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/541)).

## [11.0.0-preview.6] — 2026-12-20

No change in this package.

## [11.0.0-preview.5] — 2026-12-12

No change in this package.

## [11.0.0-preview.4] — 2026-12-09

### Changed

- Packaging: references `CodoMetis.EFCore.SchemaKit.PostgreSQL` 11.0.0-preview.5 exactly, the version it was compiled and tested against ([#671](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/671)).

## [11.0.0-preview.3] — 2026-11-30

The first release of this package. It ships as a preview while `CodoMetis.EFCore.SchemaKit.PostgreSQL` is one.

### Added

- EF Core: **`Overlaps`** on SchemaKit's `PgSchema<TEntity>`, `ExclusionDraft<TEntity>` and `ExclusionElements<TEntity>` takes every range and range set type of CodoMetis.ValueRanges and CodoMetis.ValueRanges.NodaTime, so `pg.Exclusion(pg.Equal(b => b.RoomId).Overlaps(b => b.Period))` compiles for a `DateRange` or a `LocalDateRange` and not for any other property ([Reject overlapping rows](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#reject-overlapping-rows-with-an-exclusion-constraint)).
- Packaging: references `CodoMetis.EFCore.SchemaKit.PostgreSQL` 11.0.0-preview.4 exactly, the version it was compiled and tested against ([#540](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/540), [#614](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/614)).
