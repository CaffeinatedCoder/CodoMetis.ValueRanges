# Oracles

How bug-finding in this repository works as a system rather than as one sweep per bug: a catalogue of
what the documents promise, an enumeration of what the API offers, oracle tests that check the library
against an independent answer over generated cases, seeds that prove each oracle can fail, a registry
for the disagreements that are found but not yet fixed, and an enumeration of what PostgreSQL offers
with what the library does about each row. Everything lives under
`test/oracles/`; the convention tests in `test/CodoMetis.ValueRanges.Conventions.Tests/Oracle*.cs` hold
it consistent, and `dotnet run tools/oracles.cs` proves the seeds locally.

## Why

Every high-yield check in this repository was written *after* a bug of its kind had shipped. The
shape matrix against PostgreSQL came after `IsAdjacentTo` (6.2.1); the small-model oracle after
`IsStrictlyLeftOf` and `Except` (7.0.0); the multirange oracle after `RangeSet.Except` (8.0.0); the
literal-culture and temporal-strictness sweeps after `de-DE` turned `[1.5,2)` into `[1,52)` and
`th-TH` read a date as the year 1483 (9.0.0). Each sweep found more than the bug it was written for,
which is the point of an oracle: one test, a whole class of divergence. But which sweep to write next
was decided by which bug had just been reported, and nothing said which promises had no sweep at all.

The machinery here turns that around. The claims the documents make are listed, each with the test
that holds it or an empty slot. The public members are listed by reflection, each named by a claim or
waived with a reason. The empty slots and the unwaived members are the worklist. An oracle only counts
once a seed shows it failing. A disagreement an oracle finds is registered against an issue, so the
suite stays green without hiding it, and the entry is forced out when the fix lands.

This is the same approach as the `prober` tooling in the sibling repository CodoMetis.TypeKit, kept to
the parts that pay for themselves here: no covering arrays, no ledger, no replay footprints, no agent.
Claims are extracted by a person (or a model) once per document version and held by a test; the
sweeps themselves are ordinary MSTest classes.

## The seven files

### `claims/` — what the documents promise

One file per document, `claims/<document>.json`: the document's repository path without `.md`, with
`/` as `-`, so `docs/efcore.md`'s claims are in `claims/docs-efcore.json` and the NodaTime README's
in `claims/src-CodoMetis.ValueRanges.NodaTime-README.json`. Each file holds that document's claims,
sorted by id. Two pull requests that add promises to different documents touch different files, so
neither has to be merged by hand (#525).

An id is a letter, two digits and a slug, unique across every file. The letter and the number mean
nothing: `E46` is taken in `docs/ranges.md` and in `docs/efcore.md`, because two branches picked it
on the same day. Pick the next number free in the document's file, and only the whole id has to be
unique, which `OracleCatalogueTests` holds.

One entry per sentence a consumer-facing document states about behaviour, in a form a test can decide:

```json
{
  "id": "R03-discrete-canonical",
  "source": "docs/ranges.md#creating-ranges",
  "quote": "Discrete ranges canonicalize to closed `[lower, upper]` at construction",
  "claim": "for a discrete element type, any bound form passed to CreateFinite yields the closed canonical form",
  "oracle": "metamorphic",
  "surfaces": ["IRangeFactory.CreateFinite", "*Range.CreateFinite"],
  "heldBy": ["SmallModelOracleTests", "DomainParityOracleTests"]
}
```

- `source` is `file#heading-slug`; the heading must exist.
- `quote` is verbatim (whitespace collapsed), and `OracleCatalogueTests` fails when the document no
  longer contains it. A reworded promise therefore stales its claim loudly, which is what makes the
  catalogue follow the documents instead of drifting from them.
- `oracle` names the kind: **claim** (the document states the result and a test asserts it),
  **differential** (two ways to the same result must agree: memory and PostgreSQL, two entry points, two
  declared types), **metamorphic** (a relation that holds for any input: round trip, idempotence, equal
  inputs give equal outputs and hash codes), **exception** (a documented rejection, or the absence of
  an undocumented one), **silent-default** (a value that should have been produced or rejected comes
  back as `default`, `null`, empty, or a success that did nothing).
- `surfaces` are the public members a probe of the claim calls, as `TypeName.Member` keys with `*` as a
  wildcard (`*Range.Parse`, `Int32Range+Finite.Start`, `*RangeSet*.Union` for the thirteen set types and the set interfaces). Each must match a real member.
- `heldBy` names the test classes that assert the claim. **Empty is allowed and is the worklist.**
  A holder must be a class its project compiles: a file the project takes out with `<Compile Remove>`
  (under its target framework) holds nothing on that line. When a holder is compiled out on one line
  only, keep it in `heldBy` and record it in **`compiled-out.json`** (class, project, the issue that
  compiles it back, why). `tools/oracles.cs status` then lists the claims it held alone as unheld, and
  `seeds` skips its seeds. A record whose class is compiled again fails as stale. From #321
  to #333, `ComplexIndexesCrossTests` was the one record on the 11 line; the file holds none now.

The claim sources, in order of authority: `README.md`, `docs/ranges.md`, `docs/value-sets.md`,
`docs/serialization.md`, `docs/efcore.md`, `docs/getting-started.md`, `docs/walkthrough.md`, then the
package READMEs for anything not already claimed. Every one of the seven must carry at least one claim. `architecture.md`,
`testing.md`, `why.md`, `migration.md` and the changelog explain and record; they are not promises.

### The API surface — what the library offers

`ApiSurface` (conventions project) enumerates every public member declared on a public type of the
four shipping assemblies, one key per member, overloads collapsed. `OracleSurfaceCoverageTests`
requires every key to be matched by some claim's `surfaces` or by an entry in
**`surface-waivers.json`** (`{ "pattern": "reason" }`). A new public member therefore cannot be
merged without a decision: which claim covers it, or why none needs to. A waiver whose members have
all since been claimed fails as stale, so the waiver list shrinks as the catalogue grows.

Waive plumbing, never behaviour: a converter's `CanConvert`, the EF plugin members EF Core calls, a
record's compiler-generated operators that an equality claim already reaches through the union.

### `oracles.json` — the sweeps

The registry of test classes that are oracles: checks against an independent answer over generated
cases, not worked examples. Per entry the class, its project, the oracle kind and what it checks
against. A class named like an oracle (`*OracleTests`, `*ParityTests`) that holds a claim must be
registered, so that the seed rule reaches it.

### `seeds/*.patch` — proof that each oracle can fail

A test that passes with and without a defect is not a guard. The repository's rule has always been to
prove a guard by reverting its fix ([verify-the-guard](../.claude/skills/verify-the-guard/SKILL.md));
a seed is that revert kept as a file, so it is checked every time instead of once.

```
Seed: IsStrictlyLeftOf decides by the receiver's shape: an UnboundedStart receiver answers false
Oracles: SmallModelOracleTests, DomainParityOracleTests, ShapeMatrixParityTests
Fails: every pair with an UnboundedStart receiver strictly left of its operand
History: shipped in 6.x, fixed in 7.0.0

diff --git a/src/CodoMetis.ValueRanges/RangeExtensions.cs b/src/CodoMetis.ValueRanges/RangeExtensions.cs
…
```

- A seed changes `src/` only and names every oracle it was shown to fail. One defect may seed several
  oracles; every registered oracle must be named by at least one seed.
- `OracleSeedTests` holds in CI without building: every oracle has a seed, every seed names a
  registered oracle and a defect, touches only `src/`, and still applies to the current tree. A
  refactor that strands a seed fails CI instead of leaving the oracle unproven.
- `dotnet run tools/oracles.cs seeds [filter]` proves locally that each seed is still **caught**: a
  scratch copy of the working tree, the patch applied, each named oracle built and run in its project,
  one `CAUGHT` / `MISSED` / `ERROR` line per (seed, oracle), exit code 1 unless everything is caught.
  Oracles that need Docker run against a container like the integration suite does. It is not part of
  CI — a build and a run per seed — and it is run before a release.
- An oracle catches a seed when one of its tests fails with a row that is not a known candidate. The
  rule is per row (`test/oracles/SeedVerdict.cs`, compiled into the tool and held by
  `SeedVerdictTests`): until 10.0.0 one `[known candidate:` anywhere in a message discarded the whole
  test, so a seed that broke a row beside a known one read as missed (#55).
- A seed can still apply and plant nothing, once the code it changes no longer decides the answer.
  `OracleSeedTests` cannot see that; only the run can. In 10.0.0 `parser-reads-the-current-culture`
  handed the current culture to element parsers that had stopped reading any culture, and was
  re-planted where one still does.

### `candidates.json` — disagreements found but not fixed

```json
{ "oracle": "DomainParityOracleTests", "row": "TimeRange [09:00,10:00) IsAdjacentTo TimeRange", "family": "midnight wrap", "issue": "#<n>" }
```

A sweep hands its failure lines to `Candidates.Verdict` (`test/oracles/Candidates.cs`, linked into
every project that holds an oracle) instead of asserting them away. The rule has three outcomes for a
line that matches a candidate's `row` text:

- the candidate's `issue` is **filed**: the line is reported as `SKIPPED [known candidate: family,
  issue]` on the test output and does not fail;
- the `issue` is **empty**: the line fails, labelled `[known candidate: family]`, so nothing is
  quarantined before it is filed;
- **no line matches** the candidate any more: the test fails with `candidate fixed: remove the entry`,
  so the fix's PR removes it and the registry cannot outlive the defect.

The `row` is the stable prefix of the sweep's own failure line — the operands and the operation, not
the actual value, which changes with the fix. An optional `method` scopes the row to one test method
of the class; use it when a class has several sweeps with disjoint rows, since "candidate fixed" is
otherwise judged over every row of the class.

### `postgres-surface.json` — what PostgreSQL offers

The two catalogues above hold the library to its documents and the documents to the library. Neither
says which of **PostgreSQL's own** range, multirange and array operators and functions the library
mirrors, which it translates, and which it leaves out on purpose. That list was enumerated by hand on
2026-10-17 and found seven gaps (#92–#98); this file keeps it as data so it cannot drift. One entry
per `pg_operator` / `pg_proc` row over `anyrange`, `anymultirange`, `anyarray` and
`anycompatiblearray`, plus the constructors of the six built-in range types and their multiranges,
keyed by the server's own signature:

```json
{
  "signature": "anyrange &< anymultirange",
  "kind": "operator",
  "since": 14,
  "member": null,
  "translation": null,
  "waiver": null,
  "issue": 92
}
```

- `signature` is `left op right` for an operator and `name(argtypes)` for a function or aggregate,
  exactly as the listing (below) prints it. `kind` is `operator`, `function`, `aggregate`, or
  `other` for the rows no catalogue query reaches: SQL syntax (`= ANY`, `WITHOUT OVERLAPS`, an
  exclusion constraint) and functions typed over concrete types (`generate_series`).
- `since` is the PostgreSQL major the row first appeared in; `8` stands for anything older than 8.4.
- `member` is the `TypeName.Member` key of the member that mirrors the row, in `ApiSurface`'s
  format (`*` wildcard), and must match a real public member. `translation` is the SQL fragment the
  no-database EF tests assert for it (`" &< "`, `"range_merge("`), which must occur in the sources of
  `test/*EFCore.PostgreSQL*.Tests/`, so a dropped assertion fails the entry; `null` means the member
  is in-memory only (`Add` on a set, `Values()` on a range).
- `waiver` is the reason no member should exist, and `issue` is the number that will add one.
  **Every entry has a member, a waiver, or an issue**; the entries with only an issue are the
  worklist, which `dotnet run tools/oracles.cs status` prints. A waiver whose member has since been
  filled fails as stale, as does an issue whose member exists — the same rule as
  `surface-waivers.json`, so the file shrinks toward "member" as the gaps close.

**`postgres-surface.catalog.txt`** is the raw listing the entries are checked against: one line per
row, `kind signature -> result`, under a `# PostgreSQL <version>` header. It is regenerated by
`dotnet run tools/oracles.cs pg-surface [image]` from a Testcontainers server (default
`postgres:18-alpine`), locally and never in CI, and checked in. The query leaves out what is not
callable surface — functions taking or returning `internal` or `cstring`, a type's I/O functions,
the function behind an operator (listed as the operator), an aggregate's transition and final
functions (listed as the aggregate), and a range type's canonical and subtype-difference functions —
and keeps the operator-class support functions that are plain SQL functions (`hash_range`,
`range_cmp`, `btarraycmp`, …), which are waived by name. 17 and 18 list the same operators; 18 adds
`array_sort` (three overloads) and `array_reverse`.

`OraclePostgresSurfaceTests` holds all of it without a database: every listed row has an entry of its
kind and every operator, function or aggregate entry is a listed row (a misspelt signature fails, and
so does a row the server dropped), every member exists, every translation is asserted, no waiver or
issue outlives its member, and a waiver that points at a `docs/*.md#heading` points at one that
exists. Refreshing the listing against a new major therefore turns its new rows into failures naming
them, each a decision: a member, a waiver, or an issue.

### `translation-support.json` — what EF Core does with each query member

`postgres-surface.json` starts from PostgreSQL. This file starts from the C# side: every public member a
query can call on a range, a range set or a value set, and whether it runs as SQL. The members are
discovered from the public API (`QueryMembers`, conventions project), not from the registered translators,
because the members no translator knows are the ones worth finding: every public method and instance
property of a public, non-nested type of the two libraries whose receiver, a parameter or the result is a
range, a multirange or a value set, one key per overload, a generic family kept generic
(`StringSet<TElement>.Count`), and a range set type keyed by its own name (`DateRangeSet.Union(DateRange)`, classified by `*RangeSet.*`). Converters, static constants and the
overloads an expression tree cannot hold (`ReadOnlySpan<char>`, `out`) are out by rule.

```json
{ "members": "*Range.Shift(*", "support": "client", "reason": "docs/efcore.md#what-runs-where: …" }
```

- The first entry whose `members` pattern matches a key classifies it: `server` (translates, and answers in
  the database what it answers in memory), `client` (refused where the server must evaluate it, correct in
  a final projection; `reason` says why, and says so when the docs do not mention the member) or `planned`
  (as `client`, with the `issue` that adds the translation). `except` maps a closed type a generic member
  behaves differently for to its own support.
- `TranslationSupportInventoryTests` holds it without a database: every key classified, every entry still
  classifying one, every entry with what its support needs. A new public member therefore fails CI until
  someone says how a query treats it.
- `TranslationSupportProbeTests` (integration) holds it true: each key over every closed type it applies to,
  with a column as an operand so EF Core cannot evaluate the whole call before the query, first where the
  server must evaluate it (a filter for a predicate, a null test for a value that can be NULL, an ordering
  for one that cannot, since EF Core folds `(int?)x == null` away untranslated, `HAVING` for an aggregate),
  then in a final projection, both against memory over the rows as loaded. A successful `Select` alone
  proves nothing: EF Core evaluates on the client what it cannot translate there. A `server` member that is
  refused or answers differently is a defect; a `client` or `planned` member that now translates is a
  change to classify. The first run found #385: EF Core rewrites any `Compare(a, b)` to the natural order,
  so `RangeLowerBoundComparer.Compare` ran as SQL in the range order.
- `TranslatorDispatchSweepTests` (conventions, no database) asks the other question about the same keys:
  not whether a member translates, but whether a translation maps each operand as the type its overload
  declares. Each key over every closed type goes to the translator providers of a real context, with one
  operand per declared parameter type. A translation that maps one as anything else, or answers another type
  than the member, fails, and so does a translator that throws. The translators recognize an overload by its
  name, and used to map an operand from what it was not, so an overload added later with another operand
  type would have been translated as a range (#295). Each arm now names its operand types, and any other is
  refused (`MissingArm`).

### `axes.md` — what a consumer varies

The claims say what is promised and the surface says what is offered. Neither says which *settings* a
consumer combines: the declared type of a property, the `JsonSerializerOptions` of the host, the
current culture, the entry point, `Npgsql.DisableDateTimeInfinityConversions`. #114, #116 and #117 were
each found by one such combination that no test had varied, as a one-off that was not kept. `axes.md` is
the hand-written list (route B of #105, the BLite way: no covering arrays, no generated axes): one
section per surface family, each axis with its values, the test that already varies it, and **the pairs
no test varies yet**, which are the next probe class.

A **probe class** (`*ProbeTests`) is an ordinary MSTest sweep over the full product of a few axes, in
the project that already has the harness: the conventions project for type discovery, `AspNetCore.Tests`
for a `TestServer`, the integration project for a live server. Its oracle is the document's promise
(differential across declarations, or the refusal the document names), it ends in `Candidates.Verdict`,
and it is registered in `oracles.json` with a seed and named in the `heldBy` of the claims it holds like
every other oracle — `OracleCatalogueTests` requires the registration of any `*ProbeTests` that holds a
claim. It stays under a minute, because nothing replays by footprint here. A probe whose test method runs
once per `[DynamicData]` row passes the row's label as `rowPrefix` to the verdict, so a candidate is
scoped to the row whose lines start with it and another row does not report it fixed.

The first is `JsonOptionsProbeTests`: every range, multirange and value set type × {union, sealed
variant, interface, `object`, record property, dictionary value} × {default, camelCase, snake_case,
`ReferenceHandler.Preserve`, a source-generated context, `NumberHandling.AllowReadingFromString`}.

The second (#124) is entry point × culture × type, in two classes because half the entry points need a host.
`CultureEntryPointProbeTests` (conventions project) reads and writes every type through `Parse`, `TryParse`,
`TypeDescriptor`, configuration binding, JSON and interpolation under four *current* cultures, against what the
invariant culture reads and writes. `HostCultureProbeTests` (AspNetCore project) binds every type, as the union,
each variant, nullable, the multirange and the set, from a query, a route value, a form field and a JSON body
through MVC and a minimal API, under four *request* cultures set by `RequestLocalization`; a valid value answers
200 with itself, an invalid one 400, never 200 with `null`. Its only disagreement is #116, measured wider than
the issue first said: every variant of every range type, bound by a minimal API through `TryParse` from a
query, nullable query, route value or form field, answers 200 with `null` for the right shape and for another
shape alike. It is registered as one candidate per range type, scoped by the line's `variant minimal TryParse`
prefix so the JSON-body and MVC cells of the same variants stay held.

Route B's step 3 is `LiteralCorpusProbeTests` (integration project, #123): literal corpus × entry point × type,
judged by PostgreSQL's own text input on the same text. The corpus is generated per element kind from the
families `axes.md` lists; the authority is `pg_input_is_valid($1, type)` and the canonical text, asked
for every literal of a type in one statement; the entry points are `Parse` and `TryParse` over a string
and a span, JSON, the `TypeConverter` and the EF Core JSON document reader, plus the EF Core write-back
as a SQL constant and a JSON document, compared on the server as typed values. Its first run turned the
pair's two known cells (#114, #115) into 120 rows over 23 types, reached #117 on the literal path
(`[x,infinity)` loses the last day), and found eight more defects (#126–#133): a
sub-microsecond literal is a different value on each side, integer and array forms PostgreSQL 16 reads
are refused, `GuidSet` follows `Guid.Parse` instead of `uuid_in`, `LocalDateTime` refuses an offset,
`DateTimeOffset` refuses offsets beyond ±14:00, `(,max]` is an undocumented boundary row, and a NUL
character reaches a `text` element. A row the documents name as a refusal (J06, J07), a value outside the
CLR type's domain, and an extreme the store spells `±infinity` are counted, not reported, so the
classification is part of what the class asserts and lives in its `DocumentedRefusal`.

The fourth (#136) is the captured collection, the EF Core operand position no other sweep sends.
`CapturedCollectionProbeTests` (integration project) reads every range and value set type from a captured
array, `List`, `HashSet`, `IEnumerable` and `ImmutableArray` holding lists chosen to tell a list from the multirange it would
collapse into (empty, overlapping, adjacent, with an empty value, a duplicate, every shape), through
`Contains`, `Any` and `Count`, alone and beside a `Contains` that reads the same collection. The oracle is
the same projection run in memory over the rows as loaded. Its first run registered #76, measured wider (a
range collection no `Contains` reads also fails loudly, as `42809` for `Any(==)` and for `timerange`), and
found #137: `Any` or `Count` with a predicate over an empty collection the plugin sends one parameter per
element throws.

### The composition sweeps

The sweeps above vary shapes, types and operand kinds, mostly in a projection over one nullable column at
most. #349, #350, #355, #360 and #361 came from how a translated call *composes*: where a NULL comes from,
what a filter, a negation or EF Core's null semantics do around it, and what the next execution reuses. Six
classes in the integration project (#362) vary that instead, each over `DateRange`, its `RangeSet` and
`StringSet`, with the members discovered (`Composition/CompositionMembers.cs`):

| Class | What it composes |
|---|---|
| `OuterJoinProbeTests` (#375) | every member over the child of a parent without one: a navigation, `GroupJoin` with `DefaultIfEmpty`, `LeftJoin`; the range factories over the child's element columns |
| `NullableOperandPairProbeTests` (#376) | every binary member over two nullable columns, a `CASE` and a `COALESCE` of them, on every (null, value) pair; equality and `CompareTo` under their own rules |
| `QuantifierProbeTests` (#377) | `Any`, `All`, `Count`, `Contains` over captured lists holding a NULL; `P && Q`, `P \|\| Q` against De Morgan; a predicate over a value-producing member |
| `RepeatedExecutionProbeTests` (#378) | the same query run again with its parameter walked null → finite → empty → `(,)` → null and back; `EF.CompileQuery` and `EF.CompileAsyncQuery` |
| `FilteredAggregateProbeTests` (#379) | `RangeAgg` and `RangeIntersectAgg` over groups a filter empties, all NULL, holding `empty`, or reached by a `LeftJoin` with no rows, consumed by every member, `HAVING` and an ordering |
| `DeclaredNullabilityTests` (#380) | every function the translators emit, its declaration against `pg_proc.proisstrict` and the server; and every translated value's null test against its projection |

Their reference is `Composition/NullRule.cs`: the expression rewritten so that a NULL never reaches the
library, the explicit guard a consumer writes over loaded rows. A predicate with a null on either side is
`false` and its negation `true` (rule (c)); a value-producing member over a null, or over a missing element,
has no value; equality and `CompareTo` keep their documented rules; the aggregates skip a null. So what the
library does *today* for a null in memory (#350's 11.0.0 half) is never what a row is judged against. Beside
the reference, `CompositionRunner` checks every call without one: `Where(P)` and `Where(!P)` partition the
rows, and `Select(P)` is `true` exactly on `Where(P)`'s; for a value, the same with `== null`. A
declaration that disagrees with the server shows there even where memory has no answer.

### The SQL guard grid

The guards of the EF Core package (`FiniteFloatSql`, `FloatLengthWidening`, `LastDateUpdateRefusal`,
`ValueSetSqlGuard` and the steps around them) decide by what they see in the SQL tree: the statement, where
a value comes from, and how its column is mapped. Each of #849–#854, #867 and the first form of PR #864's fix
was one combination of those no test asked. `StatementGuardParityTests` (#863) crosses the steps with the
statement kinds against the `SELECT` of the same filter, so it cannot see a guard that is wrong for every
statement alike. `SqlGuardGridTests` and, for the last-day refusal, which registers only with
`Npgsql.DisableDateTimeInfinityConversions` set, `SqlGuardGridInfinityDisabledTests` (#870) cross all of it
and hold each cell to memory:

| Axis | Values | Where it comes from |
|---|---|---|
| Guard | every step of the SQL processor | read from `ValueRangesParameterBasedSqlProcessorFactory`'s source, as #863 does; a step no question names fails |
| Family | every float, string and date range, range set and value set | discovered from the core and NodaTime assemblies; a family no question asks fails, or is listed with its reason |
| Statement | `SELECT`, an `ExecuteUpdate` filter, an `ExecuteDelete`, an `ExecuteUpdate` setter | |
| Form | on the table, joined to a table, inside a joined subquery; a setter from its own row, a joined row, a joined subquery's row | |
| Value source | a column; a `CASE`; a parameter and a constant, bare, of the other float type and, for the last day, behind a `CASE`; a captured list; a list the query builds; an array column's element, elements and slice; a scalar subquery; a set operation with a `NULL`, a finite constant and a computed arm; a TPC type's own column; a one-column, a several-column and an entity table-valued function; a navigation with a query filter; `EF.Functions.Collate` | `SqlGuardGridTests.Axes.cs` |
| Column mapping | the family's own store type; converters to text, to `numeric` and from a consumer's type; the aliases `float`, `float(53)` and `float4`; domains; a JSON property; collations, a column type that declares one (`text COLLATE …`, on a column and on a JSON property) | `SqlGuardGridTests.Model.cs`, one column per mapping on every row source |
| Data | numbers only, and what another tool stored (`NaN`, `-Infinity`, a range past the last day), with a `NaN` parameter | |

The product is cheap, about 23,000 statements in under 20 seconds, so it is taken in full rather than as a
pairwise covering array. **The reference is memory**: the rows the question selects in memory over the same
rows, or memory's exception, which the statement must answer with the guard's refusal (`SqlGuardGrid.IsRefusal`)
and leave every row as it was. Where the guide gives stored data another answer, the cell says so and names
the sentence: a stored float value answers in PostgreSQL's order, as an element of an array column and a
column of a table-valued function do (#853); a float length compares in PostgreSQL's order unless the
application hands it the `NaN`; a string set is refused a value under a case-insensitive collation, every
column of a mapped table-valued function taking its arguments' (#854); a domain's collation is not seen. A JSON
property is not named by the guide, so memory decides it. The last-day half also tells a refusal before the
statement runs from one the server raises, as the guide does: a range the code passes in is refused before,
wherever it stands in the setter (`a parameter behind a CASE`), and one built in SQL fails with `22P02`.

The rows put every question's answer on both sides: rows 2 and 4 hold a value outside their own range, row
1's range leaves out `0`, `@ranges` holds row 3's value, only row 2's range has a length and its own value
exceeds it, and the navigation's hidden row holds `-99`, which a statement that dropped the query filter would
count. A cell whose answer is every row or none cannot tell a right answer from a predicate that is always
true or always false, or from a statement that tests another value in the same range;
`EveryQuestion_SplitsTheRows_InMostOfItsCells` holds every question but the empty list's at 60% of cells or
more, and the seed `float-operand-swapped-for-another-value-in-sql` (the operand tested, then `x - x` handed
on) fails every operand question.

A cell that cannot exist is recorded, not left out: a source with no form for a value type, or a mapping the
model does not hold, with the reason (`NotRun`); and a statement EF Core cannot write, or writes as SQL
PostgreSQL refuses for a reason that is not a guard's, as a pattern with its reason (`CannotWrite`). A control
setter, which writes into a plain column no guard reads, tells the two apart: the TPC hierarchy in a setter's
subquery fails there too, so it is EF Core's. An entry no statement meets any more fails, so a cell EF Core
learns to write moves into the grid. A `NotRun` reason is a choice of the grid's own model, never EF Core's
behaviour: where EF Core is the reason, the cell runs and a `CannotWrite` entry holds it, or, where the model
cannot even be built with the cell, a test of its own (`TheJsonReasonForAFunctionsRow_StillHolds`) fails once
EF Core can. Each grid database is dropped `WITH (FORCE)` after its group, and the grid fails when one of them
still exists or holds a connection: EF Core's data source and the seed's own pool are out of `ClearPool`'s
reach, and left 2 connections in each of its 53 databases on the shared server. Failure lines put the outcome right after the source
(`… | v = a TPC type's own column | [NotFinite] | refused | over Own …`), so a candidate names a defect by its
source and what it does, or by its error alone. Set `VALUERANGES_GRID_DUMP` to a file to get every
disagreement, where the failure message shows the first 60.

What the grid does not see: a question that combines two value sources; a stored `+Infinity` or a NULL
element (the data sets hold `NaN`, `-Infinity` and the last day); the float half's two refusals apart (the
parameter's converter and the server's test are both "refused"); a value raw SQL computes; a collation or type
something outside the model gives a function's column (#854, accepted either way for a domain); PostgreSQL
settling a row by another condition first, which spares it a test (the questions keep the operand first);
and a guard's message beyond the phrase it is recognized by.

## How to use it

**Run the oracles.** They are ordinary tests; `dotnet test` runs them all. The registered classes are
listed in `oracles.json`; the integration ones need Docker.

**See the worklist.** `dotnet run tools/oracles.cs status` prints the claims without a holder, the
oracles without a seed, the candidates and their issues, the PostgreSQL rows that have only an issue,
and the document headings no claim quotes.

**Hold a claim.** Pick an unheld claim, write or extend an oracle for it, add the class to `heldBy`.
If the class is a new sweep, register it in `oracles.json` and seed it (below). Prefer extending an
existing sweep — a new operation is one more line in the small-model sweep, a new type is discovered
by the sweeps that enumerate types — over a new class.

**Seed an oracle.** Plant the defect in `src/` (revert a past fix, or break the thing the oracle
checks), run the oracle and read the failure: it must fail *for the defect*, not with a compile error
or an exception from elsewhere. Then:

```bash
{ printf 'Seed: <what is broken>\nOracles: <Class, Class>\nFails: <what fails>\n\n'; git diff -- src/; } \
  > test/oracles/seeds/<defect>.patch
git checkout -- src/
dotnet run tools/oracles.cs seeds <defect>
```

**Register a candidate.** When a sweep disagrees and the cause is not a harness mistake, add the row
under a family label with an empty issue; it keeps failing with the label. Write up the repro, file
the issue (labelled `bug` and `found-by/oracle`, plus `package/*`, `area/*` and `severity/*`, under
the release epic it ships in), put the number in. Remove the entry in the PR that fixes it, and give that commit the
`Found-By: OT` trailer ([CONTRIBUTING](../CONTRIBUTING.md#commit-trailers)).

**Triage a disagreement, in this order.**

1. Is the oracle wrong? Set theory and PostgreSQL rarely are; the *comparison* can be. Check the
   model's grid (bounds inside the universe, half-step for continuous types), the embedding, and
   whether the row is one the document calls intended.
2. Is it the documented divergence? `docs/architecture.md#domain-width-and-the-boundary` lists where
   the model and PostgreSQL answer over different domains on purpose; `DomainBoundaryDivergenceTests`
   pins each row. A new row there is a documentation change, not a candidate.
3. Otherwise it is a candidate. The disagreement names the operands and the operation; a one-line
   repro in a unit test is the next step, and `verify-the-guard` applies to the fix.

**Refresh the PostgreSQL listing.** With Docker running, `dotnet run tools/oracles.cs pg-surface`
(or `pg-surface postgres:19-alpine` for a newer major) rewrites `postgres-surface.catalog.txt`; then
run `OraclePostgresSurfaceTests`, and give every row it names an entry. A row the library now mirrors
gets its `member` and the fragment a translation test asserts; a row it should not mirror gets a
`waiver` that says why in terms of the set or range semantics (order, randomness, dimensions, a
canonical form the server cannot keep); anything else gets an issue, filed under the release epic it
ships in with the package and area labels, and the number goes in `issue`.

**Write a probe.** Take a "pairs no test varies" line from `axes.md`, write the product as a
`*ProbeTests` class (one row per type, the other axes inside the row, the oracle from the claims it
holds), register and seed it, name it in those claims' `heldBy`, and move the pair into the axis table
with the class as what varies it.

**Add a claim.** Read the document section, copy the sentence verbatim into `quote`, restate it as
"under conditions, observable result", name the surfaces a probe calls, and leave `heldBy` empty if
nothing holds it. Ids are a letter (R ranges, M multirange, S sets, J literals/JSON/TypeConverter, E
EF Core, A hosting/AOT), two digits and a slug, sorted.

## Sibling parity

The claims hold each promise where a document makes it, so they find a bug at the site they check
and miss it at the sibling site that makes the same promise implicitly. The changelog shows that a
bug at one site tends to come back at its siblings. The receiver-shaped dispatch went from
`IsAdjacentTo` to `IsStrictlyLeftOf` to `RangeSet.Except(TRange)`, and the wrapper arities kept
lagging their primitive set. A **sibling parity sweep** (`*ParityTests` in the conventions project,
kind `differential`) runs two things that must agree on the same input and compares their answers.
It needs no ground truth: when the siblings disagree, one of them is wrong.

| Sweep | One side | The other side |
|---|---|---|
| `SetWrapperParityTests` | each primitive value set | its wrapper arity closed over an identity element (`Same<T>`, `SameText`) |
| `RangeSetLiftParityTests` | each range operation, predicate and accessor | the same on the one-element `RangeSet` holding the range |
| `LiteralEntryPointParityTests` | `Parse(string)` of a literal | the span overload, `TryParse`, JSON, the `TypeConverter` and configuration binding |

The rules are the ones for any oracle, plus three of their own:

- **The pair must be a promise.** Compare two sites only where a document says, or the design
  requires, that they agree. Where the documents set them apart, compare through the documented
  mapping, or leave the input out and cite the document in a comment. For example, a NodaTime
  wrapper set refuses a non-ISO element that its primitive normalizes, and a `TypeConverter` reads
  `""` as an absent value.
- **The identity has to be real.** `SetWrapperParityTests` closes each family over an element that
  adds nothing: it parses with the exact inverse of the primitive's text form (`DateTime` with
  `RoundtripKind`, NodaTime with its ISO pattern) and compares as the primitive does. A wrapper that
  added anything would turn a family defect into a harness defect.
- **Make sure both sides really are distinct calls.** In generic code `TSet.Parse(string, …)` binds
  to the span overload (see [testing.md](testing.md#the-sibling-parity-sweeps)), so a string-versus-span
  comparison has to go through `StringOverloads`. `StringOverloadConventionTests` enforces this for
  every test project. A seed that breaks one side shows whether the sweep reaches it.

A disagreement goes through `Candidates.Verdict` like any other, with each failure line starting
with the row's type name. A disagreement already filed against another oracle gets its own rows here
under the same issue. #109 is the example: PostgreSQL disagrees with `IsUnboundedStart` on `(,)`, and
so does the range's own one-element multirange.

## Generated operands

Most sweeps enumerate their cases: shapes, small universes, five cultures. `DifferentialFuzzParityTests`
draws them, with a seeded generator, so its rows are reproducible but nobody chose them
([testing.md](testing.md#the-differential-fuzzing-sweep)). Two rules follow from that:

- **A candidate row is the stable prefix of a drawn line**: type, operation, optional `at the domain
  edge`, and the shape pair, e.g. `"> Overlaps(set) "` or `"DateRange IsAdjacentTo at the domain edge "`.
  Never include the operands, because the next budget or seed draws other ones.
- **Candidates belong to the default seed.** With `VALUERANGES_FUZZ_SEED` set, the sweep passes
  `requireEveryCandidate: false` to `Candidates.Verdict`. Unknown lines still fail, but an unmet
  candidate is not reported as fixed. Raising `VALUERANGES_FUZZ_ROWS` keeps the default rows as a
  prefix, so it changes nothing here.

To replay a line, run with its seed and enough rows to reach its row number. To shrink one, keep
the operation and change one operand at a time toward a literal you can paste into `psql`. The
issue gets that shrunk row.

## What it does not see

A promise no document makes. A behaviour whose correct answer has no independent reference (API
design, error wording). Native AOT compilation, which only `test/consumer-smoke-test.sh` observes.
Performance. Those stay with review and with the integration suite's hand-picked tests.

## The clone-divergence sweep

Everything above holds the library to what the documents promise. It cannot notice the defect class
the history shows most often: a fix that lands at one hand-copied site and not at its siblings. Each
NodaTime set file carries five or six fix commits; the wrapper arities have repeatedly lagged their
primitive set; the 9.1.0 whitespace fix landed as two commits, one for range bounds and one for set
elements, because the second site was found only after the first was fixed. A claim is held per type,
so an oracle that passes for `TimeSet` says nothing about `DateSet` lacking a line.

`test/oracles/CloneSweep.cs` reads the source instead. It is linked into the conventions project as
`CloneDivergenceTests` and compiled into the tool through `tools/Directory.Build.props`, so
`dotnet run tools/oracles.cs clones` and CI run one engine.

**Families** are discovered, never listed: the value set types under each `Sets/` folder (primitives and
wrapper arities apart, core and NodaTime apart), the range unions in each library's root, the EF-side
`new RangeTypeDefinition<…>(…)` / `new SetTypeDefinition<…>(…)` registrations and the `Bridged<…>(…)`
wrapper-family entries, and every primitive set paired with its own arity (the members only one of the
two has, compared across the pairs). Adding a type adds a sibling; `CloneDivergenceTests` also pins the
fewest siblings each family is known to have, so a glob that stops matching fails instead of passing
vacuously.

**Normalization** replaces what siblings legitimately differ in. The type's own name becomes `$TYPE`, its
element type `$T`, and in a wrapper arity the backing primitive `$P`. The type's stem (`Date` of `DateSet`,
and its camel-case suffixes, so `DateTime` and `Time` of `LocalDateTimeSet`) inside another identifier
becomes `$STEM` — but only for an identifier shape the family actually shares (`ParseDate`/`ParseTime`,
`LocalDatePattern`/`InstantPattern`); a shape with a single realization, or one some sibling spells with a
stem that is not its own (`ToString` in `StringSet`, `TimeSpan` in `TimeRange`), is left alone. Where the
element has a keyword alias a sibling also uses for its own sake (`int`, `string`), each member is read
every way and the reading that agrees with the most siblings is the one compared, so `int Count` is not a
divergence of `Int32Set`. Comments, documentation and preprocessor lines are stripped and the formatting
is Roslyn's canonical one. String literals stay: a format constant that differs is worth a waiver.

**Three rules**, per family of *N* siblings and per member (a method or property signature, a field, an
operator, a nested variant's header, a registration's constructor parameter):

- *missing* — present in at least max(3, *N* − 2) siblings, absent here;
- *extra* — present only in a minority: here alone, or in a group of fewer than half the family;
- *lone body* — a body fewer siblings share than the family's largest body cluster, when more siblings share a body that is near it: at
  least half similar by token sequence over the body alone, or behind an identical signature. A member
  that is bespoke in signature and body (`Length`, typed per range) is near nothing and stays silent.

A divergence a group shares is reported once, its sibling the group's names joined with ` + ` in ordinal
order (`Int16Set + Int32Set + Int64Set`), and waived once under that name. Until 10.0.0 only a single
sibling counted, so two siblings that drifted together went quiet: when the second float family arrived,
every divergence the first had been waived for disappeared (#200). The seed
`hash-by-reference-copied-into-two-sets.patch` copies one wrong `GetHashCode` into `Int32Set` and
`Int64Set` and is caught as `Int32Set + Int64Set`; the single-sibling sweep passed it. A third of the family was the first measure, which a pair in a NodaTime family of four or five never
met; `hash-by-reference-copied-into-two-nodatime-sets.patch` copies the same hash into `InstantSet` and
`LocalTimeSet` and is caught since the body rule measures against the largest cluster (#236).

**`clone-waivers.json`** holds every divergence that is right as it is, by family, sibling, member and
rule, with the reason — the ordinal comparer of `StringSet`, `yyyy-MM-dd` for a date, `RequireIso`
where a year-month cannot convert. `CloneDivergenceTests` fails on a divergence without a waiver, on a
waiver without a reason, and on a waiver nothing matches any more, so the list cannot outlive what it
explains. The tool prints every divergence with its status and, for a new one, the JSON line to paste.

**Triage a divergence** the way a candidate is triaged: first ask whether the sibling is right to
differ (a discrete range canonicalizes where a continuous one stores; a calendar-bearing type normalizes
where an instant cannot) and waive it saying so; otherwise it is a sibling lagging a fix, and it gets an
issue and a `candidates.json` entry like any other finding. The seed
`sibling-drops-input-function-trim.patch` removes one temporal set's `LiteralWhiteSpace.TrimAsInputFunction`
call — the shape of the 9.1.0 fix — and is caught as a lone body beside the three siblings that kept it.

What it does not see: a divergence shared by every sibling (nothing to diverge from), one shared by a
half of the family or more, or a body cluster as large as the largest (a sub-family the rules cannot
tell from a consensus — four NodaTime ranges split two and two), behaviour in the
shared engines under `Internals/` (one copy, held by the oracles above), and whether a waived difference
is still the right one — the reason is the reviewer's, and `EveryWaiver_StillMatchesADivergence` only
says the difference is still there.
