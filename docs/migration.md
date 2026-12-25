# Migration guide

This page lists the source changes your code needs when you move to a new major version. The
[changelog](../CHANGELOG.md) describes each release in full. This page collects only the parts that
need an edit where you call the library.

After 10.0.0, a minor can change an answer too: a fix where a call returned a wrong value without
throwing. Such a minor opens its changelog entry with "Changed answers", and has a section here,
"Changed answers in x.y.0", that says how to find the calls whose answer changed.

## Migration from v1.x

### Update code that depends on `ToString()`

If your code depends on the text that `ToString()` returns, update it to the new literal format.

In v1.x, calling `.ToString()` on any kind of range returned the default C# record text:

```
Finite { Start = 1, End = 10, StartInclusive = True, EndInclusive = True }
```

From v2.0.0, `ToString()` returns the PostgreSQL range literal:

```
[1,10]
```

This matters if you used the text for logging, display, serialization or string comparison. If you
need the structured form, rebuild it from the properties of each kind of range with pattern matching.

## Migration from v2.x

### Add parentheses to the state checks

Add parentheses wherever you call `IsEmpty`, `IsFinite`, `IsInfinity`, `IsUnboundedStart` or
`IsUnboundedEnd`. They were extension properties in v2.x, and they are extension methods since
v3.0.0:

```csharp
// v2.x
if (range.IsEmpty) { … }

// v3.0.0
if (range.IsEmpty()) { … }
```

The compiler flags every call you need to change, so the edit is mechanical. The reason is EF Core.
Extension properties cannot appear in LINQ expression trees, so EF Core cannot turn them into SQL.
As extension methods, they run fully in the database through the EF Core package. See
[Entity Framework Core](efcore.md).

## Migration from v3.x

### Check code that compares `RangeSet` values with `==`

If you used `==` to test whether two `RangeSet` variables hold the same instance, replace it with
`ReferenceEquals(a, b)`.

Since v4, `operator ==` and `!=` on `RangeSet<TRange, T>` compare values, through `Equals`. This
matches the range types themselves, which are records, and the SQL `=` that the EF Core package
generates. Before v4, `==` on two sets compared references. Recompiling against v4 switches those
calls to value comparison without a warning.

### Check `DoesNotExtendRightOf`/`LeftOf` with infinite bounds

Check your calls where the range you call these methods on is unbounded. Before v4, they always
returned `false` for such a range.

In v4, an infinite bound compares equal to another infinite bound, exactly like PostgreSQL's `&<`
and `&>` operators. So `[5, +∞).DoesNotExtendRightOf([100, +∞))` is now `true`, because +∞ ≤ +∞.
When the range you pass has finite bounds or is empty, the results are unchanged.

Everything else in v4 only adds features, so no other source changes are needed.

## Migration from v4.x and v5.x

**No source changes.** Both majors only add features. Each one was a major version to mark the
model growing, not to signal a break: v5 added `TimeRange` and `YearMonthRange`, and v6 added the
value sets. You can recompile against either without an edit.

## Migration from v6.x

v7.0.0 changed what several existing calls return. Nothing was removed, and no signature changed, so
the compiler flags none of these. For each one, decide whether your code depended on the old result.

### Check `Contains` with an empty range

If your code relied on `Contains` to mean "contains and is not empty", say so explicitly:

```csharp
outer.Contains(inner) && !inner.IsEmpty()
```

The empty range is now contained by every range. `[1,5].Contains(Int32Range.Empty)` returned `false`
and now returns `true`. So do `Int32Range.Empty.IsContainedBy(anything)` and
`Int32Range.Empty.Contains(Int32Range.Empty)`. The empty set is a subset of every set (∅ ⊆ S), and
PostgreSQL's `@>` returns the same. The old behaviour gave a different result in memory than in SQL.

Good to know:

- **Only comparisons with an explicitly empty range change.** Every other result stays the same.
- **`Overlaps` is unchanged.** It still returns `false` when the range you pass is empty. A check that
  meant "shares a value" was always better written with `Overlaps`.

### `IsStrictlyLeftOf`/`IsStrictlyRightOf` are now correct for unbounded-start ranges

If you worked around the old result, remove the workaround. Otherwise no edit is needed.

`((-∞,5]).IsStrictlyLeftOf([10,20])` returned `false` and now returns `true`. The `<<` operator
compares the *upper* bound of the range you call it on with the *lower* bound of the range you pass.
`(-∞, 5]` has a perfectly finite upper bound. The EF Core translation always emitted `<<` and was
always right. So the same check returned `true` in the database and `false` in memory. A `RangeSet`
with one range had the same bug.

### Check `Except` with ranges unbounded in opposite directions

Review every `Except` call where the two ranges are unbounded in *opposite* directions. Look hardest
at this change. The old result was a well-formed range of the right shape, holding the wrong values.
The subtraction quietly kept part of what it was asked to remove.

`((-∞,5]).Except([1,+∞))` returned `{(-∞,5]}`, which is the range you called it on, unchanged. The
correct result is `{(-∞,0]}`. The mirrored pair went wrong in the same way. Only ranges unbounded in
opposite directions were affected, but every element type was. `RangeSet.Except` runs the same
code, so it was affected too.

### `DecimalRange.Length` returns `null` instead of throwing

If you catch `OverflowException` from `DecimalRange.Length`, check for `null` instead. Only code that
catches that exception is affected.

A range wider than `decimal` itself used to throw `OverflowException`, and now returns `null`. Only
a range that straddles zero can be that wide. This matches `Int64Range.Length`, which already
returned `null` for a span too large to count.

### Check the JSON of numeric wrapper sets under `WriteAsString`

A wrapper set is a set over your own element type, such as `Int64Set<OrderId>`. The changelog and
the API docs call these wrapper arities.

If a client of yours depends on the old JSON numbers, give the element type its own
`[JsonConverter]`. Under `JsonNumberHandling.WriteAsString`, `Int16Set<T>`, `Int32Set<T>`,
`Int64Set<T>` and `DecimalSet<T>` used to write a bare JSON number. The sets over the plain types
wrote a string:

```
Int64Set              ["9007199254740993"]
Int64Set<OrderId>     [9007199254740993]     ← v6
Int64Set<OrderId>     ["9007199254740993"]   ← v7
```

**Your JSON changes if you serialize a numeric wrapper set with that setting.** Reading is
unaffected, because the numeric converters have always accepted a JSON string.

### Make temporal wrapper elements forward the format

If you hand-write an element type for a temporal wrapper set, make its `ToString(format, provider)`
pass its `format` argument on. Wrappers from a generator already do this. Hand-written ones may not.

This applies to the temporal wrapper sets added in v7: `DateSet<T>`, `TimeSet<T>`,
`DateTimeSet<T>`, `DateTimeOffsetSet<T>`, and the NodaTime ones. Their default text form loses
data. `TimeOnly` prints as `09:30`, and `DateTime` as `06/15/2024 10:30:00`. When a wrapper ignores
the argument, storing it fails with an error that names the type and the rule. That way a truncated
value never reaches the database. See
[Keep the text form of the underlying type](value-sets.md#keep-the-text-form-of-the-underlying-type).

### One thing that starts working

A `Contains` call with a *constant* element now runs, and no edit is needed. `Int64Range.Contains(25)`
used to emit SQL that PostgreSQL would not run (`42883: operator does not exist: int8range @> integer`).
Constant element values now carry an explicit cast, so queries that threw now execute.

## Migration from v7.x

v8.0.0 is a major version for the same reason as v7. Several fixes change what existing calls
return, and one turns a query that ran into one that throws. No signature changed anywhere.

### Rewrite equality over a database-computed `Union`

If a query compares a value set `Union` computed in the database with `==`, `!=` or `Equals`,
rewrite it. The query now throws when EF Core translates it. This is the only change here that turns
working code into an exception. It comes first because it is the most likely to affect you:

```csharp
// v7: ran, and returned wrong rows.  v8: throws at translation.
db.Rows.Where(r => r.Tags.Union(other) == expected);
```

**If your query relied on this comparison, it was already returning wrong rows.** The exception
message names the alternatives, and you have two:

- **Use the operators that ignore order and duplicates.** These still work on a union: `Contains`,
  `Overlaps`, `IsSubsetOf`, `IsSupersetOf`, `IsEmpty`, and the proper subset and superset pair.
- **Load the rows first with `AsEnumerable()`**, to get the in-memory result on purpose.

Here is why the old query returned wrong rows. `Union` runs in the database as `array_cat`, which
concatenates the arrays instead of deduplicating and sorting them. The result keeps duplicates and
the order of each input, and array equality is sensitive to both. Against a live server,
`{a,c} ∪ {a,b} = {a,b,c}` was `false` because of the repeated `a`. `{a,c} ∪ {b} = {a,b,c}` was
`false` too, where nothing repeats and only the order differs. In memory, both are `true`.

Good to know:

- **8.0 covered only some queries, and 9.0.0 covers the rest.** The 8.0 check covered only `Where`,
  `Any`, `All`, the predicate overloads, and the ordering and grouping keys. It assumed that EF Core
  evaluates a comparison in a projection in memory. EF Core runs it in the database instead, so the
  projection returned wrong results. 9.0.0 closes that gap and every other query shape. See
  [the v8.x section](#rewrite-the-remaining-queries-over-a-database-computed-union).

### `RangeSet.Except` with an infinite range, and `Complement()`

`RangeSet<Int32Range, int>.Infinite.Except(Int32Range.Infinite)` returned `{(,)}`, every value of the
element type. The correct result is the empty set, because `X \ (-∞, +∞)` is empty for every `X`.
`Complement()` on the infinite set went wrong through the same code. Both now return the empty set.

### Pass ISO values to the `YearMonthRange` step functions

Pass ISO calendar values to `NextValueAfter` and `PreviousValueBefore`, or convert them first. The
two functions now reject a non-ISO value outright.

Before, they stepped in whatever calendar you passed. They could return a value that the type's own
constructors reject. `LocalDateRange` behaves differently: it converts values to ISO instead of
rejecting them.

### Two calls that threw now return a value

If you catch an exception from either of these calls, you can remove the catch. Both used to fail
loudly, so only code that catches them is affected:

- **`RangeSet<Int32Range, int>.Infinite.Contains(value)`** threw `InvalidOperationException` for every
  value. It now returns `true`, because the infinite set contains everything.
- **The NodaTime step functions** threw at the largest value of the element type when it was written
  in the Gregorian calendar. They now return `null`.

### If you implement `IRange<T>` yourself

Don't. The rule that the five sealed kinds of range are the only ones has always forbidden it.

One change still matters here. `IRangeFactory.ToString` used to format a range it did not recognise
as `"empty"`. That is the literal PostgreSQL reads back as the empty range. So such a value was
stored and queried as the empty range, and nothing threw. It now throws.

## Migration from v8.x

No signature changed. What changed is what existing calls write, accept and run as SQL. Check these
in order, starting with the most likely to affect you:

- **Your JSON changes shape if you never called `AddRangeConverters()`.** Every type now writes its
  literal by default ([details](#check-json-payloads-if-you-never-called-addrangeconverters)).
- **Input that used to parse now throws `FormatException`.** This covers non-ISO temporal text, a
  `DateTimeOffset` without an offset, culture-formatted numbers, and literals that PostgreSQL itself
  rejects ([culture](#parse-culture-formatted-text-yourself),
  [ISO 8601](#write-temporal-text-as-strict-iso-8601)).
- **Queries that ran now throw `InvalidOperationException`.** This covers any query over a value set
  `Union` computed in the database, other than projecting it or testing containment and overlap.
  Those queries were already returning wrong rows
  ([details](#rewrite-the-remaining-queries-over-a-database-computed-union)).
- **A `DateTime` with an offset keeps its wall clock.** It no longer converts into the machine's time
  zone. NodaTime values in a non-ISO calendar are rejected on write
  ([ISO 8601](#write-temporal-text-as-strict-iso-8601), [JSON](#check-three-changes-to-json-converters)).
- **Temporal constants and JSON-column values reach the database truncated to the microsecond**, as a
  parameter always did ([details](#temporal-values-reach-the-database-truncated-to-the-microsecond)).

### Check JSON payloads if you never called `AddRangeConverters()`

If you already call `AddRangeConverters()`, or register `RangeJsonConverterFactory`, your JSON does
not change, and you can keep the call. Every range type, each of its kinds of range,
`RangeSet<TRange, T>` and every value set now carries its own converter.

If you did not, your JSON changes from a property dump to the literal:

| Type | 8.x without registration | 9.0 |
|---|---|---|
| `DateRange` | `{"Length":181}` | `"[2026-01-01,2026-06-30]"` |
| range through `object` | `{"Start":…,"End":…,"StartInclusive":true,…}` | the literal |
| `RangeSet<Int32Range, int>` | `[{"Length":5}]` | `"{[1,5]}"` |
| `StringSet` | `{"Values":["a","b"],"Count":2,"IsEmpty":false}` | `["a","b"]` |

To keep an old shape for a property, put your own `[JsonConverter]` on it, or register one on the
options. Both take precedence over the type's attribute.

None of the old forms could be read back. So only code that writes and never reads can depend on
them, such as a client reading `Length` from a response, or a stored document nobody deserializes.

### Parse culture-formatted text yourself

If you parsed culture-specific text, such as `[01.01.2025,31.03.2025]` with `de-DE`, parse the bounds
yourself and pass them to the factories:

```csharp
var de    = CultureInfo.GetCultureInfo("de-DE");
var range = DateRange.CreateFinite(DateOnly.Parse("01.01.2025", de), DateOnly.Parse("31.03.2025", de));
```

`Parse(s, provider)` and `TryParse(s, provider, …)` now read the invariant literal and ignore the
provider. `ToString(null, provider)` always writes the invariant literal. So do
`ToString("", provider)`, string interpolation and `string.Format`. A provider still applies when you
pass an explicit, non-empty format string.

Before, the provider reached each bound:

- **`DateRange.Parse(s, th-TH)`** was 543 years early.
- **`DecimalRange.Parse("[1.5,2.5)", de-DE)`** was `[15,25)`.
- **`$"{decimalRange}"` under `de-DE`** wrote `[1,5,2)`, which parsed back as `[1,52)`.

Good to know:

- **Decimal bounds now parse with PostgreSQL's `numeric` grammar.** `"1,000"`, `"(5)"` and currency
  symbols throw `FormatException`. Before, they parsed as 1000, −5 and 5.
- **The wrapper sets follow the same grammar.** `DecimalSet<T>` and the integer ones read the element
  text with the plain type's grammar before your element's `Parse` sees it. So a generated `Parse`
  that accepts group separators no longer turns `{"1,5"}` into fifteen.
- **`DecimalSet<T>` now reads exponent notation** (`{1e3}`, or a JSON `1.5e1`), as `DecimalSet` does.

### Write temporal text as strict ISO 8601

Write every temporal bound and element as ISO 8601, the way this library and PostgreSQL write it.
This applies to `Parse`, `TryParse`, JSON, the `TypeConverter` and configuration binding. The BCL
parser used before read whatever the invariant culture could, month first. These inputs now throw
`FormatException`:

| Input | Was read as | Write instead |
|---|---|---|
| `01.02.2027`, `01/02/2027`, `Feb 1 2027` | January 2 | `2027-02-01` |
| `2027-02-01` for a `DateTime` or `DateTimeOffset` | midnight | `2027-02-01T00:00` |
| a `DateTimeOffset` without an offset | the parsing machine's offset | append `Z` or the offset |
| `9:30 AM`, `9:30` | 09:30 | `09:30` |
| the same forms as JSON elements of a `DateTimeOffsetSet`, `DateTimeSet` or `TimeSet` | as above — System.Text.Json's converter read the offset-less ones in the machine's offset | as above, or register a converter for the element type |

**If a payload carries offsets because it means instants, use `DateTimeOffsetRange` (`tstzrange`).**
Or convert explicitly with `ToUniversalTime()` before you build a `DateTimeRange`.

A `DateTime` bound or element with an offset, such as `2026-01-01T09:30+05:30`, now keeps the wall
clock as written, with `DateTimeKind.Local`. That is what PostgreSQL's `timestamp` input does. It
used to be converted into the parsing machine's time zone: 05:00 in Berlin, 04:00 on a UTC server.
A `tsrange` stores that wall clock. Offsets are `±HH`, `±HH:mm` or `±HH:mm:ss`. `+0530` and `+5:30`
are rejected.

Good to know:

- **These forms are accepted:** `HH:mm` without seconds, PostgreSQL's space-separated output, any
  number of fraction digits (truncated to 100 ns), and `infinity` / `-infinity`.
- **An empty or blank bound is no longer infinite.** A bound that is a quoted `""` or only
  whitespace, such as `["",5)` or `( , )`, now throws `FormatException`, as in PostgreSQL. Only an
  absent bound, as in `(,5)`, is infinite.
- **A backslash outside quotes escapes the next character**, in a range bound and in an array element
  alike, as in PostgreSQL. `StringSet.Parse(@"{a\,b}")` is the one element `a,b`. It used to be the
  two elements `a\` and `b`.
- **An array literal that PostgreSQL rejects, or reads as multi-dimensional, throws
  `FormatException`.** Examples are `{{a,b}}`, `{a}b}` and `{a"b}`. `{{a,b}}` used to be the set
  `{"{a","b}"}`.
- **Only ASCII whitespace is skipped** around elements and bounds. A no-break space is now kept as
  element text, and rejected inside a range bound. It used to be trimmed.
- **The temporal wrapper sets read the text as their plain type first.** So a lenient generated
  element `Parse` no longer sees non-ISO text. An element that ignores the format specifier now
  fails on read, instead of silently truncating.
- **The NodaTime types were already strict, and now also accept `HH:mm`** wherever the BCL types do:
  a `LocalTime`, the time part of a `LocalDateTime`, and an `Instant` written with its offset or `Z`.
  So `LocalTimeSet.Parse("{09:00}")` reads like `TimeRange.Parse("[09:00,17:00)")` instead of
  throwing.

### Temporal values reach the database truncated to the microsecond

The EF Core package now writes a temporal SQL constant, and a temporal value inside a JSON column, as
the value Npgsql would bind. That is the value truncated to the microsecond toward 2000-01-01, with
the extremes written as `-infinity` / `infinity`. A constant used to carry seven fraction digits,
which the server rounded. So it could miss the row that a parameter matched.

If you need to `ExecuteUpdate` a value set inside a JSON column, set the whole complex property that
contains the set instead. Updating the value set itself now throws, however the setter reaches the
property. It would have written a document that the row could no longer be loaded from.

Good to know:

- **Elements less than a microsecond apart are stored as one.** A temporal set with such elements is
  now stored with one of them. The column could only ever hold one value, and the stored array's
  `cardinality` disagreed with the set's `Count`.

### Rewrite the remaining queries over a database-computed `Union`

If a query uses a value set `Union` computed in the database in one of these ways, rewrite it. Use
`IsSubsetOf` and `IsSupersetOf` together for set equality, or load the rows first. These queries now
throw `InvalidOperationException`, and the message names the fix:

```csharp
db.Rows.Select(r => r.Tags.Union(x) == target);                    // was: false where memory says true
db.Rows.Where(r => (r.Id > 0 ? r.Tags.Union(x) : r.Tags) == target); // and the ?? form: was 0 rows
db.Rows.GroupBy(r => r.Tags.Union(x));                             // was: one group per operand order
db.Rows.Select(r => r.Tags.Union(x)).Distinct();                   // was: duplicates kept
db.Rows.OrderBy(r => r.Tags.Union(x));
db.Rows.Where(r => (r.OptionalTags ?? r.Tags.Union(x)).Count == 3); // was: duplicates counted
db.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Tags, r => r.Tags.Union(x)));  // was: stored {a,c,a,b}
```

**A query that ran into one of these was already returning wrong rows.** `Union` runs in the
database as `array_cat`, a concatenation. 8.0 rejected `==`/`Equals` over it in predicates, and
`Count` over a bare union. Everything else ran and returned a different result from memory.

These keep working: projecting the union itself, and combining it with `Contains`, `Overlaps`, the
subset/superset family, `Remove` and `IsEmpty`.

**If you ran an `ExecuteUpdate` of a union**, the rows it wrote compare and count wrongly on the
server until they are rewritten. Load them and save them through `SaveChanges` to make them
deduplicated and sorted again.

**If you replace `IRelationalParameterBasedSqlProcessorFactory`** after `UseValueRanges()`, wrap the
registered factory instead. This applies whether you use `ReplaceService` or another library does it.
Otherwise every query with a `Union` that runs in the database now fails with
`function valueranges_union_without_sql_guard(…) does not exist`. The check runs from that service,
and a translated `Union` only becomes `array_cat` once the check has run.

### Check three changes to JSON converters

These change which converter writes a value, and which properties get one:

- **A converter you register on the options for a range type now also handles its kinds of range.**
  Before, a range serialized through `object`, an `object` collection, or a property typed as one kind
  of range skipped your converter and wrote the literal. Now it goes through your converter, so one
  payload no longer mixes two JSON forms. If you relied on the mixed form, declare those properties as
  a type your converter does not handle.
- **A property declared as `IRange<T>`, a shape interface or `IValueSet<T>`** now writes the literal
  (or array) of its runtime type. It used to write `{}` or a property dump. Reading one still cannot
  work, because the concrete type is unknown, and now throws `NotSupportedException`. Declare the
  concrete type instead.
- **NodaTime: convert non-ISO values with `WithCalendar(CalendarSystem.Iso)` before you write them.** A
  bare `LocalDate`, `LocalDateTime` or `YearMonth` in a non-ISO calendar is now rejected on write
  (`ArgumentException`). Before, it was written in its own calendar's fields and read back days off.
  The same holds for an element of `LocalDateSet<T>`, `LocalDateTimeSet<T>` or `YearMonthSet<T>`, in
  memory and through EF Core. Also, `AddNodaTimeRangeConverters()` no longer takes precedence over
  `ConfigureForNodaTime` when you register it first.

### Ranges can be dictionary keys

`Dictionary<DateRange, …>` used to throw `NotSupportedException`. It now writes the literal as the
property name. Nothing to change, unless you caught that exception.

### Things that start working

No edit is needed. They are listed so you can remove a workaround:

- **Configuration binding** of a range, multirange or value set property from its literal used to bind
  `null`, with no error. Every type now carries a `TypeConverter`, so the property binds.
- **A range, multirange or value set inside an EF Core `ToJson()` column** could not be saved.
  `SaveChanges` threw `NullReferenceException` from inside EF Core. Now the value is stored as the
  literal, and queries into the document run in the database.
- **Native AOT.** `RangeSet` and the wrapper sets failed with "missing native code". The core and
  NodaTime packages now build with `IsAotCompatible`. Your project needs only the source-generated
  JSON context that AOT always needs.

## Migration from v9.x

Nothing was removed. Some calls return a different value, and each one now matches PostgreSQL
where the two sides disagreed before. Text that PostgreSQL rejects is now rejected here too, and each
range shape gained its own `Parse` and `TryParse`. The compiler can't show you where, so check these
in order, starting with the most likely to affect you:

- **The EF Core packages need PostgreSQL 16 or later.** 9.x said 14 or later, but nothing older than
  16 was ever tested ([details](#run-postgresql-16-or-later)).
- **`IsUnboundedStart()` and `IsUnboundedEnd()` return `true` for the infinite range.** A query
  and the same call in memory already disagreed on it
  ([details](#check-isunboundedstart-and-isunboundedend-on-the-infinite-range)).
- **`RangeSet.Overlaps` on a continuous element type returns `true` for more inputs.** A query and
  the same call in memory already disagreed on them
  ([details](#check-rangesetoverlaps-on-a-continuous-element-type)).
- **EF Core: `Any` and `Count` over a captured list of ranges return the in-memory answer.** The
  query already disagreed with memory for lists with overlapping, adjacent or empty ranges, and
  `EF.Parameter(wanted)` there now throws ([details](#check-any-and-count-over-a-captured-list-of-ranges)).
- **UUID text that `Guid.Parse` accepts and PostgreSQL rejects now throws `FormatException`.** This
  covers the `(…)` form and whitespace inside a quoted element
  ([details](#read-uuids-as-postgresql-reads-them)).
- **A `DateTimeOffset` offset written `+0530` or `+5:30` now throws `FormatException`.** It was
  read, although the grammar and the other temporal types reject it. Write `+05:30`
  ([details](#write-temporal-text-as-strict-iso-8601)).
- **A string element holding a NUL character now throws.** `From` and `Add` throw
  `ArgumentException`, and parsing it fails. So does integer or decimal text with a trailing NUL,
  which read as the number before ([details](#keep-nul-out-of-string-elements)).
- **A wrapper set reads only the JSON its plain set reads.** A quoted number needs
  `AllowReadingFromString`, and a wrapper Guid is the hyphenated form
  ([details](#send-a-wrapper-set-the-json-you-send-the-plain-set)).
- **A wrapper element whose text form doesn't round-trip now throws**, on every write and read,
  where it was stored or read back as a different value
  ([details](#check-that-your-elements-text-form-round-trips)).
- **Decimal text with more precision than `decimal` holds now throws**, where it was rounded
  ([details](#decimal-text-is-read-exactly-or-refused)).
- **A range literal whose lower bound is greater than its upper bound now throws**, where it read as
  `empty` ([details](#write-range-literals-with-the-lower-bound-first)).
- **A minimal-API parameter typed as one shape answers 400 for another shape**, where it bound
  `null` and ran the handler ([details](#bind-a-shape-typed-parameter)).
- **A record derived from a range type now throws `InvalidOperationException` when it is
  constructed.** It compiled, and the range methods answered `false` for it. Use the five variants
  the factories return ([details](ranges.md#the-compiler-checks-that-your-switch-is-complete)).

### Check `IsUnboundedStart()` and `IsUnboundedEnd()` on the infinite range

Check code that calls `IsUnboundedStart()` or `IsUnboundedEnd()` on a single range to pick out the
`(-∞, end]` or `[start, +∞)` shape, and could meet the infinite range `(,)`.

Before 10.0.0 the two methods tested the kind of range, so both returned `false` for `(,)`.
PostgreSQL's `lower_inf` and `upper_inf`, which they run as in SQL, return `true` for it, and so
does a `RangeSet` holding it. A query through EF Core therefore matched every row holding `(,)`
where the same call in memory did not. Now memory and SQL agree:

```csharp
Int32Range.Infinite.IsUnboundedStart();   // v9: false   v10: true
Int32Range.Infinite.IsUnboundedEnd();     // v9: false   v10: true
Int32Range.CreateUnboundedStart(5).IsUnboundedEnd();   // false in both
```

If you meant the kind of range, pattern-match on it. The shape interfaces are exact, and the
compiler checks them:

```csharp
if (range is IUnboundedStartRange<int> s) { … s.End … }   // (-∞, end] only, never (,)
```

`IsInfinity()` and `IsFinite()` are unchanged. `(,)` is the only range for which `IsInfinity()`
returns `true`, and `IsFinite()` returns `false` for it, as before.

### Check `RangeSet.Overlaps` on a continuous element type

Check code that calls `Overlaps` on a `RangeSet` over `decimal`, `DateTime`, `DateTimeOffset`,
`TimeOnly`, `LocalDateTime` or `Instant`, passes a range or a set, and acts on `false`.

Before 10.0.0, `Overlaps` returned `false` when the range you passed stopped exactly where a later
element started, with one side exclusive, although an earlier element shared values with it. It
tested only the element that starts where your range stops. PostgreSQL's `&&` returns `true` for
the same values, so a query through EF Core and the same call in memory disagreed on those rows.

```csharp
var set = RangeSet<DecimalRange, decimal>.From([DecimalRange.CreateFinite(1, 4), DecimalRange.CreateFinite(5, 8)]);
// {[1,4),[5,8)}

set.Overlaps(DecimalRange.CreateFinite(3, 5));              // v9: false   v10: true — shares [3,4)
set.Overlaps(DecimalRange.CreateUnboundedStart(5, false));  // v9: false   v10: true — (,5) covers [1,4)
set.Intersect(DecimalRange.CreateFinite(3, 5));             // {[3,4)} in both, which is why true is right
```

Discrete types (`Int32Range`, `Int64Range`, `DateRange`, `LocalDateRange`, `YearMonthRange`) are
unaffected: their closed canonical form has no exclusive end to stop on.

### Check `Any` and `Count` over a captured list of ranges

Check queries that call `Any`, `Count` or another LINQ operator over a captured list, array or
other collection of ranges, without a `Contains` on the same list in the same query.

Before 10.0.0 such a list went to PostgreSQL as one parameter, which Npgsql typed as a multirange.
A multirange merges overlapping and adjacent ranges and drops empty ones, so the query counted the
merged ranges. Now each range goes as its own parameter and the query reads them from `VALUES`,
the same way a `Contains` already did:

```csharp
var wanted = new List<Int32Range> { Int32Range.CreateFinite(1, 5), Int32Range.CreateFinite(3, 8) };
// row: Seats = [1,5]
db.Reservations.Select(r => wanted.Count(w => w.Overlaps(r.Seats)));   // v9: 1   v10: 2, as in memory
db.Reservations.Select(r => wanted.Count(w => w == r.Seats));          // v9: 0   v10: 1

var withEmpty = new List<Int32Range> { Int32Range.Empty, Int32Range.CreateFinite(1, 5) };
db.Reservations.Select(r => withEmpty.Any(w => w.IsEmpty()));          // v9: false   v10: true
```

Two more things change with it:

- **`EF.Parameter(wanted).Any(…)` throws** (`InvalidOperationException`), as
  `EF.Parameter(wanted).Contains(…)` did since 9.1.0. The message says to remove `EF.Parameter`.
- **`EF.Constant(wanted)` keeps working.** It was the workaround the EF Core guide gave; you can
  remove the wrapper or leave it.

### Read UUIDs as PostgreSQL reads them

`GuidSet` and `GuidSet<T>` parse an element with PostgreSQL's `uuid_in` grammar: 32 hex digits, a
hyphen allowed after any group of four, optionally in braces. Before, they used `Guid.Parse`, which
reads more and trims whitespace, so a set could parse in memory and then fail as a literal on the
server.

| Element | 9.x | 10.0 | PostgreSQL |
|---|---|---|---|
| `(6f9619ff-8b86-d011-b42d-00c04fc964ff)` | parses | `FormatException` | rejects |
| `" 6f9619ff-8b86-d011-b42d-00c04fc964ff"` (quoted, with a space) | parses, trimmed | `FormatException` | rejects |
| `6f96-19ff-8b86-d011-b42d-00c0-4fc9-64ff` | `FormatException` | parses | reads |
| `{6f9619ff-8b86-d011-b42d-00c04fc964ff}` (quoted) | parses | parses | reads |

If you build a literal from text in another format, format the value first:

```csharp
GuidSet.From(Guid.Parse(text));   // any format Guid.Parse reads
```

A `GuidSet<T>` hands your element's `Parse` the `D` form, whatever spelling the literal used. An
element whose `Parse` only accepts another form now throws on every read.

### Keep NUL out of string elements

PostgreSQL `text` cannot hold U+0000. Before, `StringSet.From("a\0b")` built the set and the
failure came from the server when the row was saved: `invalid byte sequence for encoding "UTF8":
0x00`. Now the set refuses the element where the text comes in, with a message naming the rule:

```csharp
StringSet.From("a\0b");                 // ArgumentException
StringSet.Parse("{a\0b}", null);        // FormatException
StringSet.TryParse("{a\0b}", null, out _);   // false
```

`StringSet<T>` applies the rule to the element's text form, in `From`, `Add` and on every read. If
your data carries NUL as a delimiter, split it before building the set. Every other character,
including control characters and non-ASCII whitespace, is text as before.

An integer or decimal bound or element with a NUL fails too (`FormatException`). Before, `31\0` read
as 31, in a literal, a set element and JSON alike, because .NET's number parsers ignore trailing NULs.

### Send a wrapper set the JSON you send the plain set

`Int32Set<OrderId>` and `Int32Set` have always written the same JSON. Now they read the same JSON
too. Before, a wrapper read a quoted number under any options and with the array literal's grammar,
and a wrapper Guid with the literal's `uuid_in` grammar:

| Payload | `Int32Set` | `Int32Set<OrderId>` 9.x | 10.0 |
|---|---|---|---|
| `["7"]`, default options | `JsonException` | `{7}` | `JsonException` |
| `["7"]`, `AllowReadingFromString` | `{7}` | `{7}` | `{7}` |
| `[" 7 "]`, `AllowReadingFromString` | `JsonException` | `{7}` | `JsonException` |
| `["{6f9619ff-8b86-d011-b42d-00c04fc964ff}"]` (`GuidSet` / `GuidSet<T>`) | `JsonException` | reads | `JsonException` |

ASP.NET Core's web defaults set `AllowReadingFromString`, so an API that received `["7"]` keeps
working. One that received padded or undashed text was relying on the wrapper alone, and now
rejects the request with the same error the plain set gave.

`WriteAsString` alone no longer round-trips a wrapper set, as it never did a plain one: set
`AllowReadingFromString` too, or read the payload with the options that wrote it.

### Check that your element's text form round-trips

Every core wrapper set (`StringSet<T>`, `GuidSet<T>`, the integer versions, `DecimalSet<T>` and the
four temporal ones) now checks that the text your element's `ToString` gives reads back, through
the family's own parser and your `Parse`, as the same element. The NodaTime versions already did.
Before, only the backing type's grammar was checked, so a wrong value that still parsed went through:

| Element | 9.x | 10.0 |
|---|---|---|
| `Int32Set<T>`, `ToString` gives `V + 1` | wrote `{124}` for 123, read it back as 124 | throws on write and on read |
| `StringSet<T>`, `ToString` adds `CUST-`, `Parse` keeps any text | wrote `{CUST-123}`, read back `CUST-CUST-123` | throws on write and on read |
| `StringSet<T>`, `ToString` adds `CUST-`, `Parse` refuses it | wrote `{CUST-123}`, failed on read with your message | throws on write naming the rule |
| `DateTimeSet<T>`, `ToString` ignores the format | wrote `{"06/15/2024 10:30:00"}`, failed on read | throws on write naming the rule |

Where it throws: `ToString` and the SQL literal or parameter with `InvalidOperationException` (the
EF Core bridge throws `ArgumentException` for the Guid, integer, decimal and temporal versions), the
JSON write with `JsonException`, `Parse` with `FormatException`, `TryParse` with `false`, and
loading a column with `FormatException`. The message names the element type, the text and the rule.

A generated wrapper that forwards `format` and `provider` to the value inside, and parses with
that value's `Parse`, passes without a change. So does one that normalizes on parse, such as one
that trims or lowercases: the check compares values, not text. What fails is a `ToString` that
decorates, pads or computes, and a `Parse` that doesn't undo it. Move the decoration to a display
property and keep the text form the backing value's.

One case the check reaches that the grammar never did: a `DateTime` element with `Kind` `Local`,
at a wall clock the machine's time zone skips. Its `"O"` text carries the zone's offset, which
`DateTime.Parse` applies through the zone, so your `Parse` reads another wall clock. `ToString` and
JSON now refuse it; the EF Core bridge still stores the wall clock, as it did since 9.0, because the
column holds no offset.

### Decimal text is read exactly or refused

`DecimalRange`, `RangeSet<DecimalRange>`, `DecimalSet` and `DecimalSet<T>` refuse decimal text whose
number `decimal` can't hold exactly, through every entry point: `Parse`, `TryParse`, JSON (a number
token, or a quoted one under `AllowReadingFromString`), the `TypeConverter` and configuration
binding, and an EF Core JSON column. Before, `decimal.Parse` rounded it to the nearest value,
silently, and the value in memory was a different number from what PostgreSQL holds for the same
text:

| Text | 9.x | 10.0 | PostgreSQL |
|---|---|---|---|
| `[1.00000000000000000000000000001,2)` | `[1.0000000000000000000000000000,2)`, contains 1 | `FormatException` | doesn't contain 1 |
| `{1.00000000000000000000000000001,1}` | one element | `FormatException` | two elements |
| `[1e-30]` (JSON) | `0.0000000000000000000000000000` | `JsonException` | `1e-30` |
| `{1e30}` | `OverflowException` | `OverflowException` | reads |

The check is on the value, not the text: `1e3`, `+1.5`, `007.50`, a trailing zero beyond the 28th
decimal place and every other spelling of a number `decimal` holds still read, with the text's scale.
A column holding more precision was already loud: Npgsql throws `OverflowException` reading it.

If you receive such text, decide what to keep before parsing: round it yourself with
`decimal.Round`, or store it as `numeric` text.

### Write range literals with the lower bound first

Every range type and `RangeSet` reject a literal whose lower bound is greater than its upper bound,
as PostgreSQL does. This holds for `Parse`, `TryParse`, JSON, the `TypeConverter` and configuration
binding, and an EF Core JSON column. Before, the literal read as `empty`, so a swapped period in a
query string or a JSON body matched nothing, silently:

| Literal | 9.x | 10.0 | PostgreSQL |
|---|---|---|---|
| `[5,1)` | `empty` | `FormatException` | rejects |
| `[2026-06-30,2026-01-01]` | `empty` | `FormatException` | rejects |
| `{[5,1),[7,9]}` | `{[7,9]}`, the inverted range dropped | `FormatException` | rejects |
| `[5,5)`, `(5,5)` | `empty` | `empty` | `empty` |

`TryParse` returns `false`, a minimal API or MVC binding answers 400, and a JSON body fails with
`JsonException`. `CreateFinite(5, 1)` still returns `Empty`: a factory call has computed bounds, and
that rule hasn't changed. If your input can arrive swapped, order the bounds before you build the
literal, or call `CreateFinite` with the parsed bounds.

### Bind a shape-typed parameter

Every shape of every range type now has its own `Parse` and `TryParse`, which read only a literal of
that shape. Minimal APIs bind a parameter through `TryParse`, so a parameter typed as one shape now
binds:

```csharp
app.MapGet("/bookings", (DateRange.Finite period) => …);
```

| Request | 9.x | 10.0 |
|---|---|---|
| `?period=[2026-01-01,2026-06-30]` | 200, `period` is `null` | 200, `period` is the range |
| `?period=(,2026-06-30]` | 200, `period` is `null` | 400 |
| `?period=garbage` | 400 | 400 |

This holds for the query, a route value and a form field, and for a nullable parameter. Before, the
binder found the union's inherited `TryParse`, which succeeded, and then couldn't assign the result,
so the handler ran with `null` even when the parameter wasn't nullable. A client that sends another
shape now gets a 400. If an endpoint should take any shape, type the parameter as the union
(`DateRange`) and switch on it. MVC and JSON bodies already behaved this way.

`DateRange.Finite.Parse` now returns a `DateRange.Finite` and throws `FormatException` for another
shape, where it was the union's `Parse` and returned any shape. Code that called `Parse` through a
shape's name for a literal of another shape should call it on the union.

### Run PostgreSQL 16 or later

The EF Core packages of 10.x support PostgreSQL 16 and later, the same as 11.x. 9.x said 14 or later,
but its tests only ever ran on 16 and later. From 10.0.0, CI runs both integration suites on 16 and
18 for every change.

On PostgreSQL 14 or 15 you can meet these:

- **`RangeAgg` over a multirange column throws on 14.** It runs PostgreSQL's
  `range_agg(anymultirange)`, which 14 doesn't have, so the query fails with `42883`.
- **The library reads integer text the server rejects.** `0x1F`, `0o17`, `0b101` and `1_000` are read
  as PostgreSQL 16 reads them. PostgreSQL 15 and older reject them.
- **"Reads the literal as PostgreSQL reads it" was never checked there.** The tests that compare each
  literal with the server use `pg_input_is_valid`, which PostgreSQL 16 added.

PostgreSQL 14 receives fixes until November 2026. PostgreSQL 16 is supported until November 2028,
which is when support for .NET 10 ends too.

## Changed answers in 10.1.0

One call returns a different value, and only when your application runs on the .NET 11 runtime.
The 10.x packages target `net10.0`. A `net11.0` application that references them runs them on
.NET 11, where `TimeOnly`, `DateTime` and `DateTimeOffset` read an hour of 24 that .NET 10 rejects.
10.0.0 handed the text straight to them, so the same literal was a value on .NET 11 and threw on
.NET 10. If your application runs on the .NET 10 runtime, nothing changes.

### Check temporal text with an hour of 24

Check the time, `DateTime` and `DateTimeOffset` text your application reads but doesn't write: a
literal in a query string or a configuration value, a JSON body, a value bound through the
`TypeConverter`, and a JSON column that another program fills. ISO 8601 allows `24:00:00` as the end
of a day, and PostgreSQL's `time` accepts it, so a client or another tool may send it.

Before 10.1.0, on the .NET 11 runtime, that text read as midnight: `24:00:00` as `00:00:00`, and
`2026-01-01T24:00:00` as the next day's midnight. Now it throws on both runtimes, as it always did
on .NET 10:

| Text | 10.0.0 on .NET 10 | 10.0.0 on .NET 11 | 10.1.0 |
|---|---|---|---|
| `TimeSet.Parse("{24:00:00}")` | `FormatException` | `{00:00:00.0000000}` | `FormatException` |
| `DateTimeRange.Parse("[2026-01-01 00:00:00,2026-01-01T24:00:00)")` | `FormatException` | `[2026-01-01T00:00:00.0000000,2026-01-02T00:00:00.0000000)` | `FormatException` |
| `DateTimeOffsetRange.Parse("[2026-01-01 00:00:00Z,2026-01-01T24:00:00Z)")` | `FormatException` | `[2026-01-01T00:00:00.0000000+00:00,2026-01-02T00:00:00.0000000+00:00)` | `FormatException` |
| `TimeRange.Parse("[23:00:00,24:00:00)")` | `FormatException` | `FormatException`, because `00:00:00` is below the lower bound | `FormatException` |

This holds for every entry point: `Parse`, `TryParse` (which returns `false`), JSON
(`JsonException`), the `TypeConverter` and configuration binding, a minimal-API or MVC parameter
(a 400 response), and an EF Core JSON column.

The compiler can't show you the calls whose value changed, because your code is the same on both
runtimes. Look at the text instead:

- **Search what reaches your application for an hour of 24.** Request logs, test fixtures and
  configuration files: `24:00` finds a time, and `T24:` or ` 24:` a date and time.
- **Search JSON columns that another program writes.** Before 10.1.0, a document holding
  `24:00:00` loaded on .NET 11 as midnight. Now the row fails to load:
  `SELECT id FROM t WHERE doc::text LIKE '%24:00%'` finds it.
- **Say "the end of the day" another way.** Use an unbounded end, `[22:00,)`, or an inclusive
  `23:59:59.9999999` bound
  ([TimeRange and the custom timerange type](efcore.md#timerange-and-the-custom-timerange-type)).

## Changed answers in 10.2.0

Some calls return a different value. Your code stays the same, so the compiler can't show you where.
11.0.0 makes the same changes, so each one is described under
[Migration from v10.x](#migration-from-v10x):

- [Check bound comparisons with `null` in queries](#check-bound-comparisons-with-null-in-queries)
- [Check `RangeAgg` and `RangeIntersectAgg` over `null` ranges](#check-rangeagg-and-rangeintersectagg-over-null-ranges)
- [Keep `null` out of a range set](#keep-null-out-of-a-range-set)
- [Check predicates over a `null` range or a NULL column](#check-predicates-over-a-null-range-or-a-null-column)

## Changed answers in 10.3.0

Some calls return a different value. Your code stays the same, so the compiler can't show you where.
11.0.0 makes the same changes, so each one is described under
[Migration from v10.x](#migration-from-v10x):

- [Check value set `Union` and `Remove` over NULL in queries](#check-value-set-union-and-remove-over-null-in-queries)
- [Move `RangeLowerBoundComparer` out of queries](#move-rangelowerboundcomparer-out-of-queries)

## Changed answers in 10.4.0

Some calls return a different value. Your code stays the same, so the compiler can't show you where.
11.0.0 makes the same changes, so each one is described under
[Migration from v10.x](#migration-from-v10x):

- [Check string set columns with a collation](#check-string-set-columns-with-a-collation)
- [Check date bounds at an exclusive infinity in queries](#check-date-bounds-at-an-exclusive-infinity-in-queries)
- [Check `YearMonthRange` upper bounds compared in queries](#check-yearmonthrange-upper-bounds-compared-in-queries)

## Changed answers in 10.5.0

Some calls return a different value. Your code stays the same, so the compiler can't show you where.
11.0.0 makes the same change, so it is described under
[Migration from v10.x](#migration-from-v10x):

- [Check JSON for a property declared as a factory interface](#check-json-for-a-property-declared-as-a-factory-interface)

## Changed answers in 10.6.0

Some calls return a different value. Your code stays the same, so the compiler can't show you where.
11.0.0 makes the same changes, so each one is described under
[Migration from v10.x](#migration-from-v10x):

- [Check `DecimalRange.Length` next to `decimal.MaxValue`](#check-decimalrangelength-next-to-decimalmaxvalue)
- [Check `FormatValue` on the float ranges with an empty format](#check-formatvalue-on-the-float-ranges-with-an-empty-format)

## Changed answers in 10.7.0

One call answers differently. Your code stays the same, so the compiler can't show you where.
11.0.0 makes the same change, so it is described under
[Migration from v10.x](#migration-from-v10x):

- [Check `ExecuteUpdate` setters that can write `null` into a range inside a JSON column](#check-executeupdate-setters-that-can-write-null-into-a-range-inside-a-json-column)

## Changes in 10.7.0

One kind of JSON document changes, and a query over it stops failing. 11.0.0 makes the same change,
so it is described under [Migration from v10.x](#migration-from-v10x):

- [Rewrite JSON documents that hold a NodaTime date before year 1](#rewrite-json-documents-that-hold-a-nodatime-date-before-year-1)

## Changed answers in 10.8.0

Some calls answer differently. Your code stays the same, so the compiler can't show you where.
11.0.0 makes the same changes, so each one is described under
[Migration from v10.x](#migration-from-v10x):

- [Check float values a query computes](#check-float-values-a-query-computes)
- [Check float values computed with a constant](#check-float-values-computed-with-a-constant)
- [Check a float of the other type in a float query](#check-a-float-of-the-other-type-in-a-float-query)
- [Check `double` and `float` values cast to `decimal` in queries](#check-double-and-float-values-cast-to-decimal-in-queries)
- [Check `ExecuteUpdate` setters that can write `null` into a range inside a JSON column](#check-executeupdate-setters-that-can-write-null-into-a-range-inside-a-json-column)
- [Check `ExecuteDelete` over a joined query](#check-executedelete-over-a-joined-query)
- [Check `ExecuteDelete` over a `Take` or another subquery](#check-executedelete-over-a-take-or-another-subquery)
- [End date ranges before the last day when infinity conversions are off](#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)
- [End date ranges a statement computes before the last day](#end-date-ranges-a-statement-computes-before-the-last-day)
- [Start date ranges a statement computes on 0001-01-01 or later](#start-date-ranges-a-statement-computes-on-0001-01-01-or-later)
- [Check ranges `ExecuteUpdate` wrote into a JSON column under another `DateStyle`](#check-ranges-executeupdate-wrote-into-a-json-column-under-another-datestyle)
- [Check string set columns with a collation](#check-string-set-columns-with-a-collation)
- [Check value converters on columns you compare with a range or set](#check-value-converters-on-columns-you-compare-with-a-range-or-set)
- [Check `Equals` on a bound in queries](#check-equals-on-a-bound-in-queries)

## Migration from v10.x

One type was renamed, and the compiler shows you every place: `RangeSet<TRange, T>` is now one set
type per range type, such as `DateRangeSet` and `Int32RangeSet`
([details](#rename-rangesettrange-t-to-the-ranges-own-set-type)). `RangeAgg` and
`RangeIntersectAgg` over ranges are one generic method each, so recompile; source that calls them
needs no change ([details](#recompile-calls-to-rangeagg-and-rangeintersectagg-over-ranges)).
Nothing else was removed or renamed. `IRangeFactory<TRange, T>` has two new members, so a range type of
your own stops compiling ([details](#if-you-implement-irangefactory-yourself)).

One kind of switch stops compiling, and the compiler shows you each one. Every range type is now a
`closed` record, so a switch expression over its five kinds that also has a `null` arm no longer
takes a last `_` arm
([details](#remove-the-last-arm-of-a-switch-that-also-handles-null)).

Some queries return different rows, and the compiler can't show you where, so check these:

- **With `Npgsql.DisableDateTimeInfinityConversions` set, `SaveChanges` refuses a date range that ends
  on the last day, and `ExecuteUpdate` one that ends on it or starts after it.** The row was saved and
  never loaded again
  ([details](#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off)).

- **EF Core: `ExecuteUpdate` refuses a value that can be `null` for a required range inside a JSON
  column.** A `null` behind a condition, a nullable column or a nullable property of the document wrote
  JSON `null`, and the row no longer loaded
  ([details](#check-executeupdate-setters-that-can-write-null-into-a-range-inside-a-json-column)).
- **EF Core: `ExecuteUpdate` writes a date or timestamp range into a JSON column as ISO text,
  whatever the connection's `DateStyle` and `TimeZone`.** Under a `DateStyle` such as `German, DMY`
  it wrote `[02.01.2026,05.03.2026)`, and the row no longer loaded. A float range now fails while
  `extra_float_digits` is below 1 where a bound would be stored rounded
  ([details](#check-ranges-executeupdate-wrote-into-a-json-column-under-another-datestyle)).
- **EF Core: `Equals` on a bound finds the rows that match.**
  `r.Ints.LowerBound()!.Value.Equals(r.Number)` found none
  ([details](#check-equals-on-a-bound-in-queries)).
- **EF Core: a value from a column whose value converter changes it, compared with a range or a set,
  fails the query.** It compared the stored value. A converter of yours that stores another type fails
  it too, even where it keeps the value, which 10.8.0 answers
  ([details](#check-value-converters-on-columns-you-compare-with-a-range-or-set)).
- **EF Core: a bound tested for `null` in a query selects the rows memory selects.**
  `LowerBound() == null` selected no rows of a required column, and `?? fallback` lost its fallback
  ([details](#check-bound-comparisons-with-null-in-queries)).
- **`RangeAgg()` and `RangeIntersectAgg()` skip a `null` input.** With a `null` after another range,
  `RangeIntersectAgg()` could return `empty`, and `RangeAgg()` could throw
  ([details](#check-rangeagg-and-rangeintersectagg-over-null-ranges)).
- **A `null` range in a range set throws `ArgumentException`.** `From` stored it, so the set
  reported a range it didn't have ([details](#keep-null-out-of-a-range-set)).
- **A predicate over a `null` range or a NULL column is `false`.** In memory, some predicates returned
  `true` or threw. In a query, a negated predicate dropped the NULL rows and a projected one threw
  ([details](#check-predicates-over-a-null-range-or-a-null-column)).
- **`Intersect`, `Gap`, `Merge`, `Union` and `Except` throw `ArgumentNullException` for a `null`
  range.** Some calls returned `empty` or the other range, and others threw
  `NullReferenceException`, depending on the range you passed
  ([details](#guard-the-combining-methods-against-a-null-range)).
- **`Length` is `null` for a range with a bound that stands for infinity.** A range that ends at
  `DateOnly.MaxValue`, or starts at `DateTime.MinValue`, measured to that value. `Length > 30` was
  `true` for it and is now `false`
  ([details](#check-length-on-a-range-that-reaches-an-infinity)).
- **`DecimalRange.Length` follows `decimal` subtraction next to `decimal.MaxValue`.** For a range
  whose span is within half a unit of it, `Length` threw `OverflowException` or returned `null` where
  the subtraction gives `decimal.MaxValue`
  ([details](#check-decimalrangelength-next-to-decimalmaxvalue)).
- **A string set sorts by Unicode code point.** It sorted by UTF-16 code unit, which puts an emoji
  before a character from U+E000 to U+FFFF. `Values`, the literal and the JSON array of such a set
  change order, and a stored row that holds such a pair needs one update
  ([details](#rewrite-stored-string-sets-that-are-in-the-old-order)).
- **A string element holding a lone surrogate now throws.** `From` and `Add` throw
  `ArgumentException`, and parsing it fails. JSON wrote it as U+FFFD and PostgreSQL couldn't store
  it ([details](value-sets.md#parse-and-print-literals)).
- **EF Core: a value set `Union` or `Remove` over NULL is NULL in a query.** A `Select` loaded the
  other set, where `Where(… == null)` selected the row
  ([details](#check-value-set-union-and-remove-over-null-in-queries)).
- **EF Core: `RangeLowerBoundComparer.Compare` runs in memory only in a query.** In a filter or an
  ordering it fails translation. In SQL it compared in the range order, so it selected other rows
  ([details](#move-rangelowerboundcomparer-out-of-queries)).
- **EF Core: a string set column with a collation that may not compare bytes is rejected.** Building
  the model throws. Under a case-insensitive collation, `Contains("a")` matched `{A}`, and `Remove("a")`
  in `ExecuteUpdate` deleted `A` ([details](#check-string-set-columns-with-a-collation)).
- **EF Core: a string set compared with a value under a collation that may not compare bytes throws.**
  The value's column or `EF.Functions.Collate` gave the comparison its collation, so `Contains(g.Owner)`
  matched `{A}` for `"a"` on a case-insensitive `Owner`
  ([details](#check-string-set-columns-with-a-collation)).
- **EF Core: a string set compared with a value of a domain over text throws.** Any domain, also one
  with no collation of its own, since the model can't see a domain's collation. Give the column
  `UseCollation("C")` and apply the migration to make it run
  ([details](#check-string-set-columns-with-a-collation)).
- **EF Core: a date bound at an exclusive infinity reads in a query as the row loads.** On
  `[2026-01-01,infinity)`, `UpperBound()` returned 9999-12-31 in a query and 9999-12-30 in memory
  ([details](#check-date-bounds-at-an-exclusive-infinity-in-queries)).
- **EF Core: a `YearMonthRange` upper bound compares with a month in a query as in memory.** On
  `[2026-01,2026-01]`, `UpperBound() == 2026-01` was `false` in a query and `true` in memory
  ([details](#check-yearmonthrange-upper-bounds-compared-in-queries)).
- **EF Core: a final `Select` of `ToRangeSet()` runs in the database.** It ran in memory and returned
  the range set. A set that holds the first or last value of its element type can now fail, not
  load, or count one range more
  ([details](#check-a-final-select-of-torangeset-at-the-ends-of-a-domain)).
- **EF Core: a final `Select` of `ToInt32Set()` and its siblings runs in the database.** It ran in
  memory. A range set with an unbounded range fails with a `PostgresException` where it threw
  `NotSupportedException`
  ([details](#check-a-final-select-of-toint32set-and-its-siblings)).
- **EF Core: `Any`, `All` and `Count` over a value set's `Values`, a range set, a range's `Values()` or its `Split(step)` run in the database.** A final
  `Select` ran them in memory. Its lambda now runs as SQL, and a lambda that can't throws
  `InvalidOperationException` ([details](#check-questions-about-a-sets-elements-in-a-final-select)).

- **EF Core: a `Float32Range.Length` compared with a `double` `NaN` throws `ArgumentException`.** On
  10.x the query threw `InvalidOperationException`, because EF Core couldn't translate it. In the
  11.0.0 previews the comparison went through a conversion to `double` and ran in the database, where
  `NaN` sorts above every number, so `Length < double.NaN` matched every row
  ([details](#check-float32rangelength-compared-with-a-double-nan)).
- **EF Core: a `NaN` or an infinity that a query computes for a float range or set fails the query.**
  It ran in SQL and matched rows, and `ExecuteUpdate` stored it in rows that never loaded again
  ([details](#check-float-values-a-query-computes)).
- **EF Core: a `float` computed with a constant answers as .NET computes it.** `r.Small + 0.1f` was
  computed in `double precision` and rounded once to `real`, so `Float32Set.Contains` could answer one
  ulp away from memory ([details](#check-float-values-computed-with-a-constant)).
- **EF Core: a `NaN` or an infinity of the other float type fails a float query.** A `float` passed
  where a `Float64Range` or `Float64Set` takes a `double`, as a compiled query's parameter,
  `EF.Parameter` or `EF.Constant`, matched every row with an open end where memory throws
  ([details](#check-a-float-of-the-other-type-in-a-float-query)).
- **.NET 11: a `double` or `float` cast to `decimal` has more digits.** .NET 11 converts it exactly.
  A query over a decimal range or set rounded it as .NET 10 did until 11.1.0
  ([details](#check-double-and-float-values-cast-to-decimal-in-queries)).
- **EF Core: `ExecuteDelete` over a joined subquery refuses what the query refuses.** A `NaN`
  compared with a float `Length`, or a string set compared under a case-insensitive collation, ran
  and deleted rows where the same query throws
  ([details](#check-executedelete-over-a-joined-query)).
- **EF Core: `ExecuteDelete` over a `Take`, or over an entity with an owned type in its own table, throws
  where the query throws.** A string set compared under
  a case-insensitive collation ran, and deleted rows that memory keeps. Some queries and some
  `ExecuteUpdate` calls over a join changed with it
  ([details](#check-executedelete-over-a-take-or-another-subquery)).
- **`Float64Range.FormatValue` and `Float32Range.FormatValue` read an empty format as no format.** They
  wrote the provider's text for `""`, such as `1,5` with a German provider
  ([details](#check-formatvalue-on-the-float-ranges-with-an-empty-format)).
- **A property declared as `IRangeFactory<TRange, T>` or `IValueSetFactory<TSet, T>` is written as
  the literal in JSON.** It was written as `{}`, so the value was lost
  ([details](#check-json-for-a-property-declared-as-a-factory-interface)).
- **EF Core: a NodaTime date before year 1 inside a JSON column is written in PostgreSQL's era form.**
  With the ISO text, every query that cast out of the document failed
  ([details](#rewrite-json-documents-that-hold-a-nodatime-date-before-year-1)).
- **A number too large for its element type in a literal throws `LiteralFormatException`.** It threw
  a bare `OverflowException` ([details](#catch-formatexception-for-a-number-too-large-in-a-literal)).
- **EF Core: `ExecuteUpdate` fails for a date range it computes past the last day while infinity
  conversions are on.** 10.x and the 11.0.0 previews stored it, and the row no longer loaded
  ([details](#end-date-ranges-a-statement-computes-before-the-last-day)).
- **EF Core: `ExecuteUpdate` fails for a `DateRange` it computes that starts before 0001-01-01.** 10.x and
  the 11.0.0 previews stored it, and the row no longer loaded
  ([details](#start-date-ranges-a-statement-computes-on-0001-01-01-or-later)).

Most of these also shipped in a 10.x minor. The sections "Changed answers in 10.2.0" to "Changed
answers in 10.8.0" above list them by release, and "Changes in 10.7.0" lists one more. If you
upgrade from 10.8.0, these are new to you. A change marked "partly new" extends one that a 10.x
release already made:

- **The four changes the compiler shows you.** [The range set types](#rename-rangesettrange-t-to-the-ranges-own-set-type),
  [`RangeAgg` and `RangeIntersectAgg`](#recompile-calls-to-rangeagg-and-rangeintersectagg-over-ranges),
  [`IRangeFactory`](#if-you-implement-irangefactory-yourself) and
  [a switch that also handles `null`](#remove-the-last-arm-of-a-switch-that-also-handles-null).
- **A `null` range in `Intersect`, `Gap`, `Merge`, `Union` and `Except`.** They throw
  `ArgumentNullException`, where some calls returned a range
  ([details](#guard-the-combining-methods-against-a-null-range)).
- **`Length` on a range that reaches an infinity.** `Length > 30` is now `false` for it
  ([details](#check-length-on-a-range-that-reaches-an-infinity)).
- **The order of a string set, and a lone surrogate in one**
  ([order](#rewrite-stored-string-sets-that-are-in-the-old-order),
  [lone surrogate](value-sets.md#parse-and-print-literals)).
- **A final `Select` that runs in the database.** [`ToRangeSet()`](#check-a-final-select-of-torangeset-at-the-ends-of-a-domain),
  [`ToInt32Set()` and its siblings](#check-a-final-select-of-toint32set-and-its-siblings), and
  [`Any`, `All` and `Count` over a set's elements](#check-questions-about-a-sets-elements-in-a-final-select).
- **A `Float32Range.Length` compared with a `double` `NaN`.** On 10.x the query threw
  `InvalidOperationException`, so only the exception changes
  ([details](#check-float32rangelength-compared-with-a-double-nan)).
- **A number too large in a literal.** It throws `LiteralFormatException`, a `FormatException`
  ([details](#catch-formatexception-for-a-number-too-large-in-a-literal)).
- **EF Core: a part of a date or time read from a bound at a date extreme.** `UpperBound()!.Value.Month`
  of a range ending on `DateOnly.MaxValue` matches as in memory, where 10.x matched no row, and `Year`
  no longer fails the query
  ([details](#check-date-parts-of-bounds-at-the-date-extremes-in-queries)).
- **EF Core: `ToString()` or a time zone change of a bound inside a nested projection.** In the result
  selector of `GroupBy`, after `DefaultIfEmpty()` or `Distinct()` and in a few more shapes it runs as
  SQL, where 10.x computed it in memory
  ([details](#check-text-and-time-zone-changes-of-bounds-in-nested-projections)).
- **EF Core: a `DateTime` column with a time zone, compared with a `DateTimeSet` or a bound of a
  `DateTimeRange`.** It is converted in UTC, where 10.7.0 used the session's time zone
  ([details](#check-datetime-columns-with-a-time-zone-compared-with-clock-times)).
- **EF Core: a step of days or months from a bound, or into a range, in a session outside UTC.** It is made
  in UTC, where 10.7.0 made it on the session's clock
  ([details](#check-steps-of-days-or-months-in-sessions-outside-utc)).

If you upgrade from an earlier 10.x, also read the "Changed answers" sections of the releases after
yours.

### If you implement `IRangeFactory` yourself

Implementing the range interfaces outside this library has never been supported. If you do anyway,
add two methods. `IRangeFactory<TRange, T>` now extends `ISpanFormattable` and `IUtf8SpanFormattable`,
with no default, so your type needs both `TryFormat` methods. Write the text your `ToString(format,
provider)` returns, and return `false` when it doesn't fit:

```csharp
public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
{
    var text = ToString(format.IsEmpty ? null : format.ToString(), provider);
    charsWritten = text.TryCopyTo(destination) ? text.Length : 0;
    return charsWritten == text.Length;
}
```

The UTF-8 one is the same with `Utf8.FromUtf16`. `IRangeSetFactory` and `IValueSetFactory` gained the
same two, but no type outside this library can implement those.

### Rename `RangeSet<TRange, T>` to the range's own set type

```csharp
// 10.x
public RangeSet<DateRange, DateOnly> BlockedDays { get; set; } = RangeSet<DateRange, DateOnly>.Empty;

// 11.x
public DateRangeSet BlockedDays { get; set; } = DateRangeSet.Empty;
```

Each range type has its own range set type now, named after the range: `Int32RangeSet`,
`Int64RangeSet`, `DecimalRangeSet`, `Float64RangeSet`, `Float32RangeSet`, `DateRangeSet`,
`DateTimeRangeSet`, `DateTimeOffsetRangeSet` and `TimeRangeSet`, and in the NodaTime package
`LocalDateRangeSet`, `LocalDateTimeRangeSet`, `InstantRangeSet` and `YearMonthRangeSet`. The element
type was always fixed by the range type, so you no longer write it.

A search and replace with a regular expression renames almost everything:

| Find | Replace with |
|---|---|
| `RangeSet<(\w+)Range, [\w.]+>` | `$1RangeSet` |

Run it over your whole project. Your EF Core migrations and the model snapshot need no change. They
name the column's provider type, such as `NpgsqlRange<DateOnly>[]`, and never the set type, in seed
data too. The column types (`datemultirange`, `int4multirange`, …) are the same, so no new migration
follows from the rename. A compiled model does name the set type, so generate it again
(`dotnet ef dbcontext optimize`).

What a set does is unchanged: the methods and operators, the literal (`{[1,3],[5,7]}`), the JSON
text, the column type and the SQL of every query. `Union` and `Except` on two ranges return the new
type with no type argument written, and so does a collection expression.

The compiler shows you the rest:

- **`RangeSet.Create<TRange, T>(…)` is gone.** Call the set type's `From`, or write a collection
  expression.
- **Generic code over `RangeSet<TRange, T>` takes the set as a type parameter.** Add `TSet` with
  `where TSet : IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>`. A method that only reads a
  set can take `IRangeSet<TRange, T>` and needs no new parameter
  ([Write code that works for any range set](ranges.md#write-code-that-works-for-any-range-set)).
- **Generic code that calls `Union` or `Except` on two ranges** adds
  `IRangeSetProducer<TRange, T, TSet>` to the constraints of the range.
- **`RangeAgg` and `RangeIntersectAgg` over sets take one type argument.** If you named them, write
  `RangeAgg<DateRangeSet>()` where you wrote `RangeAgg<DateRange, DateOnly>()`. Without type
  arguments the call is the same.
- **`RangeSetJsonConverter` and `RangeSetTypeConverter` name the set type first.**
  `RangeSetJsonConverter<DateRange, DateOnly>` is `RangeSetJsonConverter<DateRangeSet, DateRange, DateOnly>`.
  The named converters, such as `DateRangeSetJsonConverter`, keep their names.
- **A source-generated JSON context names the new type.** Write
  `[JsonSerializable(typeof(DateRangeSet))]`. The generated property is then `DateRangeSet`, where
  it was `RangeSetDateRangeDateOnly`.
- **Reflection on `typeof(RangeSet<,>)` has nothing to match.** A range set type implements
  `IRangeSet<TRange, T>`, and a range type names its set in `IRangeSetProducer<TRange, T, TSet>`.

Good to know:

- **An error message names the set type.** A JSON read that fails says
  `Cannot parse '…' as DateRangeSet.`, where it said `as RangeSet<DateRange, DateOnly>.`
- **Set operators in a generic EF Core query.** In a method that is generic over the set type, C#
  doesn't allow `|`, `&` and `-` inside a query (CS8927). Call `Union`, `Intersect` and `Except`
  there. Code that names a set type is unaffected.
- **Sharing code with a 10.x project.** Give the 10.x side the new name with an alias:
  `using DateRangeSet = CodoMetis.ValueRanges.RangeSet<CodoMetis.ValueRanges.DateRange, System.DateOnly>;`

### End date ranges before the last day when infinity conversions are off

This applies only if you set `Npgsql.DisableDateTimeInfinityConversions`. `SaveChanges` and
`ExecuteUpdate` now throw `InvalidOperationException` when you write a `DateRange`, `LocalDateRange` or
`YearMonthRange` whose inclusive end is the last day its type holds, or a range set holding one. A type
of your own that a value converter stores as one of them, or as Npgsql's `NpgsqlRange<DateOnly>`, is
refused as well. So is an `NpgsqlRange<DateOnly>` that starts after the last day, `(9999-12-31,)`, which
PostgreSQL stores as `[10000-01-01,)`. The same goes for each range of an array, a `daterange[]` column,
and where `ExecuteUpdate` copies the array from another column, the statement fails when it runs:

```csharp
db.Add(new Booking { Period = DateRange.CreateFinite(start, DateOnly.MaxValue, true, true) });
await db.SaveChangesAsync();   // 10.x: saved, and the row never loaded again; 11.0.0: throws

var period = DateRange.CreateFinite(start, DateOnly.MaxValue, true, true);
await db.Bookings.Where(b => b.Id == id)
    .ExecuteUpdateAsync(s => s.SetProperty(b => b.Period, period));   // 11.0.0: throws, the row is unchanged
```

`ExecuteUpdate` checks a value you pass or inline with `EF.Constant`, also for a property inside a JSON
column and anywhere else in the setter where it is written as it is, such as behind a condition
(`r => r.Id > 0 ? period : r.Period`) or in `r => r.Blocked.Union(period)`. As an operand of
`Intersect`, as what `Except` takes away, or inside a `Count`, it isn't written, and the statement runs
as it did in 10.x. A value it computes in SQL from other columns, such as
`DateRange.CreateFinite(b.From, b.To, true, true)`, is tested when the statement runs. If it ends on
the last day, the statement fails (`PostgresException`, `22P02`) and the row stays as it was. So does a
range it computes that starts after the last day, and so does a range that ends past the last day in a
property inside a JSON column, copied into another one or inside a whole document copied, which 10.x
and the 11.0.0 previews wrote. That includes a column declared `json` and a JSON column filled from
part of another, as in `SetProperty(x => x.R.Doc, x => x.Other.Outer.Inner)`. A part written into a
document that is `NULL`, or below a key the document doesn't hold as an object, never reaches the row,
so the statement runs. With `b.Last` holding 9999-12-31, both of these
store `[10000-01-01,)` in 10.x and in the 11.0.0 previews, and fail in 11.0.0:

```csharp
await db.Bookings.ExecuteUpdateAsync(s => s.SetProperty(b => b.Period, b => DateRange.CreateUnboundedEnd(b.Last, false)));
await db.Bookings.ExecuteUpdateAsync(s => s.SetProperty(b => b.Blocked, b => b.Blocked.Except(DateRange.CreateFinite(start, b.Last, true, true))));
```

In memory, the first is empty, and the second is what `Blocked` holds before `start`.

PostgreSQL stores such a range past 9999-12-31, and no .NET date type holds a later date, so the row
was saved and every read of it threw. End the range exclusively on the last day,
`DateRange.CreateFinite(start, DateOnly.MaxValue, endInclusive: false)`, or leave its end open,
`DateRange.CreateUnboundedEnd(start)`.

A row already stored that way still doesn't load. This statement rewrites a `daterange` column. It keeps
what lies before the last day, gives a range that holds the last day an open end, and drops what lies
after it:

```sql
UPDATE bookings
SET period = period * '(,9999-12-31)'::daterange
    + CASE WHEN period @> '9999-12-31'::date THEN '[9999-12-31,)'::daterange ELSE 'empty' END
WHERE upper(period) > '9999-12-31' OR (period && '(9999-12-31,)'::daterange AND NOT period @> '9999-12-31'::date);
```

- **Run it for every `daterange` column that holds a `DateRange`, `LocalDateRange` or
  `YearMonthRange`.** Replace `bookings` and `period` with your table and column.
- **Check first whether you have such rows.** Run the statement's `WHERE` clause in a
  `SELECT count(*)`. It is the test `ExecuteUpdate` now makes, so it finds every row that holds a
  date past the last day. In a column it also finds a range bounded at `infinity`, such as
  `[2026-01-01,infinity)`, which doesn't load either while the conversions are off. The statement
  rewrites that one the same way, to `[2026-01-01,)`.
- **What you get is what memory had, or the open end.** `[10000-01-01,)` becomes `empty`, and
  `[2026-01-01,10000-01-01)`, stored for `[2026-01-01,9999-12-31]`, becomes `[2026-01-01,)`.

A range set column takes the same statement with multirange literals:

```sql
UPDATE bookings
SET blocked = blocked * '{(,9999-12-31)}'::datemultirange
    + CASE WHEN blocked @> '9999-12-31'::date THEN '{[9999-12-31,)}'::datemultirange ELSE '{}' END
WHERE upper(blocked) > '9999-12-31' OR (blocked && '(9999-12-31,)'::daterange AND NOT blocked @> '9999-12-31'::date);
```

`{[2026-01-01,2026-01-08),[10000-01-01,)}` becomes `{[2026-01-01,2026-01-08)}`, which is what memory had.

A range or range set inside a JSON column was stored the same way. These rewrite the
`DateRange` property `Period` and the `DateRangeSet` property `Blocked` of the JSON column `doc`, and
do the same for a `LocalDateRange` and a `LocalDateRangeSet`:

```sql
UPDATE bookings
SET doc = jsonb_set(doc, '{Period}', to_jsonb(((doc #>> '{Period}')::daterange * '(,9999-12-31)'::daterange
    + CASE WHEN (doc #>> '{Period}')::daterange @> '9999-12-31'::date THEN '[9999-12-31,)'::daterange ELSE 'empty' END)::text))
WHERE CASE WHEN doc #>> '{Period}' ~ '[0-9]{5}'
      THEN upper((doc #>> '{Period}')::daterange) > '9999-12-31'
        OR ((doc #>> '{Period}')::daterange && '(9999-12-31,)'::daterange AND NOT (doc #>> '{Period}')::daterange @> '9999-12-31'::date)
      ELSE false END;
```

```sql
UPDATE bookings
SET doc = jsonb_set(doc, '{Blocked}', to_jsonb(((doc #>> '{Blocked}')::datemultirange * '{(,9999-12-31)}'::datemultirange
    + CASE WHEN (doc #>> '{Blocked}')::datemultirange @> '9999-12-31'::date THEN '{[9999-12-31,)}'::datemultirange ELSE '{}' END)::text))
WHERE CASE WHEN doc #>> '{Blocked}' ~ '[0-9]{5}'
      THEN upper((doc #>> '{Blocked}')::datemultirange) > '9999-12-31'
        OR ((doc #>> '{Blocked}')::datemultirange && '(9999-12-31,)'::daterange AND NOT (doc #>> '{Blocked}')::datemultirange @> '9999-12-31'::date)
      ELSE false END;
```

A `YearMonthRange` and a `YearMonthRangeSet` are written into a document as dates too. These rewrite
the properties `Month` and `Months`:

```sql
UPDATE bookings
SET doc = jsonb_set(doc, '{Month}', to_jsonb(((doc #>> '{Month}')::daterange * '(,9999-12-31)'::daterange
    + CASE WHEN (doc #>> '{Month}')::daterange @> '9999-12-31'::date THEN '[9999-12-31,)'::daterange ELSE 'empty' END)::text))
WHERE CASE WHEN doc #>> '{Month}' ~ '[0-9]{5}|infinity\)'
      THEN upper((doc #>> '{Month}')::daterange) > '9999-12-31'
        OR ((doc #>> '{Month}')::daterange && '(9999-12-31,)'::daterange AND NOT (doc #>> '{Month}')::daterange @> '9999-12-31'::date)
      ELSE false END;
```

```sql
UPDATE bookings
SET doc = jsonb_set(doc, '{Months}', to_jsonb(((doc #>> '{Months}')::datemultirange * '{(,9999-12-31)}'::datemultirange
    + CASE WHEN (doc #>> '{Months}')::datemultirange @> '9999-12-31'::date THEN '{[9999-12-31,)}'::datemultirange ELSE '{}' END)::text))
WHERE CASE WHEN doc #>> '{Months}' ~ '[0-9]{5}|infinity\)'
      THEN upper((doc #>> '{Months}')::datemultirange) > '9999-12-31'
        OR ((doc #>> '{Months}')::datemultirange && '(9999-12-31,)'::daterange AND NOT (doc #>> '{Months}')::datemultirange @> '9999-12-31'::date)
      ELSE false END;
```

- **For a JSON column, run `SET DateStyle = 'ISO';` first.** Its statements write the new text with
  `::text`, and PostgreSQL prints a date in the session's `DateStyle`. Under `German, DMY` they write
  `[01.01.2026,)` or `[01.01.2026,infinity]`, which doesn't load. The text they read is ISO, so the
  `SET` changes only what they write. A document that holds a non-ISO date needs
  [its own repair](#check-ranges-executeupdate-wrote-into-a-json-column-under-another-datestyle) first.
- **Run them for every date range and range set property of every JSON column.** Replace `bookings`,
  `doc` and the property with your table, column and property. For a nested property, write its path,
  such as `'{Stay,Period}'`, in every place.
- **A document that loads is left alone.** The statements look at the document's text before they
  read it as a range. The library writes an inclusive last day as `[2026-01-01,9999-12-31]`, which
  PostgreSQL reads as ending on 10000-01-01, and while the conversions are on it writes the last day
  as `infinity`. Both load. Only PostgreSQL writes a year of five digits into a document. A month
  range that ends at `infinity)` doesn't load either, so the month statements take that too.
- **A document without the property, or with `null` there, is left alone,** and so is one that holds
  a year before 1, such as `[9999-01-01 BC,2026-01-01]` for `LocalDate.MinIsoValue`, which PostgreSQL
  can't read as a date.

### End date ranges a statement computes before the last day

This applies while Npgsql's infinity conversions are on, which is the default. A date you pass is
sent as `infinity` when it is the last day, and a range that ends on it is stored as
`[2026-01-01,infinity]` and loads. A date the statement computes is not sent. It is a date like any
other, and PostgreSQL stores an inclusive end on 9999-12-31 as the day after it, `10000-01-01`, which no
.NET date type holds. `ExecuteUpdate` now fails (`PostgresException`, `22P02`) when it would store such a
`DateRange`, `LocalDateRange` or range set, in a column or in a property inside a JSON column, and the row
stays as it was. 10.x and the 11.0.0 previews stored it, and every read of the row threw:

```csharp
// b.Last holds 9999-12-30
await db.Bookings.ExecuteUpdateAsync(s => s.SetProperty(
    b => b.Period, b => DateRange.CreateFinite(b.Start, b.Last.AddDays(1), true, true)));   // 11.0.0: fails
```

So does a range that starts after the last day, such as `DateRange.CreateUnboundedEnd(b.Last.AddDays(1), false)`,
and a range built from a date column that another tool filled with `'9999-12-31'` rather than
`infinity`. In memory the first is `[2026-01-01,9999-12-31]`. To store that, pass the last day as a
value, `DateRange.CreateFinite(b.Start, DateOnly.MaxValue, true, true)`, or leave the end open,
`DateRange.CreateUnboundedEnd(b.Start)`. An exclusive end on a computed 9999-12-31 is written as before,
and so is everything that loads.

A type of your own that a value converter stores as Npgsql's `NpgsqlRange<DateTime>` in a `daterange`
column is checked as well, by `SaveChanges` too. Npgsql sends `DateTime.MaxValue` as `infinity`, but
midnight on 9999-12-31 as that day. An inclusive end there now throws `InvalidOperationException`.

A row already stored that way doesn't load. This statement gives it what memory had: it keeps what lies
before the last day, ends a range that holds the last day at `infinity`, as the library stores the last
day, and drops what lies after it:

```sql
UPDATE bookings
SET period = period * '(,9999-12-31)'::daterange
    + CASE WHEN period @> '9999-12-31'::date THEN '[9999-12-31,infinity]'::daterange ELSE 'empty' END
WHERE period && '[9999-12-31,infinity)'::daterange AND NOT period @> '[9999-12-31,infinity)'::daterange;
```

A range set column takes the same statement with multirange literals, and a property inside a JSON
column is rewritten where its text holds a year of five digits, which only PostgreSQL writes there:

```sql
UPDATE bookings
SET blocked = blocked * '{(,9999-12-31)}'::datemultirange
    + CASE WHEN blocked @> '9999-12-31'::date THEN '{[9999-12-31,infinity]}'::datemultirange ELSE '{}' END
    + CASE WHEN blocked @> 'infinity'::date AND NOT blocked @> '[10000-01-01,infinity)'::daterange
           THEN '{[infinity,infinity]}'::datemultirange ELSE '{}' END
WHERE blocked && '[9999-12-31,infinity)'::daterange AND NOT blocked @> '[9999-12-31,infinity)'::daterange;
```

```sql
UPDATE bookings
SET doc = jsonb_set(doc, '{Period}', to_jsonb(((doc #>> '{Period}')::daterange * '(,9999-12-31)'::daterange
    + CASE WHEN (doc #>> '{Period}')::daterange @> '9999-12-31'::date THEN '[9999-12-31,infinity]'::daterange ELSE 'empty' END)::text))
WHERE CASE WHEN doc #>> '{Period}' ~ '[0-9]{5}'
      THEN (doc #>> '{Period}')::daterange && '[9999-12-31,infinity)'::daterange
       AND NOT (doc #>> '{Period}')::daterange @> '[9999-12-31,infinity)'::daterange
      ELSE false END;
```

- **For a JSON column, run `SET DateStyle = 'ISO';` first.** Its statements write the new text with
  `::text`, and PostgreSQL prints a date in the session's `DateStyle`. Under `German, DMY` they write
  `[01.01.2026,)` or `[01.01.2026,infinity]`, which doesn't load. The text they read is ISO, so the
  `SET` changes only what they write. A document that holds a non-ISO date needs
  [its own repair](#check-ranges-executeupdate-wrote-into-a-json-column-under-another-datestyle) first.
- **Run them for every `daterange` and `datemultirange` column, and every date range property of a
  JSON column, that holds a `DateRange`, `LocalDateRange` or a range set of them.** Replace `bookings`,
  `period`, `blocked`, `doc` and `Period` with your names. The `WHERE` clause of the first two is the test
  `ExecuteUpdate` now makes. A range that ends at `infinity` or has an open end loads and is left alone.
  For a range set property of a JSON column, write `datemultirange` and the literals of the second.
- **What you get is what memory had.** `[2026-01-01,10000-01-01)` becomes `[2026-01-01,infinity]`,
  which loads as `[2026-01-01,9999-12-31]`, and `[10000-01-01,)` becomes `empty`. A range set keeps a
  last range of `[infinity,infinity]`, the last day as the library stores it.

### Start date ranges a statement computes on 0001-01-01 or later

PostgreSQL's dates go back to 4713 BC, and `DateOnly` starts in year 1. `ExecuteUpdate` now fails
(`PostgresException`, `22P02`) when a `DateRange` or `DateRangeSet` it computes or copies has a bound
before 0001-01-01, and the row stays as it was. 10.x and the 11.0.0 previews stored it, and every read of
the row threw:

```csharp
// b.Day holds 0001-01-02
await db.Bookings.ExecuteUpdateAsync(s => s.SetProperty(
    b => b.Period, b => DateRange.CreateUnboundedEnd(b.Day.AddDays(-2))));   // 11.0.0: fails
```

It applies to a column, an array and a property inside a JSON column, with the infinity conversions on
or off. A `LocalDateRange` holds those dates and is written as before. A row already stored that way
doesn't load. This statement cuts its range at 0001-01-01, and leaves a range that loads alone:

```sql
UPDATE bookings
SET period = period * '[0001-01-01,)'::daterange
WHERE period && '(-infinity,0001-01-01)'::daterange AND NOT period @> '(-infinity,0001-01-01)'::daterange;
```

### Check `ExecuteUpdate` setters that can write `null` into a range inside a JSON column

This applies only if you set a range or range set inside a JSON column (`ToJson()`) with
`ExecuteUpdate`, the property isn't nullable, and the value can be `null` on some row. That is a
`null` behind a condition, a nullable column, a nullable property of a document, a property inside a
nullable part of a document or inside a nullable JSON column, or a subquery that may find no row:

```csharp
db.Contracts.ExecuteUpdate(s => s.SetProperty(
    c => c.Terms.Period,
    c => c.Cancelled ? null! : c.Terms.Period));

db.Contracts.ExecuteUpdate(s => s.SetProperty(
    c => c.Terms.Period,
    c => c.RenewedPeriod!));          // RenewedPeriod is a nullable column
```

Both calls now throw `InvalidOperationException`, naming the property. On Npgsql's provider 10.0.3 and
later they wrote JSON `null` on the rows where the value was `null`, and those rows no longer loaded. On
10.0.0 to 10.0.2 PostgreSQL set the whole document to `NULL`, which a required column refused (`23502`).

Write a value on every row, or make the property nullable. A nullable property still takes the
`null`.

| The value | Write instead |
|---|---|
| `c.Cancelled ? null! : c.Terms.Period` | a value on every branch, such as `DateRange.Empty` |
| `c.RenewedPeriod!`, a nullable column or property | `c.RenewedPeriod ?? DateRange.Empty` |
| `c.Renewal!.Period`, where `Renewal` is a nullable part of the document | `c.Renewal!.Period ?? DateRange.Empty` |
| a subquery ending in `FirstOrDefault()` | the subquery, then `?? DateRange.Empty` |

The check reads the model, not the rows, so a nullable column is refused even where every row holds a
value. A value set copied from a nullable property of a document is refused the same way.

Rows an earlier release wrote this way hold JSON `null` in the property. Find them with a query on the
document, such as `WHERE jsonb_typeof("Terms" -> 'Period') = 'null'`, and write a range literal back:

```sql
UPDATE "Contracts" SET "Terms" = jsonb_set("Terms", '{Period}', '"empty"')
WHERE jsonb_typeof("Terms" -> 'Period') = 'null';
```

For a range set, the empty value is `'"{}"'`.

### Check ranges `ExecuteUpdate` wrote into a JSON column under another `DateStyle`

This applies only if you set a range or range set inside a JSON column (`ToJson()`) with
`ExecuteUpdate`, and your database or role declares output settings of its own, such as:

```sql
ALTER DATABASE app SET DateStyle = 'German, DMY';
```

Npgsql sends none of these settings, so every connection gets them. Until 11.0.0 `ExecuteUpdate`
wrote the range as PostgreSQL printed it under them:

| The setting | What was stored | What happened |
|---|---|---|
| `DateStyle` other than `ISO` (`German`, `SQL`, `Postgres`) | `[02.01.2026,05.03.2026)` | the row no longer loaded (`LiteralFormatException`), and another session read other dates |
| `TimeZone` other than UTC | `["2026-01-02 10:00:00+01",…)` | the same instants with other offsets; the row loaded |
| `extra_float_digits` below 1 | `[0.3,3.33333333333333e+299)` | the row loaded as other numbers |

Now a date or timestamp range is stored as PostgreSQL prints it under `DateStyle = ISO` and
`TimeZone = UTC`, whatever the connection's own settings are. A float range or range set fails
(`PostgresException`, `22P02`) while `extra_float_digits` is below 1, but only where one of its
bounds would be printed as another number. Set `extra_float_digits` to 1 or more for that
connection, or write the value with `SaveChanges`.

Rows written the old way under another `DateStyle` don't load. You can repair a date range with
this statement. It finds the documents whose `Period` holds a non-ISO date and writes each bound as
ISO text:

```sql
UPDATE "Contracts" AS c SET "Terms" = jsonb_set(c."Terms", '{Period}', to_jsonb(concat(
    CASE WHEN lower_inc(p) THEN '[' ELSE '(' END,
    CASE WHEN to_jsonb(lower(p)) #>> '{}' LIKE '% %' THEN concat('"', to_jsonb(lower(p)) #>> '{}', '"')
         ELSE to_jsonb(lower(p)) #>> '{}' END, ',',
    CASE WHEN to_jsonb(upper(p)) #>> '{}' LIKE '% %' THEN concat('"', to_jsonb(upper(p)) #>> '{}', '"')
         ELSE to_jsonb(upper(p)) #>> '{}' END,
    CASE WHEN upper_inc(p) THEN ']' ELSE ')' END)))
FROM (SELECT "Id", ("Terms" ->> 'Period')::daterange AS p FROM "Contracts"
      WHERE "Terms" ->> 'Period' ~ '(^|[[(,"])[0-9]{2}[./-]|[A-Z][a-z]{2} ') AS old
WHERE c."Id" = old."Id";
```

The cast reads the stored text in the order the session's `DateStyle` names, so run the statement
after the `SET` for the `DateStyle` that wrote the rows:

| Rows written under | Run first |
|---|---|
| `German, DMY`, `German, MDY`, `German, YMD`, `SQL, DMY`, `Postgres, DMY` | `SET DateStyle = 'ISO, DMY';` |
| `SQL, MDY`, `SQL, YMD`, `Postgres, MDY`, `Postgres, YMD` | `SET DateStyle = 'ISO, MDY';` |

`German` prints the day first whatever order it names, and `SQL` and `Postgres` print it first only
under `DMY`. Read under the other order, `02.01.2026` becomes the first of February without an
error. `to_jsonb` of a single date prints ISO under every `DateStyle`.

For a timestamp range, or a range set, write the value again from its source with `SaveChanges` or
`ExecuteUpdate`. A float value stored rounded can't be repaired from the document either: write it
again from its source.

### Recompile calls to `RangeAgg` and `RangeIntersectAgg` over ranges

`RangeAgg()` and `RangeIntersectAgg()` over a sequence of ranges were one overload per range type:
nine in `RangeAggregateExtensions` and four more in `NodaTimeRangeAggregateExtensions`. Now each is
one generic method in `RangeAggregateExtensions`, for every range type, the NodaTime ones included.
`NodaTimeRangeAggregateExtensions` is gone.

```csharp
// 10.x, and 11.0.0: the same source
Int32RangeSet     taken  = bookings.Select(b => b.Seats).RangeAgg();
LocalDateRange?   common = stays.Select(s => s.Period).RangeIntersectAgg();
```

- **A call like the one above compiles as it is.** The compiler infers the range, element and set
  types from the source. An assembly compiled against 10.x that calls one of the old overloads
  throws `MissingMethodException` until you recompile it.
- **The source may hold `null`**, from a nullable property, without a warning. The aggregates skip a
  `null` range, as they did; the old overloads declared a non-nullable source, so the same call raised
  `CS8620`.
- **A call that named the class**, `NodaTimeRangeAggregateExtensions.RangeAgg(ranges)`, names
  `RangeAggregateExtensions` instead. A call with explicit type arguments writes all three:
  `RangeAgg<DateRange, DateOnly, DateRangeSet>(ranges)`.
- **EF Core translates them as before**, to `range_agg` and `range_intersect_agg`.

### Remove the last arm of a switch that also handles `null`

Every range type is now a `closed` record, a C# 15 feature. The compiler knows the five kinds
(`Finite`, `UnboundedStart`, `UnboundedEnd`, `Infinity`, `EmptyRange`) are all there are, so a
switch expression over them is complete with five arms.

A last arm that throws, which you needed before, still compiles in most switches. It stops compiling
in one: a switch that has a `null` arm as well. The five kinds and `null` leave nothing for the
last arm, and the compiler rejects it (`CS8510`, "The pattern is unreachable").

```csharp
// Before 11.0.0
static string? CheckStay(DateRange? stay) => stay switch
{
    null                    => "Give the stay.",
    DateRange.Finite        => null,
    DateRange.EmptyRange    => "The stay has no nights.",
    DateRange.UnboundedStart or DateRange.UnboundedEnd or DateRange.Infinity
                            => "The stay needs a first and a last night.",
    _                       => throw new UnreachableException(),   // CS8510 in 11.0.0
};

// 11.0.0: remove the last arm
static string? CheckStay(DateRange? stay) => stay switch
{
    null                    => "Give the stay.",
    DateRange.Finite        => null,
    DateRange.EmptyRange    => "The stay has no nights.",
    DateRange.UnboundedStart or DateRange.UnboundedEnd or DateRange.Infinity
                            => "The stay needs a first and a last night.",
};
```

- **Build, and fix each `CS8510` the compiler reports.** It names the line of the arm to remove.
- **Your other switches keep compiling.** Without a `null` arm, a `_` arm takes `null` as far as
  the compiler can tell, so it stays valid. You can remove it there too, and the compiler then
  warns `CS8509` when a kind is missing.
- **A record derived from a range type no longer compiles** (`CS9382`). Since 10.0.0 constructing
  one threw `InvalidOperationException`.
- **Nothing changes at C# 14 or lower.** A project that sets `LangVersion` below 15 compiles as
  before: five arms warn `CS8509`, and the last arm stays
  ([The compiler checks that your switch is complete](ranges.md#the-compiler-checks-that-your-switch-is-complete)).

### Check bound comparisons with `null` in queries

Check EF Core queries that call `LowerBound()` or `UpperBound()` on a range or range set column and
then test the result for `null`. That covers `== null`, `!= null`, `HasValue` and `??` with a
fallback, in a filter or a projection. It also covers a filter on a bound you projected first, which
is what a data grid sends for a "blank" filter.

PostgreSQL's `lower` and `upper` return `NULL` for an empty range and for an unbounded side. The
in-memory methods return `null` for the same values. Before 10.2.0, the EF Core package declared
that a bound is `NULL` only when the column is, and EF Core simplified the query on that basis. On a
required column:

| Query | Before 10.2.0 | Now |
|---|---|---|
| `Where(r => r.Period.LowerBound() == null)` | no rows | the empty rows and the rows with no lower bound |
| `Where(r => r.Period.UpperBound() != null)`, or `HasValue` | every row | the rows with an upper bound |
| `Where(r => (r.Period.UpperBound() ?? DateOnly.MaxValue) >= day)` | the empty rows and the rows with no upper bound are missing | those rows match through the fallback |
| `Select(r => r.Period.UpperBound() ?? DateOnly.MaxValue)` | throws (`InvalidOperationException`) at an empty row or a row with no upper bound | returns the fallback for it |
| `Select(r => new { To = r.Period.UpperBound() }).Where(x => x.To == null)` | no rows | the empty rows and the rows with no upper bound |

On a nullable column, `LowerBound() == null` ran as the column's own `IS NULL`. It found the `NULL`
rows and missed the empty and unbounded ones.

This holds for every range type and every range set: the .NET and NodaTime ranges, `TimeRange`, the
float ranges and `YearMonthRange`. Code that runs in memory is unchanged.

- **Search your queries for `LowerBound()` and `UpperBound()`.** Each one followed by `== null`,
  `!= null`, `HasValue` or `??` now returns the rows the same code returns in memory.
- **Keep or drop the workarounds you wrote for it.** A query that adds `IsEmpty()`,
  `IsUnboundedStart()` or `IsUnboundedEnd()` beside the `null` test returns the same rows as before,
  so the extra test is now optional.
- **Check reports built on the old rows.** On a required column, a count of rows with no end date
  was 0, and a filter on a date with a `??` fallback left out every open-ended row.

### Check `RangeAgg` and `RangeIntersectAgg` over `null` ranges

Check code that aggregates ranges in memory from a source that can hold `null`: the values of a
nullable property, or query results you load first and aggregate afterwards.

PostgreSQL's `range_agg` and `range_intersect_agg` skip a `NULL` row, so a `GroupBy` over a
nullable column aggregates the ranges it has. Before 10.2.0 the in-memory versions didn't. With `a`
as `[1,10]` and `b` as `[5,25]`:

| Sequence | Before 10.2.0 | Now |
|---|---|---|
| `[a, b, null].RangeIntersectAgg()` | `empty` | `[5,10]` |
| `[null, a, b].RangeIntersectAgg()` | `[5,10]` | `[5,10]` |
| `[(,), null].RangeIntersectAgg()` | throws `NullReferenceException` | `(,)` |
| `[a, null].RangeAgg()` | throws `InvalidOperationException` | `{[1,10]}` |
| `[null].RangeAgg()` | a set holding `null`: `Count` is 1, `IsEmpty()` is `false` | `{}` |

Over sets, a `null` set made `RangeAgg()` throw `NullReferenceException`, and `RangeIntersectAgg()`
too when it came after another set. Now it is skipped. This holds for every range type, the NodaTime
ones included. Queries are unchanged, because the database already skipped NULL rows.

- **Search for `RangeIntersectAgg()` over a sequence that can hold `null`.** A `!` in
  `rows.Select(r => r.Period!).RangeIntersectAgg()` often marks the place: it silenced the nullable
  warning for a property that can be `null`.
- **Remove a `Where(r => r.Period != null)` you added before aggregating, if you like.** The answer is
  the same with or without it.
- **A group of nothing but `null` still differs from the database.** In memory `RangeAgg()` returns
  the empty set, where the query returns `null`, as for zero rows
  ([Read bounds, merge ranges and aggregate](efcore.md#read-bounds-merge-ranges-and-aggregate)).

### Keep `null` out of a range set

Check code that builds a range set from ranges that can be `null`: a set type's `From`, or a
collection expression such as `[a, b]`.

Before 10.2.0, a `null` range went into the set. `Int32RangeSet.From([null])` had a
`Count` of 1, `IsEmpty()` returned `false`, and the first `Contains` threw `NullReferenceException`.
With two or more ranges, `From` threw `InvalidOperationException` while sorting them, and next to
`(,)` the `null` was ignored. Now each of these throws `ArgumentException`, wherever the `null`
stands. `Union` and `Except` called on a `null` range threw or built such a set, and they throw now
too.

- **Filter before you build the set** if `null` means "no range" in your data:
  `DateRangeSet.From(periods.OfType<DateRange>())` leaves the `null` ranges out.
- **Aggregate with `RangeAgg()`** if you collect ranges from a nullable column. It skips `null`, as
  PostgreSQL's `range_agg` does ([details](#check-rangeagg-and-rangeintersectagg-over-null-ranges)).

### Check predicates over a `null` range or a NULL column

Check code that calls a predicate such as `Contains`, `Overlaps` or `IsEmpty()` on a range or set that
can be `null`, in memory or in a query over a nullable column.

The rule is the one EF Core uses for its own types. A predicate with a `null` range or set on either
side is `false`, and its negation `true`. EF Core writes `!b.Name.StartsWith("a")` so that it keeps
the rows whose `Name` is NULL, and the range predicates now do the same.

In memory, most predicates already returned `false` for a `null` range, but not all. With `nothing`
as a `null` `DateRange`:

| Call | Before 10.2.0 | Now |
|---|---|---|
| `nothing.Contains(DateRange.Empty)` | `true` | `false` |
| `nothing.IsContainedBy(DateRange.Infinite)` | `true` | `false` |
| `DateRange.Infinite.Contains(nothing)` | `true` | `false` |
| `nothing.Contains(day)` | throws `NullReferenceException` | `false` |
| `range.Overlaps(nullSet)`, `set.Contains(nothing)` | throws `NullReferenceException`, or `true` | `false` |

In a query over a nullable column, a predicate over a NULL value was NULL. A filter dropped the row
whether the predicate was negated or not, and a projected predicate threw when it read the NULL:

| Query on a nullable `DateRange? Period` | Before 10.2.0 | Now |
|---|---|---|
| `Where(b => !b.Period!.Overlaps(p))` | the NULL rows are missing | the NULL rows are included |
| `Where(b => b.Period!.Overlaps(p))` | no NULL rows | no NULL rows |
| `Select(b => b.Period!.IsEmpty())` | throws (`InvalidOperationException`) at a NULL row | `false` for it |
| `Where(b => !b.Tags!.Contains("x"))` on a nullable value set | the NULL rows are missing | the NULL rows are included |
| `Where(b => !b.Period.Contains(b.Visit!.On))`, for a booking without a visit | the row is missing | the row is included |
| `Select(b => b.Period.Contains(b.Day!.Value))` on a nullable `DateOnly? Day` | throws (`InvalidOperationException`) at a NULL `Day` | `false` for it |
| `Where(b => DateRange.CreateUnboundedEnd(b.Visit!.From).Contains(v))`, for a booking without a visit | the row is included: the range was `(,)` | the row is missing: the range is NULL |

The same goes for the element `Contains(T)` looks for, when it is NULL: a required column of a
missing child in an outer join, or a nullable column read with `.Value`. The SQL of a required
column doesn't change. A nullable one gets `b."Period" IS NULL OR NOT (…)` under a negation. A
range factory over a NULL element is NULL, where it built `empty` (`CreateFinite`) or `(,)`.

- **Search for negated predicates over a nullable column.** A `!` that silenced the nullable warning,
  as in `!b.Period!.Overlaps(p)`, often marks the place.
- **Say "has a period and doesn't overlap" when that is what you mean.** Write
  `Where(b => b.Period != null && !b.Period.Overlaps(p))`. It selects the rows the negated predicate
  selected before.
- **`CompareTo` and `==` keep their own rules for a NULL column** ([Sort ranges](ranges.md#sort-ranges)).
- **Value sets still throw in memory for a `null` set.** Only the query changes for them.

### Guard the combining methods against a `null` range

Check code that calls `Intersect`, `Gap`, `Merge`, `Union` or `Except` with a range that can be
`null`, either the range you call it on or the range you pass. They now throw
`ArgumentNullException`. So do a range set's `Union`, `Intersect`, `Except` and `Gaps(window)` and
its operators `|`, `&` and `-`, for a `null` range or set you pass.

Before, the result depended on the method and on the other range. With `nothing` as a `null`
`DateRange` and `week` as a bounded one:

| Call | Before 11.0.0 | Now |
|---|---|---|
| `nothing.Intersect(week)`, `week.Intersect(nothing)` | `empty` | throws `ArgumentNullException` |
| `nothing.Gap(DateRange.Empty)`, `DateRange.Empty.Gap(nothing)` | `empty` | throws `ArgumentNullException` |
| `nothing.Merge(DateRange.Infinite)`, `DateRange.Infinite.Merge(nothing)` | `(,)` | throws `ArgumentNullException` |
| `nothing.Merge(DateRange.Empty)` | `null` | throws `ArgumentNullException` |
| `week.Except(nothing)` | `{week}` | throws `ArgumentNullException` |
| `nothing.Merge(week)`, `nothing.Gap(week)`, `week.Union(nothing)` | throws `NullReferenceException` | throws `ArgumentNullException` |
| `nothing.Union(week)`, `nothing.Except(week)`, `set.Union(nothing)` | throws `ArgumentException` | throws `ArgumentNullException`, which is one |
| `set.Union(nullSet)`, `set \| nullSet` | throws `NullReferenceException` | throws `ArgumentNullException` |

A query is unchanged: over a NULL column these methods give NULL, as before. The answers that went
away were the ones that disagreed with it. `Where(b => b.Period!.Intersect(p) == DateRange.Empty)`
selected the NULL rows in memory and not in the database.

- **Search for these calls on a nullable range.** A `!` that silenced the nullable warning, as in
  `b.Period!.Intersect(p)`, often marks the place.
- **Check for `null` where a range can be missing.** Write
  `b.Period is null ? null : b.Period.Intersect(p)`, or filter the rows first with
  `Where(b => b.Period != null)`.
- **`Clamp` now returns `null` for a `null` range**, where it threw `NullReferenceException`.
  `LowerBound()` and `UpperBound()` already did.
- **This change is in 11.0.0 only.** On 10.x these calls keep the answers in the table.

### Check JSON for a property declared as a factory interface

A property declared as `IRangeFactory<TRange, T>` or `IValueSetFactory<TSet, T>` is now written as
the range's literal or the set's array:

```csharp
record Stay(IRangeFactory<DateRange, DateOnly> Period);

JsonSerializer.Serialize(new Stay(DateRange.CreateFinite(new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 5))));
// 10.x:    {"Period":{}}
// 11.0.0:  {"Period":"[2026-03-01,2026-03-05]"}
```

On 10.x the value was lost, with no error. Your JSON changes only where a property has one of
these two types, which is rare outside generic code.

- **Reading is unchanged.** Reading into such a property throws `NotSupportedException`, as it did
  and as it does for the other interfaces. Declare the concrete type to read
  ([Declare a range as `object`, a shape or an interface](serialization.md#declare-a-range-as-object-a-shape-or-an-interface)).
- **The new set interfaces are written the same way.** `IRangeSetOperations<TSet>` and
  `IRangeSetFactory<TSet, TRange, T>` write the set's literal.

### Rewrite stored string sets that are in the old order

`StringSet` and `StringSet<TElement>` now sort by Unicode code point. Before 11.0.0 they sorted with
`StringComparer.Ordinal`, which compares UTF-16 code units.

The two orders differ in one case only: between a character at or above U+10000, which UTF-16
writes as two code units (most emoji, and rarer scripts), and a character from U+E000 to U+FFFF
(the private use area, and forms such as the halfwidth `｡`). The old order put the first before the
second, and code point order puts it after. Strings without such a pair sort as before.

```csharp
var set = StringSet.From(["😀", "｡", "b", "a"]);
// 10.x:   {a,b,😀,｡}
// 11.0.0: {a,b,｡,😀}
```

What changes for a set that holds such a pair:

- **The order of `Values`, the indexer, the literal and the JSON array.** `Contains`, `Count`, `==`
  and the subset methods give the same answers, because they don't depend on the order.
- **A row stored by 10.x is in the old order.** Loading it sorts it, so your code sees the new
  order. In the database, `==` between that column and a set built in 11.0.0 is `false` until the
  row is rewritten, and so is `==` against the result of a `Union`, `Add`, `Intersect` or `Except`
  in a query, which is now sorted.

If a string set is a column default or seed data, add a migration first. A `StringSet` in
`HasDefaultValue` or `HasData` went into your migrations in the old order. Without a new migration,
every row that takes the column default is in the old order again after the `UPDATE` below, and `==`
is `false` for it, without an error. After you upgrade the packages, run:

```bash
dotnet ef migrations add StringSetCodePointOrder
```

Apply it before you run the `UPDATE`. It holds an `AlterColumn` that writes the default in the new
order, and an `UpdateData` for each seed row that holds such a pair. A row inserted with the default
before the migration is applied keeps the old order, and the `UPDATE` rewrites it.

`Migrate()` doesn't warn you that the migration is missing. `HasPendingModelChanges()` returns `true`,
so a test that calls it finds the change.

Then rewrite the rows once, after you deploy 11.0.0. This statement touches only the rows whose order
changes:

```sql
UPDATE bookings
SET tags = ARRAY(SELECT x FROM unnest(tags) AS u(x) ORDER BY convert_to(x, 'UTF8'))
WHERE tags <> ARRAY(SELECT x FROM unnest(tags) AS u(x) ORDER BY convert_to(x, 'UTF8'));
```

- **Run it for every `text[]` column that holds a `StringSet` or `StringSet<TElement>`.** Replace
  `bookings` and `tags` with your table and column.
- **Check first whether you have such rows.** Run the statement's `WHERE` clause in a
  `SELECT count(*)`. Most data has none.
- **A string set inside a JSON column is in the old order too.** See the next statement.
- **In a query, the set operations on text now give the sorted set.** `GroupBy`, `Distinct`,
  `OrderBy`, a `Union` of queries, `Contains` over a list of several sets and an `ExecuteUpdate`
  value threw over a text `Union`, `Add`, `Intersect` or `Except`, and now run
  ([Combine sets with `Union`](efcore.md#combine-sets-with-union)).

A string set inside a JSON column is stored as its literal, so a document 10.x wrote holds the old
order as well. Loading sorts it, and in the database `==` is `false` in the same way until the
document is rewritten. This statement rewrites the `Tags` property of a `jsonb` column `doc`, in the
documents whose order changes:

```sql
UPDATE bookings
SET doc = jsonb_set(doc, '{Tags}', to_jsonb(
    ARRAY(SELECT x FROM unnest((doc #>> '{Tags}')::text[]) AS u(x) ORDER BY convert_to(x, 'UTF8'))::text))
WHERE (doc #>> '{Tags}')::text[]
   <> ARRAY(SELECT x FROM unnest((doc #>> '{Tags}')::text[]) AS u(x) ORDER BY convert_to(x, 'UTF8'));
```

- **Run it for every string set property of a JSON column that holds one document.** Replace
  `bookings`, `doc` and `Tags` with your table, column and property. A column that holds a
  collection of documents needs [the statement below](#a-collection-of-documents).
- **For a nested property, write its path.** `'{Address,Tags}'` in all four places rewrites `Tags`
  inside `Address`.
- **A document without the property, or with `null` there, is left alone.**
- **Saving an entity rewrites the set in one case only.** A document mapped as a complex type is
  written whole when you change a property inside it, and its sets are then in the new order. A
  `text[]` column and a document mapped as an owned entity keep the old order, because EF Core
  writes only what changed.

#### A collection of documents

A `ComplexCollection(…, d => d.ToJson())` is stored as a JSON array, and `doc #>> '{Tags}'` of an
array is NULL. The statement above finds no row (`UPDATE 0`) and `==` stays `false` in the database.
This statement rewrites the `Tags` property of every element of the array in the `jsonb` column `doc`,
and keeps the order of the elements:

```sql
UPDATE bookings AS b
SET doc = (
    SELECT jsonb_agg(CASE WHEN jsonb_typeof(e.item -> 'Tags') = 'string'
        THEN jsonb_set(e.item, '{Tags}', to_jsonb(
            ARRAY(SELECT x FROM unnest((e.item ->> 'Tags')::text[]) AS u(x) ORDER BY convert_to(x, 'UTF8'))::text))
        ELSE e.item END ORDER BY e.ord)
    FROM jsonb_array_elements(b.doc) WITH ORDINALITY AS e(item, ord))
WHERE CASE WHEN jsonb_typeof(b.doc) = 'array' THEN EXISTS (
    SELECT 1 FROM jsonb_array_elements(b.doc) AS e(item)
    WHERE jsonb_typeof(e.item -> 'Tags') = 'string'
      AND (e.item ->> 'Tags')::text[]
       <> ARRAY(SELECT x FROM unnest((e.item ->> 'Tags')::text[]) AS u(x) ORDER BY convert_to(x, 'UTF8')))
    ELSE false END;
```

- **It touches only the documents with an element in the old order.** An empty array, a `null`
  document and an element without the property, or with `null` there, are left alone.
- **Replace `bookings`, `doc` and `Tags`** with your table, column and property.
- **The date repairs for a JSON column don't reach a collection either.** They read one path, such as
  `doc #>> '{Period}'`, which is NULL for an array, so the last-day statement reports `UPDATE 0`. This
  statement shows the form to adapt: rewrite each element, and keep the order.

### Check value set `Union` and `Remove` over NULL in queries

Check EF Core queries that load a value set `Union` or `Remove` where a set or an element can be NULL:
a nullable column, a column of a missing child in an outer join, or a `null` parameter.

PostgreSQL's `array_cat` and `array_remove` skip a NULL: `array_cat(NULL, '{z}')` is `{z}`, and
`array_remove('{a}', NULL)` is `{a}`. Before 10.3.0, the EF Core package called them as they are,
while a filter treated the result as NULL. So the same expression was NULL in a `Where` and a set in a
`Select`. Now it is NULL in both. With `more` as `{z}`:

| Query | Before 10.3.0 | Now |
|---|---|---|
| `Select(b => b.MaybeTags!.Union(more))`, for a NULL `MaybeTags` | `{z}` | `null` |
| `Select(b => b.Tags.Remove(b.Label!))`, for a NULL `Label` | `Tags` as stored | `null` |
| `Select(b => b.Tags.Union(b.Visit!.Tags))`, for a booking without a visit | `Tags` as stored | `null` |
| `Where(b => b.Tags.Remove(b.Label!).IsEmpty)`, for a NULL `Label` | the rows whose `Tags` is empty | none of them |
| `Where(b => b.MaybeTags!.Union(more) == null)` | the NULL rows | the NULL rows |

The SQL of a required column, a non-null parameter and a constant doesn't change. A set or element
that can be NULL gets `CASE WHEN … IS NULL THEN NULL ELSE array_cat(…) END`.

- **Search for `Union` and `Remove` in a `Select`.** A `!` on a nullable set or element, as in
  `b.MaybeTags!.Union(more)`, often marks the place.
- **Say which set you want for a NULL one.** `(b.MaybeTags ?? StringSet.Empty).Union(more)` loads
  `more` for the NULL rows, as the query did before.
- **In memory, both still throw for a `null`.** Only the query changes.

### Check string set columns with a collation

Check `StringSet` and `StringSet<TElement>` properties configured with `UseCollation`, queries that
call `EF.Functions.Collate` on one, and queries that compare one with a value from a column configured
with `UseCollation`.

PostgreSQL compares the elements of a `text[]` column with the column's collation, and memory compares
them ordinally. A deterministic collation breaks every tie by the bytes, so the two agree. A
nondeterministic one, such as a case-insensitive ICU collation, treats `A` and `a` as equal. Before
10.4.0 the EF Core package translated the set operators as they are, so with `Tags` holding `{A}`:

| Query | Memory | Before 10.4.0 |
|---|---|---|
| `Where(p => p.Tags.Contains("a"))` | no match | matched |
| `Where(p => p.Tags.IsSubsetOf(StringSet.From("a")))` | no match | matched |
| `Where(p => p.Tags == StringSet.From("a"))` | no match | matched |
| `Select(p => p.Tags.Remove("a"))` | `{A}` | `{}` |
| `ExecuteUpdate(… p => p.Tags.Remove("a"))` | — | stored `{}` |

Now building the model throws `InvalidOperationException` and names the property. The collations that
compare bytes are allowed: `"C"`, `"POSIX"`, `ucs_basic`, `pg_c_utf8` and `default`. A query over
`EF.Functions.Collate(p.Tags, …)` with any other collation throws too.

- **Search for `UseCollation` on string set properties.** The exception names each one.
- **If you wanted case-insensitive matching, store the elements folded.** Lower-case them before you
  build the set, in your code or in a wrapper element type, so memory and the database compare the
  same text.
- **Otherwise remove the collation, or use `"C"`.** A deterministic collation other than those five
  answers as memory does, but the model can't tell it from a nondeterministic one by its name.
- **A collation given to the column outside your model isn't seen.** Keep it deterministic.

The value you compare with a string set counts too, because PostgreSQL compares under the collation of
either side. With `Members` holding `{A,b}`, no collation on it, and `Owner` holding `"a"` under a
case-insensitive collation:

| Query | Memory | Before 10.4.0 |
|---|---|---|
| `Where(g => g.Members.Contains(g.Owner))` | no match | matched |
| `Where(g => g.Members.Contains(EF.Functions.Collate("a", "case_insensitive")))` | no match | matched |
| `ExecuteUpdate(… g => g.Members.Remove(g.Owner))` | — | stored `{b}` |

Now such a query throws `InvalidOperationException` and names the collation. The same five collations
are allowed on the value's column.

- **Compare with `EF.Functions.Collate(g.Owner, "C")`.** An explicit collation wins over the column's,
  so the query compares bytes, as memory does. Unless the set column is collated `"C"` too, PostgreSQL
  then can't use a GIN index on it for that comparison.
- **Or load the value first.** A value your code passes in has no collation.

A value read from a list the query builds counts the same way. Up to 10.7.0 it wasn't checked, so
this query matched the row where memory finds no match. Since 11.0.0 it throws
`InvalidOperationException` too:

| Query | Memory | 10.7.0 | 11.0.0 |
|---|---|---|---|
| `Where(g => new[] { g.Owner }.Any(n => g.Members.Contains(n)))` | no match | matched | throws |

A list of values under two different collations, one of them byte-order such as `"C"`, has none of its own.
PostgreSQL then compares bytes, and the query runs.

A value that comes through a `Concat`, `Union`, `Intersect` or `Except` takes its collation from both sides,
whichever comes first. An explicit `EF.Functions.Collate` on either side wins over the other side's column.
Up to 10.7.0 a first side whose column has a collation of its own, `UseCollation("C")`, hid it, so such a
query ran and matched as the second side's collation compares. Since 11.0.0 it throws
`InvalidOperationException` as well. A `Concat` of two columns, one with a byte-order collation such as `"C"`
and one case-insensitive, runs: PostgreSQL gives its column no collation and compares bytes. With more than
two sides PostgreSQL goes from the first to the last, and each result counts as a plain column for the next.
So an explicit `"C"` on the first side doesn't reach the third. If the third side is case-insensitive, the query
may throw. Collate the value where you compare it, `g.Members.Contains(EF.Functions.Collate(x.Name, "C"))`.

The result of a function that returns a domain over `text`, mapped with `HasStoreType("ci_text")`, throws too
when the function has no text argument. Up to 10.7.0 such a query ran and compared under the domain's collation,
which your model doesn't show. Collate the result with `EF.Functions.Collate(value, "C")`.

A column of a table-valued function you map to an entity with `HasDbFunction` counts too. With
`Owner` under a case-insensitive collation, `NamesOf(g.Owner).Any(n => g.Members.Contains(n.Name))`
ran in 10.7.0 and 11.0.0-preview.5. From 11.0.0 it throws `InvalidOperationException` and names the
collation. PostgreSQL gives the function's column the argument's collation when the function returns
a single value, and then `{A}` matched `"a"`. When the function returns a row, each column has its
type's own collation, usually the default, and then the answer matched memory. Your model doesn't
record which kind your function is, so every such comparison throws.

- **Collate the function's column.** `g.Members.Contains(EF.Functions.Collate(n.Name, "C"))`
  compares bytes, as memory does. Unless the set column is collated `"C"` too, PostgreSQL then can't
  use a GIN index on it for that comparison.
- **Or load the function's values first.** A value your code passes in has no collation, and the
  comparison can use the index.

A column whose type is a domain over text, `HasColumnType("ci_text")`, takes the domain's collation,
and your model doesn't show it. With `CREATE DOMAIN ci_text AS text COLLATE case_insensitive`, `Owner`
of that type holding `"ALICE"` and `Members` holding `{alice}`:

| Query | Memory | 11.0.0-preview.5 | 11.0.0 |
|---|---|---|---|
| `Where(g => g.Members.Contains(g.Owner))` | no match | matched | throws |
| `ExecuteUpdate(… g => g.Members.Remove(g.Owner))` | — | stored `{}` | throws |

From 11.0.0 the comparison throws `InvalidOperationException`, naming the property and the column type.
It throws for every domain over text, also one with no collation of its own or a byte-order one, such
as `CREATE DOMAIN email AS text`. That one answered as memory does, but the model can't tell it from
the first. A `StringSet<TElement>` element stored as text in such a column throws too.

- **Give the column a collation that compares bytes in your model, and apply the migration.**
  `UseCollation("C")` on the property, or `HasColumnType("email COLLATE \"C\"")`. Either one sets the
  column's collation in the table, and then it compares as memory does. Until the migration has run,
  the table still compares under the domain's collation, and the query answers as it does without an
  error.
- **For a property inside a JSON column, use the column type.** PostgreSQL reads the property as its
  column type says, so `UseCollation` doesn't reach it: write `HasColumnType("email COLLATE \"C\"")`.
- **Or collate the value in the query.** `g.Members.Contains(EF.Functions.Collate(g.Owner, "C"))`.
- **If the column is a PostgreSQL enum, declare the enum in your model.** `HasPostgresEnum` or `MapEnum`.
  An enum has no collation, so the comparison runs as it did. A collation doesn't apply to an enum
  (PostgreSQL raises `42804`), so the ways above don't work for one.

### Check date bounds at an exclusive infinity in queries

Check EF Core queries that call `LowerBound()`, `UpperBound()`, `LowerBoundInclusive()` or `Clamp` on
a `DateRange`, a `LocalDateRange` or a range set of them. Rows that another tool wrote are the ones
to look at, and so are ranges your query computes at the date extremes.

PostgreSQL keeps an infinite bound as written, so `[2026-01-01,infinity)` and `(-infinity,2026-01-01)`
exist. Memory loads them one day inside the extreme, as `[2026-01-01,9999-12-30]` and
`[0001-01-02,2025-12-31]`. Before 10.4.0 a query read the bound the database holds instead:

| Query | Memory | Before 10.4.0 |
|---|---|---|
| `Select(r => r.Period.UpperBound())` on `[2026-01-01,infinity)` | 9999-12-30 | 9999-12-31 |
| `Select(r => r.Period.Clamp(DateOnly.MaxValue))` on `[2026-01-01,infinity)` | 9999-12-30 | 9999-12-31 |
| `Select(r => r.Period.LowerBound())` on `(-infinity,2026-01-01)` | 0001-01-02 | 0001-01-01 |
| `Select(r => r.Period.Clamp(DateOnly.MinValue))` on `(-infinity,2026-01-01)` | 0001-01-02 | 0001-01-01 |
| `Where(r => r.Period.LowerBoundInclusive())` on `(-infinity,2026-01-01)` | matches | no match |

Now the query returns what memory returns. The EF Core package never writes these forms, so the rows
it stored give the same answers as before. A range your query computes can hold one:
`r.Period.Except(DateRange.CreateUnboundedStart(DateOnly.MinValue, true))` on `(,)` is
`(-infinity,)` in the database, and its `LowerBound()` was 0001-01-01.

- **On a `LocalDateRange`, only the upper side changes.** Memory starts `(-infinity` on -9998-01-02,
  and PostgreSQL has no such date. So in a query `LowerBound()` still gives `LocalDate.MinIsoValue`.
- **With `Npgsql.DisableDateTimeInfinityConversions` set, nothing changes.** Such a row doesn't load,
  and a query that returns its infinite bound throws as it did.
- **A `YearMonthRange` can't hold these forms.** Loading one throws, as before
  ([Rows written by other tools](efcore.md#rows-written-by-other-tools)).

### Check `YearMonthRange` upper bounds compared in queries

Check EF Core queries that compare `UpperBound()` or `Clamp` of a `YearMonthRange`, or `UpperBound()`
of a range set of them, with a month. Look in `Where`, in `OrderBy` keys compared later, and in
projected comparisons.

A `YearMonthRange` is stored as a month-aligned `daterange`, and a month you pass in is sent as its
first day. Before 10.4.0, a query read the upper bound as the last day of the month. It loaded as the
right month, but a comparison saw two different dates:

| Query, on `[2026-01,2026-01]` | Memory | Before 10.4.0 |
|---|---|---|
| `Where(r => r.BillingPeriod.UpperBound() == new YearMonth(2026, 1))` | matches | no match |
| `Where(r => r.BillingPeriod.UpperBound() > new YearMonth(2026, 1))` | no match | matches |
| `Where(r => r.BillingPeriod.Clamp(new YearMonth(2026, 2)) == new YearMonth(2026, 1))` | matches | no match |
| `Select(r => r.BillingPeriod.UpperBound())` | 2026-01 | 2026-01 |

Now the query reads the first day of the month and compares as memory does. A projected bound loads
as before.

- **`Clamp` on a `YearMonthRange` first runs as SQL in 10.4.0.** Before, it ran in memory in a final
  projection and failed translation in a filter, so only `UpperBound()` gave other answers.
- **`LowerBound()` doesn't change.** It always read the first day of the month.

### Check a final `Select` of `ToRangeSet()` at the ends of a domain

Check EF Core queries whose final `Select` calls `ToRangeSet()` on an `Int32Set`, `Int64Set`,
`DateSet`, `LocalDateSet` or `YearMonthSet` column. Only a set that holds the first or last value of
its element type is affected.

`ToRangeSet()` now runs in the database
([Ask a range question of a set](efcore.md#ask-a-range-question-of-a-set-with-torangeset)). Before, a
final `Select` loaded the set and converted it in memory, so every row gave the range set. Now the
database builds it, and at the ends of a domain it gives something else:

| The set holds | Before | Now |
|---|---|---|
| `int.MaxValue`, in an `Int32Set` | the range set | the query fails: `integer out of range` (`PostgresException`, `22003`) |
| `long.MaxValue`, in an `Int64Set` | the range set | the query fails: `bigint out of range` (`PostgresException`, `22003`) |
| -9998-01, NodaTime's first month, in a `YearMonthSet` | the range set | the row doesn't load (`InvalidOperationException`) |
| the last date, in a `DateSet` or `LocalDateSet`, with `Npgsql.DisableDateTimeInfinityConversions` | the range set | the row doesn't load (`ArgumentOutOfRangeException`) |
| 9999-12, in a `YearMonthSet`, with `Npgsql.DisableDateTimeInfinityConversions` | the range set | the row doesn't load (`ArgumentOutOfRangeException`) |

In each case, the range set that memory returns can't be stored in a multirange column and read back
either. Saving `[int.MaxValue,int.MaxValue]` fails with the same `22003`, because PostgreSQL stores
a range of whole numbers as `[x, x+1)`. So the query fails where the value doesn't fit, and it
doesn't return a different one.

One more case returns a different value. It needs Npgsql's default infinity conversions, a date set
that holds the first or last date and the day beside it, and a `Select` that counts or compares the
result in the database:

| Query, on a `DateSet` holding 9999-12-30 and 9999-12-31 | Before | Now |
|---|---|---|
| `Select(b => b.Days.ToRangeSet())` | `{[9999-12-30,9999-12-31]}` | `{[9999-12-30,9999-12-31]}` |
| `Select(b => b.Days.ToRangeSet().Count)` | 1 | 2 |
| `Select(b => b.Days.ToRangeSet() == merged)` | `true` | `false` |

Npgsql writes the last date as `infinity`, and no date is next to that, so the two days stay two
ranges until the row loads
([Domain width](architecture.md#domain-width-and-the-boundary)).

To keep the in-memory answer, call `AsEnumerable()` before the `Select` that converts:

```csharp
// Runs in the database now:
db.Bookings.Select(b => b.Codes.ToRangeSet());

// Loads the set and converts it in memory, as before:
db.Bookings.Select(b => b.Codes).AsEnumerable().Select(codes => codes.ToRangeSet());
```

- **A `Where` doesn't change an answer.** Before, a filter over `ToRangeSet()` failed to translate.
  Now it runs. Over a set that holds `int.MaxValue` or `long.MaxValue` it fails with the same
  `22003`, and over the other sets above it answers as memory does.
- **A set your code passes in is not affected.** `ToRangeSet()` on a parameter still runs in memory
  before the query.

### Check a final `Select` of `ToInt32Set()` and its siblings

Check EF Core queries whose final `Select` calls `ToInt32Set()`, `ToInt64Set()`, `ToDateSet()`,
`ToLocalDateSet()` or `ToYearMonthSet()` on a range set column. Only a range set that is unbounded,
or that starts at NodaTime's first date or month, is affected.

These now run in the database
([List the values of a range set](efcore.md#list-the-values-of-a-range-set-with-toint32set)). Before, a
final `Select` loaded the range set and listed its values in memory. Now the database lists them, and
gives the same set, except here:

| The range set holds | Before | Now |
|---|---|---|
| an unbounded range | `NotSupportedException` | the query fails: `PostgresException` (`22P02` or `22007`), `Cannot enumerate an unbounded range …` |
| a `LocalDateRange` or `YearMonthRange` from NodaTime's first date or month | a set whose dates PostgreSQL can't store | the query fails: `PostgresException` (`22007`) |

To keep the in-memory answer, call `AsEnumerable()` before the `Select` that converts:

```csharp
// Runs in the database now:
db.Bookings.Select(b => b.BlockedDays.ToDateSet());

// Loads the range set and lists its values in memory, as before:
db.Bookings.Select(b => b.BlockedDays).AsEnumerable().Select(days => days.ToDateSet());
```

A `Where` doesn't change an answer: before, a filter over these failed to translate.

### Check value converters on columns you compare with a range or set

Check EF Core queries that pass a column with a value converter of your own to a range, a range set or a
value set, as in `r.Price.Contains(r.Amount)`, `Clamp`, `Add` or `CreateFinite`.

The database sees what the column stores. With money kept in cents,
`HasConversion(v => (long)(v * 100m), v => v / 100m)`, an `Amount` of 1.25 is stored as 125:

| Query, with `Price` = `[1,2)` and `Prices` = `{1.25,3}` | Memory | 10.7.0 and earlier | 10.8.0 and now |
|---|---|---|---|
| `Where(r => r.Price.Contains(r.Amount))` | matches | fails with `42883` | throws `InvalidOperationException` |
| `Where(r => r.Prices.Contains(r.Amount))` | matches | no match | throws `InvalidOperationException` |
| `Where(r => r.Levels.Contains(r.Level))`, an `int` stored times 10 | matches | no match | throws `InvalidOperationException` |

The message names the column; from `ExecuteUpdate` it is the inner exception's. Load the rows and ask the
question in memory, or store the column without the converter. If `ExecuteUpdate` wrote ranges or sets from
such a column, compute them again.

These converters still work:

- **EF Core's own** between numbers, text and `Guid`, such as `HasConversion<string>()`.
- **Yours, when PostgreSQL reads the stored value as your converter does.** Examples are
  `v => v.ToUniversalTime()` on a `DateTimeOffset`, `v => v.Value` on an ID type, and a date as `yyyy-MM-dd`
  text. A `DateTimeOffset` stored as a UTC `DateTime` works in a `timestamp with time zone` column, and a
  `DateOnly` stored as a `DateTime` at midnight in a `date` or `timestamp without time zone` column. The
  plugin writes and reads a few sample values through the converter to find out. Each must keep the
  extremes as a range or set does: `DateOnly.MaxValue` as `DateTime.MaxValue`, and `infinity` in text
  ([What runs where](efcore.md#what-runs-where)).

11.0.0 refused every converter of yours that stores another type, even where it keeps the value, such as a
`Guid` stored as text, which 10.8.0 answers. 11.1.0 accepts the converters above again
([#1073](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/1073)). **If you come from 10.8.0,
check these,** which 10.8.0 answers and this line still refuses:

- **A date as other text, such as `MM/dd/yyyy`, or a `DateTimeOffset` as text without its offset.**
  PostgreSQL reads it by the session's `DateStyle` or `TimeZone`, so it was right in some sessions only.
  Write the date as `yyyy-MM-dd`, or use `HasConversion<string>()`.
- **A `DateOnly` stored as a `DateTime` in a `timestamp with time zone` column, or at another time than
  midnight.** PostgreSQL reads the first by the session's `TimeZone`, and `Days.Remove(r.Day)` removed
  nothing for the second. Map the column as `date`.
- **The length of a text the converter changes, `r.Levels.Contains(r.Code.Length)`.** It was right only
  where the stored text is as long as the text you read.
- **A date or a moment stored as a finite value at its extreme, or a time as text with seven fraction
  digits.** A range or set holds `DateOnly.MaxValue` as `infinity`, where `v.ToDateTime(TimeOnly.MinValue)`
  stores `9999-12-31`, and PostgreSQL rounds a seventh digit away. Store the extremes as `DateTime.MaxValue`
  or as `infinity` text, and at most six digits.
- **Anything the database computes with a column whose converter stores another type:** an hour or a day, a
  sum, a rounding, `ToString()`, and `Max`, `Min` or `OrderBy(…).First()` over text. The answer
  depended on the values and on the session's time zone. Ask about the column itself, or read the rows and
  compute in memory.
- **A `decimal` stored as a `double` or a `float` by your own converter.** .NET 11 reads the stored value
  with every digit, `0.1000000000000000055511151231`, where PostgreSQL reads `0.1`. Store it as `decimal`.
  Any other `double` or `float` that your converter stores as another type, or the other way round, throws too.
- **A NodaTime type stored as another type, and a `string` stored as a number or a `Guid`.** Npgsql stores
  `default(LocalDate)` kept as a `DateOnly` as `-infinity`, which a set doesn't hold. Map NodaTime's types with
  `UseNodaTime()`, without a converter.

### Check `DateTime` columns with a time zone compared with clock times

This applies only if your database sessions use a time zone other than UTC. Check EF Core queries that
compare a `DateTime` column with a `DateTimeSet`, or with a bound of a `DateTimeRange`, and
`ExecuteUpdate` calls that add one to a `DateTimeSet`. Npgsql stores a `DateTime` as
`timestamp with time zone` unless you map it otherwise, and `DateTime.UtcNow` in a query has that type too.

PostgreSQL converted the value in the session's time zone. With `TimeZone = 'Europe/Berlin'`, `Times` =
`{2026-01-15 12:30}`, `Wall` starting then, and `CreatedAt` = 12:30 UTC:

| Query | Memory | Before | Now |
|---|---|---|---|
| `Where(r => r.Times.Contains(r.CreatedAt))` | matches | no match | matches |
| `Where(r => r.Times.Values.Any(t => t == r.CreatedAt))` | matches | no match | matches |
| `Where(r => r.Wall.LowerBound() == r.CreatedAt)` | matches | no match | matches |
| `SetProperty(r => r.Times, r => r.Times.Add(r.CreatedAt))` | `{12:30}` | `{12:30,13:30}` | `{12:30}` |
| `Where(r => r.Wall.Contains(r.CreatedAt))` | matches | fails with `42883` | matches |

Now the value is converted in UTC, in every session. A set that `ExecuteUpdate` changed this way may hold
times that are off by the session's offset. The set doesn't say which those are, so write it again from its
source. In a comparison of two columns, the bound is the side that is converted. An index on the column with
the time zone is still used, and one on the bound, such as `upper("Wall")`, isn't. Compared with
`DateTime.UtcNow`, the index on the bound is used. A statement that sets a column with a time zone from a bound, such as
`SetProperty(r => r.StartedAt, r => r.Wall.LowerBound()!.Value)`, stored a shifted time too, and now stores
the bound as UTC.

With Npgsql's `Npgsql.EnableLegacyTimestampBehavior` switch on, none of this changes: nothing is converted,
as before.

### Check steps of days or months in sessions outside UTC

This applies only if your database sessions use a time zone with daylight saving. Check EF Core queries
that add days, months, years or a `TimeSpan` to a bound or an element of a `DateTimeOffset` or `Instant`
type, and `ExecuteUpdate` calls that build such a range from a column and a step.

PostgreSQL adds the days of an interval on the session's clock. With `TimeZone = 'Europe/Berlin'`, whose
clocks change on 2026-03-29, `Booked` = `[2026-03-28 12:00Z, 2026-03-30 12:00Z)`, `Start` = its start and
`Planned` two days:

| Query | Memory | Before | Now |
|---|---|---|---|
| `Select(r => r.Booked.LowerBound()!.Value.AddDays(1))` | `03-29 12:00Z` | `03-29 11:00Z` | `03-29 12:00Z` |
| `Where(r => r.Booked.LowerBound()!.Value + r.Booked.Length!.Value == r.Booked.UpperBound()!.Value)` | matches | no match | matches |
| `SetProperty(r => r.Booked, r => DateTimeOffsetRange.CreateFinite(r.Start, r.Start + r.Planned))` | ends `03-30 12:00Z` | ends `03-30 11:00Z` | ends `03-30 12:00Z` |

Now the step is made in UTC, in every session. A range that `ExecuteUpdate` stored this way may be an hour
short or long. The range doesn't say so: write it again from its columns. `AddHours` and smaller steps were
right before.

A query that has such a step makes all its steps from a column with a time zone in UTC, those that meet no
range among them. So in `Where(r => r.Booked.Contains(r.Start.AddDays(1))).Select(r => r.Seen.AddDays(1))`
the second step changes too, across a daylight-saving change. A query whose steps meet no range or set is
unchanged and still follows the session's clock.

Steps inside raw SQL, a view or a database function of your own are unchanged too. If such a query compares
one with a step in LINQ, both followed the session's clock before and agreed. Now only the LINQ step is made
in UTC, so in a session that isn't in UTC the two can be an hour apart across a daylight-saving change. Make
the step in your SQL in UTC: `(at AT TIME ZONE 'UTC' + interval '1 day') AT TIME ZONE 'UTC'`.

### Check questions about a set's elements in a final `Select`

Check EF Core queries whose final `Select` calls `Any`, `All`, `Count` or `LongCount` on a value
set's `Values`, on a range set, or on a range column's `Values()`, `Values(step)` or `Split(step)`,
with or without `Where` and `Select` before it.

These now run in the database
([What runs where](efcore.md#what-runs-where)). PostgreSQL asks the question over `unnest(x)`, and the
answer is the same for every lambda that runs as SQL. What changes depends on the lambda:

- **Without a lambda, the question moves to the database.** `b.Tags.Values.Any()` or
  `b.Stay.Values().Count()` loaded the set and answered in memory. The answer is the same.
- **With a lambda, the question now runs.** `b.Tags.Values.Any(t => t.StartsWith("urgent-"))` failed
  before (`InvalidOperationException`), since EF Core can't run a lambda in memory inside a query. Now
  it runs as SQL, so the lambda follows SQL's rules: a comparison of strings follows the database
  collation.
- **A lambda that can't run as SQL still throws.** The message now names the way out.

To ask a question in memory, select the set and ask it once the rows are loaded:

```csharp
// Runs in the database now:
db.Bookings.Select(b => b.Tags.Values.Any(t => t.StartsWith("urgent-")));

// Loads the set and asks the question in memory:
db.Bookings.Select(b => b.Tags).AsEnumerable().Select(tags => tags.Values.Any(t => t.StartsWith("urgent-")));
```

The same works for a range set (`Select(b => b.Blocked)`) and for a range's values or pieces
(`Select(b => b.Stay)`, then `stay.Values().Any(…)`). `ToArray()` before the operator, as in
`b.Tags.Values.ToArray().Any(…)`, fails: EF Core still sees the lambda inside the query.

Over a range's values or pieces, an unbounded range or a step of zero or less now fails with a
`PostgresException`. Memory threw `NotSupportedException` or `ArgumentOutOfRangeException`. Over a
range's pieces, three cases that memory answers fail the same way: a `TimeSpan` or `Duration` step that
isn't a whole number of microseconds, an `InstantRange` from `-infinity`, and a `DecimalRange` whose
boundaries `decimal` would round. Ask those in memory, as above.

### Move `RangeLowerBoundComparer` out of queries

Check EF Core queries that call `Compare` on `RangeLowerBoundComparer`, on
a set type's `LowerBoundComparer`, or on another `IComparer` of ranges or sets.

EF Core reads every `Compare(x, y)` as the natural order of `x` and `y`, whatever the comparer. For a
range, that is the range order `CompareTo` uses, not the lower bound. Before 10.3.0 the comparer ran
in SQL in that order. Now it runs in memory only, like the other members under
[What runs where](efcore.md#what-runs-where). With `p` as `[2026-03-01,2026-03-10]`:

| Query | Before 10.3.0 | Now |
|---|---|---|
| `Where(r => comparer.Compare(r.Period, p) == 0)` | only the rows equal to `p` | throws (`InvalidOperationException`): could not be translated |
| `OrderBy(r => comparer.Compare(r.Period, p))` | sorted in the range order | throws, as above |
| `Select(r => comparer.Compare(r.Period, p))`, for `[2026-03-01,)` | `1` | `0`, computed in memory |
| `Select(r => comparer.Compare(r.Period, p))`, for a NULL `Period` | throws (`InvalidOperationException`) | `-1`, computed in memory |

`Comparer<DateRange>.Default.Compare` runs in memory too. Once the comparer is a query parameter, a
query can't tell one comparer from another. So do comparers declared over another type, when what they
compare is a range or a set: an `IComparer<IRange<DateOnly>>`, a non-generic `IComparer` (such as
`Comparer<DateRange>.Create(…)` held as one) and an `IComparer<StringSet>`. The same goes for any
other method named `Compare` that takes two ranges or two sets, such as a static helper or one on a
class that isn't a comparer. The query runs the method you called, so a class whose public `Compare`
differs from its `IComparer<T>.Compare` gets the public one, as in memory.

- **Search your queries for `Compare(`.** Each `Compare` over ranges or sets in a `Where` or an
  `OrderBy` now throws, so running the query finds it.
- **Filter and sort by the lower bound itself.** `LowerBound()` and `LowerBoundInclusive()` run as
  SQL, so `Where(r => r.Period.LowerBound() == day)` and `OrderBy(r => r.Period.LowerBound())` work.
  An ordering puts the rows without a lower bound where PostgreSQL puts NULL, last ascending
  ([details](efcore.md#read-bounds-merge-ranges-and-aggregate)).
- **Use `CompareTo` for the range order.** `r.Period.CompareTo(p)` runs as SQL in the order
  `Comparer<DateRange>.Default` uses.

### Check float values a query computes

A float range, range set or set holds finite numbers only, and a `NaN` or infinite parameter throws
before the query runs. A value the query computed slipped past that check, for example behind
arithmetic, a function or an array index. PostgreSQL sorts `NaN` above every number, so the query
matched rows, and `ExecuteUpdate` stored the value in rows that never loaded again.

Now the SQL tests a computed value where it is used, and the query fails (`PostgresException`,
`22P02`) with `operands are finite numbers only` in its message:

| Query, with `offset = double.NaN` | Before | Now |
|---|---|---|
| `Where(r => r.Score.Contains(offset))` | throws `ArgumentException` | the same |
| `Where(r => r.Score.Contains(r.Reading + offset))` | every row with an open end | fails with `22P02` |
| `Where(r => r.Score.Contains(values[r.Id % 2]))`, with a `NaN` in `values` | every row with an open end | fails with `22P02` |
| `Where(r => r.Weights.Add(r.Reading + offset).Count == 3)` | rows | fails with `22P02` |
| `ExecuteUpdate(s => s.SetProperty(r => r.Score, r => Float64Range.CreateFinite(r.Reading, r.Reading + offset)))` | every row written, none loads again | fails with `22P02`, no row changes |

`ExecuteUpdate` also fails when the `NaN` or infinity comes from a column that another tool wrote, or
from a property inside a JSON column that it copies into another, as in
`SetProperty(x => x.R.Doc.Range, x => x.Other.Doc.Range)`, or inside a whole document or collection
that it copies, as in `SetProperty(x => x.R.Doc, x => x.Other.Doc)` or
`SetProperty(x => x.R.Doc, x => x.Other.Outer.Inner)`, a column declared `json` included. 10.x and the
11.0.0 previews wrote that copy, and the row no longer loaded. A part written into a document that is
`NULL`, or below a key the document doesn't hold as an object, never reaches the row, so PostgreSQL
leaves the row as it was and the statement runs. A column of a type of your own that a
value converter stores as a float range or set is tested in the same way. A query over such a column
still runs, in PostgreSQL's order (see
[Keep NaN and infinity out of a float column](efcore.md#keep-nan-and-infinity-out-of-a-float-column)).

Inside a JSON document another tool can store more than a `NaN` or an infinity. Since 11.0.0 a copy of
a document, a part of one or one property inside it also fails when a float range, range set or set
there holds something the library doesn't read, and the row would not load:

| What another tool stored in `Doc.Range` (or a set, or a collection item) | Copied before | Now |
|---|---|---|
| `"[0,1E+400]"`, `"[0,1e-400]"`, `"[0,1e39]"` in a `Float32Range` | written; the row no longer loads | fails with `22P02` |
| `"[0,0x1p4]"`, which PostgreSQL reads as 16 | written; the row no longer loads | fails with `22P02` |
| a word, `"[0,abc]"` | written; the row no longer loads | fails with `22P02` |
| `"{1,NULL}"` or `"{{1,2}}"` in a set | written; the row no longer loads | fails with `22P02` |
| JSON `null`, an array, a number or an object at a property that isn't nullable | written; the row no longer loads | fails with `22P02` |
| JSON `null` at a nullable property, a subnormal such as `5e-324` | written | written, as before |

The copy of one property, `SetProperty(x => x.R.Doc.Range, x => x.Other.Doc.Range)`, failed for text that
overflows with PostgreSQL's own `22003` (`"1E+400" is out of range for type double precision`). It now
fails with `22P02` and the same message as the whole document's, such as `Float64Range holds finite
numbers only; ExecuteUpdate would store [0,1E+400]`. A copy into a range column,
`SetProperty(x => x.R.Score, x => x.Other.Doc.Range)`, still fails with `22003`. A range a value
converter stores as text isn't a float range in the document, so it is copied as it is.

A `NaN` in such a query is almost always a value computed by mistake, so check it before the query.

### Check float values computed with a constant

Npgsql writes a `float` constant such as `0.1f` as a bare `0.1`, which PostgreSQL types as `numeric`.
So `r.Small + 0.1f` was computed in `double precision` and rounded once to `real`, where .NET adds
in `float`. For some values the two are one ulp apart, and a value at the bound answered the other way.
Now the constant is typed `real` (`0.1::float4`), and PostgreSQL computes as .NET does:

| Query, with `Small = 0.14932491f` and `Lights = {0.24932492}` | Before | Now |
|---|---|---|
| `Where(r => r.Lights.Contains(r.Small + 0.1f))` | no row | the row, as memory answers |
| `Where(r => r.Ratio.Contains(r.Small + 0.1f))`, on a `Float32Range` | fails with `42883` | answers as memory does |

The same goes for two more forms. A constant you write with `EF.Constant` was sent bare, so the
database computed `r.Small + EF.Constant(k)` in `double precision`. On a `Float32Range` or a
`Float32RangeSet` that failed (`42883`, `operator does not exist: float4range @> double precision`),
as the first table shows for `0.1f`. On a `Float32Set` and the three `Float64` types the query ran, one
ulp away for some values. A `float` value you hand to a `Float64Range`, `Float64RangeSet` or
`Float64Set` is computed by .NET in `float` and then widened to `double`, while the database computed it
in `double precision`, which gives another `double` for almost every value. A value you convert to
an integer on the way is computed as before, as EF Core writes it:

| Query | Before | Now |
|---|---|---|
| `Where(r => r.Score.Contains(r.Small + 0.011305857f))`, with `Small = 0.079958126f` and `Score = [0.09126397967338562, 0.09126397967338562]` | no row | the row, as memory answers |
| `Where(r => r.Ratio.Contains(r.Small + EF.Constant(k)))`, on a `Float32Range` with `Small = 0.09224757f`, `k = 0.011305857f` and `Ratio = [0.10355343, 0.10355343]` | fails with `42883` | the row, as memory answers |

A parameter in the same place, `r.Small + offset`, was already sent as `real`.

The sum doesn't have to stand in the question itself. It can reach the range through a subquery, a list, a
`Concat` or a `GroupBy` key, and there it was still computed in `double precision`. Typing that one sum
would have changed every other comparison with it. So a query or `ExecuteUpdate` that asks a float
range, range set or set about a column or a computed value now computes `float` as .NET does everywhere. Its other
conditions, its results and the values it stores can change too, to what memory computes:

| Query | Before | Now |
|---|---|---|
| `Where(r => new[] { r.Small + 0.1f, r.Small }.Any(x => r.Lights.Contains(x)))`, with `Small = -0.1f` and `Lights = {0}` | no row | the row, as memory answers |
| `Where(r => r.Ratio.Contains(r.Small) && r.Small == 0.2f)`, with `Small = 0.2f` in a range that holds it | no row | the row, as memory answers |
| `GroupBy(r => r.K).Select(g => g.Sum(r => r.Small))`, after such a question | added in `real` | added in `double` and rounded once, as `Sum` does in memory |
| `(decimal)r.Small` beside such a question, with `Small = 0.2f` | `0.2` | `0.200000002980232`, the stored value to 15 digits |
| `(int)r.Small` beside such a question, with `Small = 2.7f` | `3` | `2`, as C# truncates. `Convert.ToInt32` still rounds |
| `MathF.Sqrt(r.Small) == 0.6f` beside such a question, with `Small = 0.36f` | no row | the row, as memory answers |

Three things to know:

- **`MathF` can differ in the last digit.** For `Pow`, `Exp`, `Sin`, `Cos`, `Asin` and `Atan2` the database
  returns the correctly rounded `float`. `MathF` takes its last digit from the platform's math library.
- **A result that doesn't fit a `float` fails the query.** `r.Small * 10f` at `3e38f` and `r.Small * 0.1f` at
  `1e-38f` raise `22003` (`PostgresException`), where the database computed them in `double precision` before and .NET
  gives infinity or a very small number. `r.Small * r.Small` already failed this way. Compute in `double` to let
  such values through: `(double)r.Small * 10`.
- **A question in a query filter counts for every query on the entity.** With
  `HasQueryFilter(r => r.Ratio.Contains(r.Small))`, each query on it computes `float` this way, except
  one with `IgnoreQueryFilters()`.

A query without such a question is sent as before, so `r.Small == 0.2f` alone still finds no row. An index on
the column is still used, except where a column keeps a `float` as `numeric` and you compare it with a computed value. An index on an expression with a bare constant, such as `("Small" + 0.1)`, no
longer matches the typed one.

### Check a float of the other type in a float query

A `NaN` or infinite parameter throws before the query runs. A value of the other float type slipped
past that check: a `float` passed where a `Float64Range`, `Float64RangeSet` or `Float64Set` takes a
`double`, or a `double` cast to `float` for a `Float32Range` or `Float32Set`. The query converts it
in SQL, and the check sat on the conversion rather than on the value. This happens when the value
is a compiled query's parameter, `EF.Parameter` or `EF.Constant`; a plain captured variable is
converted before the query and was already refused. PostgreSQL sorts `NaN` above every number, so
the query matched rows where memory throws.

Now the SQL tests the converted value, and the query fails (`PostgresException`, `22P02`) with
`operands are finite numbers only` in its message:

| Query, with `float nanf = float.NaN` | Before | Now |
|---|---|---|
| `EF.CompileAsyncQuery((Ctx c, float p) => c.Readings.Where(r => r.Score.Contains(p)))`, called with `nanf` | every row with an open end | fails with `22P02` |
| `Where(r => r.Score.Contains(EF.Parameter(nanf)))` | every row with an open end | fails with `22P02` |
| `Where(r => r.Score.Contains(EF.Constant(nanf)))` | every row with an open end | fails with `22P02` |
| `Where(r => r.Ratio.Contains((float)EF.Parameter(nan)))`, with `double nan = double.NaN`, on a `Float32Range` | every row with an open end | fails with `22P02` |
| `Where(r => r.Score.Contains(nanf))` | throws `ArgumentException` | the same |

The same holds for both infinities, and on a float set (`Contains` matched no row there). A
number answers as before.

### Check `double` and `float` values cast to `decimal` in queries

From 11.1.0 on, a query over a decimal or float range or set converts a `double` or a `float` to
`decimal` as .NET 11 does. .NET 11 converts it exactly, where .NET 10 rounded a `double` to 15 digits.
PostgreSQL's own cast still rounds, and 11.0.0 used it:

| | .NET 10 | .NET 11 | PostgreSQL's cast |
|---|---|---|---|
| `(decimal)0.1` | `0.1` | `0.1000000000000000055511151231` | `0.1` |
| `(decimal)100.1` | `100.1` | `100.09999999999999431565811392` | `100.1` |
| `(decimal)1.25` | `1.25` | `1.25` | `1.25` |

So a value that sits exactly on a bound can move to the other side of it. These queries can select
other rows than on 11.0.0, and now select the rows that the same code selects in memory:

- `Where(r => r.Prices.Contains((decimal)r.Weight))`, with `Weight` a `double` column
- `Where(r => r.Prices.Contains(r.Amount))`, with `Amount` a `decimal` stored through
  `HasConversion<double>()`
- `Where(r => r.Amount == r.Price)` beside such a question, with `Price` stored as `numeric`

The cast is converted wherever such a query holds one: in a comparison, a `Select`, a grouping key, and
a value that `ExecuteUpdate` writes. `ExecuteUpdate` now stores `0.1000000000000000055511151231` for
`(decimal)r.Weight` where it stored `0.1`. A value that is exact in binary, such as 1.25, answers as
before. A `float` changes in the same way: `(decimal)0.1f` is `0.100000001490116119384765625`.

**A query with a condition that can fail keeps PostgreSQL's cast.** With
`r.Prices.Contains((decimal)r.Weight) && r.Total / r.Count > 1m` you get the rows you got from 11.0.0. The division
fails for a `Count` of zero, and it could run before the range excludes the row. So adding such a condition
can change whether a value exactly on a bound is found. The guide lists
[what can fail](efcore.md#what-runs-where): a division by a column or a parameter, a calculation with
`double` or `int`, `Math.Sqrt`, a cast to `int`, and a function of your own. A division
you select counts beside a `Take`, as in `….Take(10).Select(r => r.Total / r.Count)`, and the cast counts wherever
you write it.
An entity mapped with `ToView`, `ToSqlQuery` or `ToFunction`, and `FromSql`, keep PostgreSQL's cast as well.

**If you map a view with `ToTable` and the view itself can fail, map it with `ToView`.** Say the view divides by a
column. The query now uses the exact value, and the division in the view can run before your filter excludes a
zero. The query then throws `22012`. Declare a virtual generated column with `HasComputedColumnSql(…, stored: false)`.
For `ExecuteDelete` through such a view no mapping helps.

Two things around a cast now follow .NET too. `Math.Round((decimal)r.Weight)` rounds a half to the even
number, so 2.5 gives 2 and not 3. `(int)(decimal)r.Weight`, selected or written, cuts the fraction off, where the
database rounded it.

**A calculation with a column stored as a `double` answers as before.** `r.Amount + 0.5m` runs in
`double precision`, and a range gets the sum with 15 digits. With 0.1 in the column, memory has
`0.6000000000000000055511151231` and the query `0.6`.

Look for a `double` or a `float` that meets a decimal range or set in a query. If you want the short
number, round it yourself, as in `Math.Round((decimal)r.Weight, 2)`, or store the column as a `decimal`
without the converter, which PostgreSQL keeps as `numeric`.

Good to know:

- **An index on the cast is no longer used.** An index on `("Weight"::numeric)` doesn't help such a
  query any more, and PostgreSQL can't index the new expression. Store the column as `numeric`, and
  index that. An index on the range column, and one on a column stored as a `double`, are used as before.
- **Such a filter takes longer.** Over 200,000 rows that no index narrows down, `r.Prices.Contains((decimal)r.Weight)`
  took 61 ms, and 30 on 11.0.0. With a product of the cast in `Contains` it took 483 ms instead of 32, and with a
  quotient 904 instead of 33, because each result is rounded as `decimal` rounds it. The indexes on your other
  conditions are used as before, and so is one on the range where another condition can use it.
- **`Math.Acos` and its kind show other last digits than memory.** PostgreSQL and .NET each compute them with the
  math library of the machine they run on. `Math.Acos(0.5)` was `1.0471975511965976` in .NET on macOS and
  `1.0471975511965979` in PostgreSQL on Alpine Linux. If you select `(decimal)Math.Acos(r.X)`, you now see every
  digit, where the 15 digits of 11.0.0 hid most of these differences. The guide [lists the
  functions](efcore.md#what-runs-where). Round the result before you compare it.
- **A query without a decimal or float range or set keeps PostgreSQL's cast.** EF Core writes that
  query by itself.
- **A value outside `decimal`'s range doesn't fail the query.** In memory the cast throws
  `OverflowException`. The query compares the number as PostgreSQL's cast gives it.
- **EF Core drops a cast there and back.** `(decimal)(float)r.Price` over a `decimal` is sent as
  `r.Price`, so the query doesn't cut it to a `float`.

### Check `ExecuteDelete` over a joined query

`ExecuteDelete` over a join deletes the rows that the same query selects, or fails as the query does.
Npgsql writes such a delete as `DELETE … USING`, and the checks of this library didn't see the
`USING` part. A filter inside a joined subquery that the query refuses ran anyway, and other filters
there failed with `42883` instead of deleting:

| `ExecuteDelete` of `rows.Join(rows.Where(filter), r => r.Id, s => s.Id, (r, s) => r)`, with `filter` | Before | Now |
|---|---|---|
| `s => s.Score.Length < s.Reading * 0 + nan`, with `double nan = double.NaN` | deletes every joined row whose `Score` has a length | throws `ArgumentException`, as the query does |
| `s => s.Tags.Contains(EF.Functions.Collate(s.Owner, "case_insensitive"))` | deletes the rows the collation matches | throws `InvalidOperationException`, as the query does |
| `s => s.Weights.Union(more).Count == 3`, and `Add`, `Intersect`, `Except` | fails with `42883` | deletes the rows the query selects |
| `s => s.Bands.Count == 2`, `s => s.Codes.ToRangeSet().Contains(2)`, `s => s.Weights.Values.Any(w => w > 1)` | fails with `42883` | deletes the rows the query selects |

`ExecuteUpdate` over the same join, and either statement without one, already answered as the query.

To find the deletes whose answer changed, look for `ExecuteDelete` after a `Join`, or across a
navigation whose target has a query filter, with a float `Length` or a string set in the joined
side's filter.

### Check `ExecuteDelete` over a `Take` or another subquery

`ExecuteDelete` after `Take`, `Skip` or `Distinct`, or over a `Concat`, is sent as `DELETE … WHERE "Id" IN
(SELECT …)`. So is every `ExecuteDelete` over an entity with an owned type in a table of its own
(`OwnsOne(…).ToTable(…)`), a plain `Where` included. The checks of this library didn't know the columns
of that inner query. With `Owner` under a case-insensitive collation and `Members` holding `{A,b}`:

| Statement | Memory | Before |
|---|---|---|
| `groups.Take(10).Where(g => g.Members.Contains(g.Owner)).ExecuteDelete()`, for `Owner` `"a"` | keeps the row | deleted it |
| `groups.Where(g => !g.Members.Contains(g.Owner)).OrderBy(g => g.Id).Take(10).ExecuteDelete()`, for `Owner` `"a"` | deletes the row | kept it |
| `groups.Where(g => g.Members.Contains(g.Owner)).ExecuteDelete()`, for `Owner` `"a"`, with an owned type in its own table | keeps the row | deleted it |

Now each throws `InvalidOperationException` and names the collation, as the same filter does in a query.
[Check string set columns with a collation](#check-string-set-columns-with-a-collation) shows how to
compare such a value.

The cause is that EF Core renumbers the table aliases of some statements, such as `p1` to `p0`, and
the checks then lost the mapping of the renumbered columns. An `ExecuteDelete` over a subquery has
such aliases, and a query or an `ExecuteUpdate` that reads one table twice can have them. So these
changed too:

| Statement | Before | Now |
|---|---|---|
| `projects.Select(p => p.Posts.Where(…).OrderBy(…).FirstOrDefault())`, with a string set compared under a case-insensitive collation in the `Where` | answered as the collation compares | throws `InvalidOperationException` |
| a query that joins an entity split over two tables (`SplitToTable`) to itself, with a string set compared under a case-insensitive collation | answered as the collation compares | throws `InvalidOperationException` |
| a query that reads a function mapped with `HasDbFunction` twice, with a float column that holds a stored `NaN` | failed with `22P02` | runs |
| `ExecuteUpdate` with `x.Other.Tags.Remove(x.Other.Owner)`, from a joined row | stored a set without elements that memory keeps | throws `InvalidOperationException` |
| `ExecuteUpdate` that copies a nullable property of your own type, stored as a range, into a required one inside a JSON column | could store `null`, and the row no longer loaded | throws `InvalidOperationException` |
| `ExecuteUpdate` that writes a bound into a `timestamp with time zone` property inside a JSON column | stored it in the session's time zone | stores it in UTC |
| `ExecuteUpdate` that copies a nullable range inside a JSON column into a nullable one | threw `InvalidOperationException` | runs |
| `ExecuteDelete` that compares a string set with a column of a domain that has `UseCollation("C")` | threw `InvalidOperationException` | runs |
| `ExecuteDelete` over the rows of a function mapped with `HasDbFunction`, with a float column that holds a stored `NaN` | failed with `22P02` | deletes the rows the query selects |

To find the deletes whose answer changed, look for `ExecuteDelete` after `Take`, `Skip`, `Distinct`, `Concat`,
`Union` or `Except`, and for every `ExecuteDelete` over an entity with an owned type in its own table, with
a string set compared with a column under a collation. Among the queries, look for that comparison on an
entity with `SplitToTable` that is joined to itself, and in a navigation's `FirstOrDefault`.

If two functions you map with `HasDbFunction` have the same name in the database and their parameters have the
same .NET type, such as `text` and `varchar`, the checks can't always tell which one a statement calls. A
string set compared with a column that is collated in one of them then throws.

### Check `FormatValue` on the float ranges with an empty format

`Float64Range.FormatValue` and `Float32Range.FormatValue` read an empty format string as an explicit
one, so they formatted the number with the provider. Every other type, the float sets included,
reads `""` as no format, as .NET does. Now the float ranges do too, and write the literal's text:

| Call | Before | Now |
|---|---|---|
| `Float64Range.FormatValue(1.5, "", CultureInfo.GetCultureInfo("de-DE"))` | `1,5` | `1.5` |
| `Float64Range.FormatValue(1e300, "", CultureInfo.InvariantCulture)` | `1E+300` | `1e+300` |

The range literal didn't change: `ToString`, interpolation, JSON and EF Core already read `""` as no
format before calling `FormatValue`. Only a direct call to `FormatValue` with `""` answers differently.

### Check `Float32Range.Length` compared with a `double` `NaN`

A query that compares a float length with `NaN` throws `ArgumentException`, because PostgreSQL sorts
`NaN` above every number, where .NET returns `false` for every comparison with it. A `Float32Range`
length compared with a `double` slipped past that: C# converts the length to `double` first, and the
query ran in the database. So did a `NaN` chosen per row with `? :` or `??`, when either side of the
comparison was converted, and a `NaN` behind arithmetic, behind a function such as `Math.Max` or
`Math.Abs`, in a captured array or in a subquery.

On 10.x, `Length` on a float range ran in memory only, so each of these queries threw
(`InvalidOperationException`, `The LINQ expression … could not be translated`). If you upgrade from
10.x, only the exception changes. The 11.0.0 previews ran them in the database, and the "Previews"
column shows what they matched:

| Query | Previews | Now |
|---|---|---|
| `Where(r => r.Ratio.Length < double.NaN)` | every row | throws `ArgumentException` |
| `Where(r => r.Ratio.Length < nan)`, with `double nan = double.NaN` | every row | throws `ArgumentException` |
| `Where(r => r.Ratio.Length + 0.0 < nan)` | every row | throws `ArgumentException` |
| `Where(r => r.Ratio.Length < (r.Id > 0 ? nan : 1.0))` | every row with `Id > 0` | throws `ArgumentException` |
| `Where(r => r.Score.Length < (r.Id > 0 ? nanf : 1f))`, with `float nanf = float.NaN` | every row with `Id > 0` | throws `ArgumentException` |
| `Where(r => r.Ratio.Length < nan + r.Id)` | every row | throws `ArgumentException` |
| `Where(r => r.Score.Length < Math.Max(r.Limit, nan))` | every row | throws `ArgumentException` |
| `Where(r => r.Score.Length < Math.Abs(nan * r.Id))` | every row | throws `ArgumentException` |
| `Where(r => r.Score.Length < values[r.Id % 4])`, with a `NaN` in `values` | every row that reads the `NaN` | throws `ArgumentException` |
| `Where(r => values.Any(v => r.Ratio.Length < v))`, with a `NaN` in `values` | every row | throws `ArgumentException` |
| `Where(r => r.Weight < nan && r.Score.Length < r.Weight + nan)` | every row with a `Weight` | throws `ArgumentException` |

A `NaN` in such a query is almost always a value computed by mistake. Check it before the query, or
compare with `float.NaN`, which threw already.

The check sees a `NaN` your code hands the query. One that PostgreSQL computes on the way, such as
`r.Score.Length * 0` for a length of `Infinity`, still compares in PostgreSQL's order, and so does one
you pass into raw SQL, as in `SqlQuery<double>($"SELECT {nan}")`.

Only a value the length is compared with is checked. A `NaN` compared with something else in the
same query runs as before: `double.IsNaN(r.Weight)` beside the length, or a value compared with a
column in a subquery's `Where`. A variable that is also compared with the length is checked wherever
it stands, so the order of the conditions doesn't matter.

### Check `Length` on a range that reaches an infinity

`Length` is `null` for a range with a bound that stands for PostgreSQL's `infinity` or `-infinity`,
as it is for an unbounded range. Before 11.0.0 it measured to that bound as if it were a date or a
time. `Shift` and `Expand` already keep such a bound in place, and `Length` now reads it the same way:

| Range | Before | Now |
|---|---|---|
| `DateRange` `[2026-01-01,9999-12-30]`, which is how `[2026-01-01,infinity)` loads | `2912442` | `null` |
| `DateRange` `[0001-01-01,2026-01-01]` | `739617` | `null` |
| `DateRange` `[0001-01-02,2026-01-01]`, which is how `(-infinity,2026-01-02)` loads | `739616` | `null` |
| `DateRange.Year(9999)` | `365` | `null` |
| `DateTimeRange` from 2026-01-01 to `DateTime.MaxValue` | `2912442.23:59:59.9999999` | `null` |
| `DateRange` `[2026-01-01,9999-12-29]` | `2912441` | `2912441` |

These are the bounds that stand for an infinity:

| Range type | Lower bound | Upper bound |
|---|---|---|
| `DateRange` | `DateOnly.MinValue`, the day after it, or `MaxValue` | `DateOnly.MaxValue`, or the day before it |
| `LocalDateRange` | `LocalDate.MinIsoValue`, the day after it, or `MaxIsoValue` | `LocalDate.MaxIsoValue`, or the day before it |
| `YearMonthRange` | the first month of the ISO calendar | the last month, 9999-12 |
| `DateTimeRange`, `DateTimeOffsetRange`, `LocalDateTimeRange`, `InstantRange` | the type's minimum or maximum | the type's minimum or maximum |

The day before the maximum counts on the upper side because a column holding `[x,infinity)` loads as
`[x,9999-12-30]`. The day after the minimum counts on the lower side because a column holding
`(-infinity,x)` loads as starting on that day. `TimeRange` and the numeric ranges have no such bound, and their `Length` didn't
change.

- **Check each place that limits a length.** `range.Length > 30` and
  `range is DateRange.Finite { Length: > 30 }` are `false` for such a range, where they were `true`.
  Write `Length is null or > 30` to keep rejecting it.
- **A `Finite` range can have no `Length`.** If your code reads `Length.Value` of a `Finite` range
  without a check, it now throws for these ranges.
- **`Shift` and `Expand` keep a start on the day after the minimum.** Before 11.0.0 they moved it as
  a date: `[0001-01-02,2026-01-01].Shift(7)` started on 0001-01-09, and now it starts on 0001-01-02.
  A finite start that would land on that day throws (`OverflowException`), as an end that would land
  on 9999-12-30 does.
- **`Values()` didn't change.** It still lists the days up to the last one, so `Values().Count()` and
  `Length` differ for these ranges.
- **A query returns `null` too.** On the date and timestamp ranges, `LocalDateRange` and
  `InstantRange`, `Length` runs as SQL and is NULL for these rows, so `Where(r => r.Length > 30)` leaves
  them out. The same goes for `YearMonthRange`. On `LocalDateTimeRange` it runs in memory, so a final
  `Select` returns `null` ([What runs where](efcore.md#what-runs-where)).

### Check `DecimalRange.Length` next to `decimal.MaxValue`

`DecimalRange.Length` is `End - Start` as `decimal` subtraction gives it, and `null` where that
subtraction overflows. Before 10.6.0, a range whose span is within half a unit of `decimal.MaxValue`
could do neither:

| Range | Before | Now |
|---|---|---|
| `[-1.5,79228162514264337593543950334]` | throws `OverflowException` | `null` |
| `[decimal.MinValue,0.09999997]` | `null` | `79228162514264337593543950335` |
| `[-0.4,decimal.MaxValue]` | `79228162514264337593543950335` | `79228162514264337593543950335` |
| `[-0.5,decimal.MaxValue]` | `null` | `null` |

The subtraction rounds a span that needs more digits than a `decimal` holds. A span below
`decimal.MaxValue + 0.5` rounds to `decimal.MaxValue`, and from there on the subtraction overflows.
`Length` now follows it in every case, as the last two rows always did.

- **Only a very wide range is affected.** It starts below zero, ends above zero, and its span is
  within half a unit of `decimal.MaxValue`.
- **Remove a `catch` for `OverflowException` around `Length`.** It no longer throws.
- **Check code that reads `null` as "too wide to measure".** For some of these ranges `Length` is now
  `decimal.MaxValue`.
- **A query gives the same value.** `Length` on a `DecimalRange` column follows the same rule in SQL
  ([What runs where](efcore.md#what-runs-where)).

### Rewrite JSON documents that hold a NodaTime date before year 1

This applies only if a JSON column (`ToJson()`) holds a NodaTime range or set with a date or timestamp
in year 0 or earlier. The document now writes that date in PostgreSQL's era form, `0006-03-01 BC`,
where 10.6.0 and earlier wrote the ISO text, `-0005-03-01`. 10.7.0 made the same change:

```text
10.6.0:          {"Period": "[-0005-03-01,2026-01-01]"}
10.7.0, 11.0.0:  {"Period": "[0006-03-01 BC,2026-01-01]"}
```

A query that filters inside the document casts the text to the column type, and PostgreSQL reads only
the era form. With the ISO text, one such row failed every query over the table that cast out of the
document (`22007` or `22008`), a filter on an unrelated date included.

A document 10.6.0 or earlier wrote still loads, but your queries still fail on it until it is written
again. Load each affected row, mark its document changed, and save it:

```csharp
foreach (var row in await db.Contracts.ToListAsync())
    db.Entry(row).ComplexProperty(c => c.Terms).IsModified = true;
await db.SaveChangesAsync();
```

Find the affected rows first with a query on the document's text, such as
`WHERE "Terms"::text ~ '(^|[^0-9:.])(-[0-9]{4,}|0000)-[0-9]{2}-[0-9]{2}'`.

### Catch `FormatException` for a number too large in a literal

Reading a literal whose number doesn't fit its element type now fails like any other bad literal.
`Parse` and the type converters throw `LiteralFormatException`, and JSON throws `JsonException` with
it inside. Before, they threw a bare `OverflowException`:

| Call | 10.x | 11.0.0 |
|---|---|---|
| `Int32Range.Parse("[0,2147483648]", null)` | `OverflowException` | `LiteralFormatException` |
| `JsonSerializer.Deserialize<Int32Range>("\"[0,2147483648]\"")` | `JsonException` | `JsonException` with the `LiteralFormatException` inside |
| `DecimalSet.Parse("{1e30}", null)` | `OverflowException` | `LiteralFormatException` |

`LiteralFormatException` is a `FormatException`, so a `catch (FormatException)` now catches these
too. Replace a `catch (OverflowException)` around `Parse` with it.

### Check `Equals` on a bound in queries

Check EF Core queries that call `Equals`, not `==`, on `LowerBound()` or `UpperBound()` of a range or a
range set. 10.7.0 took the bound and the value beside it for two types, and wrote the comparison as
`FALSE`:

| Query | Memory | 10.7.0 | Now |
|---|---|---|---|
| `Where(r => r.Ints.LowerBound()!.Value.Equals(r.Number))` | matching rows | no rows | matching rows |
| `Where(r => !object.Equals(r.Ints.LowerBound(), r.Number))` | the other rows | every row | the other rows |
| `rows.Join(rows, a => a.Ints.LowerBound()!.Value, b => b.Number, …)` | matching pairs | throws `InvalidOperationException` | matching pairs |

It affected both bounds of `DecimalRange`, `Float64Range`, `Float32Range`, `TimeRange`, `DateTimeRange`,
`DateTimeOffsetRange`, `LocalDateTimeRange` and `InstantRange`, and the lower bound of `Int32Range`,
`Int64Range`, `LocalDateRange` and `YearMonthRange`. `==` was right, so a query that uses it
does not change.

Check a final `Select` that calls `ToString()` without `.Value` on a bound of a `DecimalRange`,
`Float64Range`, `Float32Range`, `DateTimeRange` or `DateTimeOffsetRange`, or on the lower bound of an
`Int32Range` or `Int64Range`, too. The same goes for those bounds of its range set. 10.x read the bound
and wrote the text in .NET, in the current culture. Now PostgreSQL writes it, as it does for a plain
column and for `.Value.ToString()`:

| `Select(r => r.X.LowerBound().ToString())` | 10.x | Now |
|---|---|---|
| `1.5` under `de-DE` | `1,5` | `1.5` |
| `DateTime.MinValue` | `01/01/0001 00:00:00` | `-infinity` |
| `new DateTime(2026, 1, 1, 9, 30, 0)` | `01/01/2026 09:30:00` | `2026-01-01 09:30:00` |

The two dates are shown as the invariant culture writes them. To keep the .NET text, select the bound
and call `ToString` on the loaded value. .NET still writes the text of the other types' bounds.

### Check date parts of bounds at the date extremes in queries

Check EF Core queries that read a part of `LowerBound()`, `UpperBound()` or `Clamp` of a date or time
range, or of a bound of its range set, such as `Year`, `Month`, `Day`, `DayOfWeek`, `DayNumber` or
`AddDays(…)`. That includes a bound the query projects first, combines in `??` or `?:`, or reads from a
subquery or `Distinct()`. Only bounds at the first or last value of their type answer differently.

With its infinity conversions on, Npgsql stores `DateOnly.MinValue` and `MaxValue`, and the first and
last values of `DateTime`, `DateTimeOffset`, `LocalDate`, `LocalDateTime` and `Instant`, as
`-infinity` and `infinity`. PostgreSQL reads no part from those, so on 10.x:

| Query, on a range ending on `DateOnly.MaxValue` | Memory | 10.x |
|---|---|---|
| `Where(r => r.Stay.UpperBound()!.Value.Month == 12)` | matches | no match |
| `Where(r => r.Stay.UpperBound()!.Value.AddDays(-1) == new DateOnly(9999, 12, 30))` | matches | no match |
| `Where(r => r.Stay.UpperBound()!.Value.Year == 9999)` | matches | throws `PostgresException` (`22003`) |
| `Where(r => r.Stay.UpperBound()!.Value.DayNumber > 0)` | matches | throws `PostgresException` (`22008`) |

Now the query answers as memory does. A step past the first or last value, which throws in memory,
gives that value, and a step after it goes on from there: `UpperBound()!.Value.AddDays(n)` with `n = 1`
on a range ending on `DateOnly.MaxValue` is `DateOnly.MaxValue`, where 10.x gave it as well, and its
`Day` is 31, where 10.x matched nothing.

The same rule holds for a step from an ordinary date that goes past the last or first value. On a range
ending on 9999-12-30, `UpperBound()!.Value.AddDays(n)` with `n = 2`:

| Query | Memory | 10.x | Now |
|---|---|---|---|
| `Select(r => r.Stay.UpperBound()!.Value.AddDays(n))` | throws `ArgumentOutOfRangeException` | throws reading 10000-01-01 | 9999-12-31 |
| `Where(r => r.Stay.UpperBound()!.Value.AddDays(n) == DateOnly.MaxValue)` | throws | no match | matches |
| `Where(r => r.Stay.UpperBound()!.Value.AddDays(n).Year == 10000)` | throws | matches | no match |
| `Select(r => r.Stay.UpperBound()!.Value.AddDays(n).AddDays(-n))` | throws | 9999-12-30 | 9999-12-29 |

`DateTimeRange` behaves the same (`AddHours(3)` from 22:00 on the last day), with the conversions on and
off.

Where memory throws, the database gives the first or last value, with a constant or a parameter. It
doesn't fail the query instead, because PostgreSQL does not promise the order in which it evaluates
conditions: a failing step could fail on rows that memory never evaluates, such as rows another
condition of the same query rules out.

A part of a bound of a `DateTimeRange` or a `DateTimeOffsetRange` threw `UnreachableException` on 10.x
at every value; now it runs. The SQL of such a query reads the part through a `CASE` on the extremes,
so an index on the expression 10.x wrote, such as
`date_part('month', CASE WHEN upper("Stay") = DATE 'infinity' AND NOT (upper_inc("Stay")) THEN DATE '9999-12-30' ELSE upper("Stay") - 1 END)::int`,
no longer matches it, and neither does one on arithmetic such as
`CASE WHEN upper("Stay") = DATE 'infinity' AND NOT (upper_inc("Stay")) THEN DATE '9999-12-30' ELSE upper("Stay") - 1 END + 7`.
Build the index on the expression `ToQueryString()` prints now; PostgreSQL uses that one.

- **With `Npgsql.DisableDateTimeInfinityConversions` set, a part of a bound at the extremes answers as
  before, but the SQL of arithmetic changes.** No value is an infinity there, and a part alone, such as
  `Month`, is written as before. Arithmetic with a date or time result, such as `AddDays(n)` of a bound,
  `Clamp` or a set's element, is now held within the first and last values, so its SQL changes and an
  index on it has to be built again. A step past the first or last value gives that value, where it
  read past it: a final `Select` failed to load the row, `== DateOnly.MaxValue` matched nothing, and
  `.Year == 10000` matched. A part of a `DateTimeRange`, a `DateTimeOffsetRange` or a bare `DateRange`
  lower bound, and of a `DateTimeSet` element, that threw or did not translate at every value now runs.
- **A plain date column is unchanged.** It is Npgsql's own, and reads nothing from an infinity.

### Check text and time zone changes of bounds in nested projections

Check EF Core queries that call `ToString()`, `ToUniversalTime()`, `ToLocalTime()` or
`TimeZoneInfo.ConvertTime…` on a bound of a `DateTimeRange` or a `DateTimeOffsetRange`, or on a step
of one such as `UpperBound()!.Value.Date`, inside a projection that is not the query's last `Select`
itself. `TimeOfDay` of a bound at `DateTime.MaxValue` belongs here too, and so does one case in the
last `Select`: a bound in a string concatenation.

```csharp
// The last Select itself: computed in memory, as on 10.x.
db.Calls.Select(c => c.Slot.UpperBound()!.Value.ToString());

// The result selector of GroupBy: now runs as SQL.
db.Calls.GroupBy(c => c.Room, (room, calls) => calls.Select(c => c.Slot.UpperBound()!.Value.ToString()).FirstOrDefault());
```

On 10.x Npgsql could not read a step of a bound, so EF Core computed the whole projection in memory,
with .NET's rules. Now the parts of a bound run as SQL. A plain last `Select` still computes these
members in memory ([details](efcore.md#what-runs-where)). In the shapes below they run in the
database, with PostgreSQL's rules:

| Member | 10.x | Now, in the shapes below |
|---|---|---|
| `ToString()` of a bound ending 2026-12-31 23:00 | your culture's text, `12/31/2026 23:00:00` in the invariant culture | PostgreSQL's text, `2026-12-31 23:00:00`, and `infinity` for a bound at the last value |
| `Date.ToUniversalTime()` of the same bound, process in New York, session in UTC | 2026-12-31 05:00 UTC, by the process's time zone | 2026-12-31 00:00 UTC, by the session's time zone |
| `TimeOfDay` of a bound at `DateTime.MaxValue` | `23:59:59.9999999` | `23:59:59.999999` |

The shapes:

- **After `DefaultIfEmpty()` or `Distinct()`.** `….Select(c => part).DefaultIfEmpty().ToList()`, and
  `….Select(c => part).Distinct()` as the query's last operator or before `FirstOrDefault()`.
- **In the result selector of `GroupBy`.** `GroupBy(c => c.Room, (room, calls) => …part…)`.
- **In the collection selector of `SelectMany`.** `SelectMany(r => r.Calls.Select(c => new { V = part }))`.
- **Before an operator that follows `ToHashSet()`.** `r.Calls.Select(c => part).ToHashSet().Max()`.

One case is in the last `Select` itself:

- **In a string concatenation.** `"d=" + c.Slot.UpperBound()!.Value.Date` gives PostgreSQL's text,
  `d=2026-12-31 00:00:00`, where 10.x gave .NET's. Call `ToString()` on the value in the last `Select`
  to get .NET's.

To keep 10.x's answer, read the bound itself in the query and call the member on the loaded value:

```csharp
var ends = db.Calls.GroupBy(c => c.Room, (room, calls) => calls.Select(c => c.Slot.UpperBound()).FirstOrDefault()).ToList();
var text = ends.Select(end => end?.ToString());
```

- **The `Kind` of a `DateTime` can differ where the value is the same.**
  `c.Day.UpperBound()!.Value.ToDateTime(time, DateTimeKind.Utc)` of a `DateRange` bound reads
  `Unspecified` in a last `Select`, where 10.x read `Utc`, and with `DateTimeKind.Local` it reads
  `Unspecified` where 10.x read `Local`. A last `Select` of
  `cond ? c.Slot.LowerBound()!.Value.Date : c.CreatedAt` or of
  `c.Slot.LowerBound()!.Value.AddMilliseconds(1)` combined with `?? c.CreatedAt`, beside a
  `timestamp with time zone` column, reads `Utc` for every row, where 10.x read `Unspecified` for the
  rows the bound gives. Call `DateTime.SpecifyKind` on the loaded value where your code depends on it.
- **A value of the outer row on the optional side of a `LeftJoin` or `RightJoin` is not `null` for a
  row without a match.** This is EF Core's, with or without this package
  ([dotnet/efcore#40032](https://github.com/dotnet/efcore/issues/40032)): the inner `Select` of a
  constant, or of a column of the outer query's row, comes back for every row.
- **A join on `LocalDate - LocalDate` can match more rows.** Npgsql 11 writes the subtraction as
  `age()`, which gives years, months and days where Npgsql 10 gave days. PostgreSQL counts
  `11 mons 30 days` and `1 year` as equal in a join. A plain column answers the same.

## Changed answers in 11.1.0

Some calls answer differently. Your code stays the same, so the compiler can't show you where.

One of them goes back to a change in .NET 11, so it is described under
[Migration from v10.x](#migration-from-v10x):

- [Check `double` and `float` values cast to `decimal` in queries](#check-double-and-float-values-cast-to-decimal-in-queries)

The other one is described here.

### Check `Split` of an unbounded or empty range your code passes in

A question about the pieces of a range fails for the calls that throw in memory. Two of them answered
`0` to `Count` and `false` to `Any` on 11.0.0, when your code passes the range in and the step comes
from the row:

| The range | The step | In memory | 11.0.0 | 11.1.0 |
|---|---|---|---|---|
| unbounded on both sides, `(,)` | any | `NotSupportedException` | `0` | `PostgresException` |
| empty | zero or less | `ArgumentOutOfRangeException` | `0` | `PostgresException` |

```csharp
var open = DecimalRange.Infinite;

// 11.0.0: 0 in every row. 11.1.0: PostgresException.
db.Rows.Select(r => open.Split(r.Step).Count());
```

This applies to `DecimalRange`, `TimeRange`, `DateTimeRange`, `DateTimeOffsetRange` and
`InstantRange`. The other range types already failed, and a range from a column did too.

Look for `Split` on a range that isn't a column. Test it with `IsInfinity()` before you build the
query, and leave out the rows whose step is zero or less. An empty range with a positive step still
has no pieces.
