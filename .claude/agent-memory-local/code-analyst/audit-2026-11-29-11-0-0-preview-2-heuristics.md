---
name: audit-2026-11-29-11-0-0-preview-2-heuristics
description: 11.0.0-preview.2 framework-heuristics sweep over the #275 range set types: interface-typed Contains crash, static-abstract interfaces write {} in JSON
metadata:
  type: project
---

Reported 2026-11-29 (pre-tag sweep, v11.0.0-preview.1..577b85e, framework-heuristics lens):
1. RangeSetContainsRewriter (interceptor) builds Expression.Call(static form closed over the set type, receiver) without a Convert: a receiver typed IRangeSet<DateRange,DateOnly> or IRangeSetOperations<DateRangeSet> (captured variable or a cast column) throws ArgumentException at query compile. Generic code over TSet is fine (receiver is the closed type at runtime).
2. IRangeSetOperations<TSet> / IRangeSetFactory<…> (and the 10.x IRangeFactory) carry no InterfaceDeclaredJsonConverter; a property declared as one writes {} silently. JsonDefaultContractTests.DeclarableInterfacesOf excludes static-abstract interfaces on the wrong premise that they cannot be declared.

Held up: EF Count/Any/First/indexer/Enumerable.* over a set column fail loudly or run in the final projection; captured IReadOnlyList/IEnumerable Contains is IN (equality, = Enumerable semantics); GroupBy/Distinct/OrderBy/CompareTo translate natively; JSON as IRangeSet/object/dictionary writes the literal.

Fast loop: `git clone --local` into a unique scratch subdir; EF translation test project builds+runs one class in ~5 s after first build. A one-test Try(name, () => query.ToQueryString()) survey printing via TestContext.WriteLine with `--logger "console;verbosity=detailed"` covers 50 shapes in one run.

Round 2 (same day):
3. MVC `[FromHeader] DateRangeSet` -> 400 for any literal with a comma (MVC treats the set as an enumerable type and splits the header); minimal API header binds. docs/serialization.md says header parameters are fine. Also on 10.x (RangeSet was IReadOnlyList too).
- Interface receiver crash (finding 1) also hits LocalDateRangeSet; column cast to IRangeSetOperations<> fails translation loudly; cast to IReadOnlyCollection/IReadOnlyList<DateRange> in a projection emits `col::daterange[]` (no such PG cast; lead, not run live).
- Source-gen JsonSerializerContext matches reflection (needs [JsonSerializable(typeof(string))] for StringSet, documented). Value set interface receivers fail loudly.
- ASP.NET survey loop: grep TestContext lines with " -> " (host logging drowns everything else).
