---
name: audit-2026-11-29-11-0-0-preview-2-roundtrip
description: 11.0.0-preview.2 round-trip lens - 10.4.0 dump read by HEAD clean; JSON-column string set in old order == false in DB though guide says "needs no update"
metadata:
  type: project
---

Pre-tag sweep, round-trip lens, 577b85e (2026-11-29), 15-minute box.

- Reported (Confirmed): `docs/migration.md#rewrite-stored-string-sets-that-are-in-the-old-order` says a string set in a JSON column "needs no update", but `r.Doc.Tags == set` in SQL compares the stored literal order, so a 10.x-written document answers 0 rows. Column `text[]` path: Contains/Count/IsSubsetOf/Union answer right; guide's UPDATE fixes `==`.
- Clean: 10.4.0 literals + STJ JSON of every value set family and every range set type (13) read by HEAD Parse/JSON/TypeConverter, equal, same text except string order; StringSet re-sorted, Contains/Add/Remove/IsSubsetOf right.
- Round 2 clean: 10.4.0 (net10) and 11.0.0-preview.1 (net11) snapshots -> HEAD: guide regex, build, AfterUpgrade and third migration both empty, 10.4.0 Initial applies on PG16 and a row round-trips. Snapshots/designers record provider types (`NpgsqlRange<DateOnly>[]`), never `RangeSet<…>`, so the guide's "designer files and snapshot need the rename" is moot (regex matches nothing there). StringSet<TElement> old-order column: same answers as StringSet; saving another property does not rewrite the set column.
- Migration recipe: console app outside repo, DesignTimeServicesBuilder(asm, asm, OperationReporter(null), []).Build(ctx) -> IMigrationsScaffolder.ScaffoldMigration + Save; HEAD side = ProjectReference to scratch src + EF Design 11.0.0. ~1 min each. Throwaway PG: `docker run -d --rm -p 127.0.0.1::5432 postgres:16-alpine`.

Recipes: dump console on net10.0 with 10.4.0 packages outside repo (~30 s); reader console net11.0 with ProjectReference to scratch src; raw SQL in ExecuteSqlRawAsync needs `{{`/`}}` for jsonb paths. `timeout` is not installed in this shell.
