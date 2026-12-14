# Changelog fragments

Each pull request writes its changelog lines here, in one file named after the issue it closes:
`changes/<issue>.md`, or `changes/<issue>-<slug>.md` when one issue needs two. It never edits the
`CHANGELOG.md` files itself. A fragment names no version, so two open pull requests never conflict
over it, and the same commit cherry-picks from `main` onto `release/10.x` as it is.

```markdown
---
section: Fixed
packages: core, efcore
---
- EF Core: what happens now, where it threw before ([Guide](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/efcore.md#…), [#123](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/123)).
```

- `section` is one of `Changed answers`, `Breaking`, `Added`, `Changed`, `Fixed`, or `Intro` for the
  one line above a version's subsections.
- `packages` names the packages whose changelogs get the lines, by their `package/*` label names:
  `core`, `nodatime`, `efcore`, `efcore-nodatime`, and `efcore-schemakit` for the SchemaKit
  satellite. The root `CHANGELOG.md` gets every fragment.
- A line worded differently for one changelog goes in a block that starts with `[root]` or
  `[<package>]`. The lines above the first block go to every changelog that has no block of its own.

  ```markdown
  ---
  section: Breaking
  packages: core, nodatime
  ---
  - Ranges: the line for the root changelog and the core package.

  [nodatime]
  - Ranges: the line for the NodaTime package.
  ```

- A `Changed answers` line links its issue and its entry in this line's migration guide,
  `https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#…`,
  never `blob/main/`: `main`'s guide describes 11.0.0 (#878). A fragment cherry-picked from `main`
  changes `blob/main/` to `blob/release/10.x/` in that link on the port, and nothing else. The
  release step pins every `blob/release/10.x/` link of the version to its tag, `blob/v10.8.0/`, so
  the release notes never move after the release; don't write the tag yourself.

  ```markdown
  ---
  section: Changed answers
  packages: efcore
  ---
  - EF Core: what it answers now, where it returned … before ([#123](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/123), [Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/release/10.x/docs/migration.md#changed-answers-in-1080)).
  ```

- `order: n` sorts the fragment as if it were issue `n`. Without it, the lines of a subsection go by
  area (`Ranges`, `Value sets`, `Literals`, `JSON`, `ASP.NET Core`, `EF Core`, `NodaTime`, `Docs`,
  `Packaging`), then by issue number.

Each line follows [CONTRIBUTING.md#changelog](../CONTRIBUTING.md#changelog), and
`ChangelogConventionTests` holds it to that with the fragments joined in. `dotnet run
tools/changelog.cs preview` prints the joined sections. At the release,
`dotnet run tools/changelog.cs release yyyy-mm-dd` joins every fragment into its version's section,
dates the headings, pins the links to this line's text to the version's tag and deletes the
fragments
([Releases on two lines](../CONTRIBUTING.md#releases-on-two-lines)).
