#!/usr/bin/env bash
#
# End-to-end check of the path a real consumer takes, which nothing else in the suite covers.
#
# Every other layer references the projects directly. A ProjectReference hides exactly the things
# that break for a consumer of the *package*: a satellite whose nuspec fails to declare the core
# package, a version range that lets NuGet resolve a different core than the one built here, a
# type that is public in the project and missing from the package, a plugin that registers through
# a project reference and not through the assembly a consumer restores. Each of those packs
# cleanly and restores cleanly, and the first person to notice is a consumer.
#
# So this packs the packages, restores them into throwaway projects created *outside* the
# repository — inside it, Directory.Build.props would apply and they would stop resembling anything
# a consumer builds — compiles real code against them, runs it, and asserts on what it prints and on
# the SQL the EF plugin translates. Never on the exit code alone.
#
# Five consumers: one installs only the core package, the most common shape; one installs the
# NodaTime EF satellite, which pulls in the other three through the nuspec dependency chain — the chain is
# what that consumer is testing; one publishes with Native AOT and runs the native binary,
# because whether a generic instantiation exists under AOT depends on the whole program, and a
# probe inside the repository can turn green by accident; one is the booking service of
# docs/walkthrough.md (samples/Bookings), copied out of the repository and run as a web app against
# a PostgreSQL container, asserting on its HTTP responses, its SQL and the rows it stores; and one
# installs the SchemaKit satellite, which brings CodoMetis.EFCore.SchemaKit.PostgreSQL from nuget.org,
# the pairing docs/efcore.md recommends for exclusion constraints.
#
# Usage: consumer-smoke-test.sh [feed-directory]
#   With no argument the packages are packed fresh. Pass a directory of existing .nupkg files
#   (the release workflow passes its pack output) to test exactly the artifacts being shipped.
#
#   SMOKE_AOT_LINKER_ARGS — extra native linker arguments for the AOT consumer, space-separated,
#   for SDK builds whose link line needs library paths the toolchain does not find by itself
#   (Homebrew's dotnet on macOS: "-L/opt/homebrew/opt/openssl@3/lib -L/opt/homebrew/opt/brotli/lib").
#
#   VALUERANGES_POSTGRES_IMAGE — the PostgreSQL image the walkthrough consumer runs against, as in the
#   integration tests (default postgres:16-alpine, the 10.x floor). Without Docker that consumer is
#   skipped with a message, except under CI=true, where it fails.

set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
work="$(mktemp -d)"
# The walkthrough consumer starts a container and a web app; both go when the script does, however it ends.
postgres_container=""
app_pid=""
cleanup() {
    [[ -n "$app_pid" ]] && kill "$app_pid" 2>/dev/null
    [[ -n "$postgres_container" ]] && docker rm -f "$postgres_container" >/dev/null 2>&1
    rm -rf "$work"
}
trap cleanup EXIT

feed="${1:-}"
failed=0

# A private package cache, and not an optimisation to skip.
#
# NuGet resolves id+version from the global packages folder before it ever looks at a source, so with
# the version number held at the current release a locally built package is shadowed by whatever
# that version was restored before — including the one published on nuget.org. The test then
# reports on a package that has nothing to do with the working tree. The sibling repository's smoke
# test passed a deliberately sabotaged build that way.
export NUGET_PACKAGES="$work/packages"

version="$(dotnet msbuild "$repo_root/src/CodoMetis.ValueRanges/CodoMetis.ValueRanges.csproj" -getProperty:Version)"
version="$(echo "$version" | tr -d '[:space:]')"
# The consumers target what the packages target, so the 10.x and 11.x lines run the same script.
tfm="$(dotnet msbuild "$repo_root/src/CodoMetis.ValueRanges/CodoMetis.ValueRanges.csproj" -getProperty:TargetFramework)"
tfm="$(echo "$tfm" | tr -d '[:space:]')"

if [[ -z "$feed" ]]; then
    feed="$work/feed"
    echo "==> Packing $version"
    dotnet build "$repo_root/CodoMetis.ValueRanges.slnx" -c Release --verbosity quiet
    dotnet pack "$repo_root/CodoMetis.ValueRanges.slnx" -c Release --no-build -o "$feed" --verbosity quiet
else
    feed="$(cd "$feed" && pwd)"
    echo "==> Using existing feed: $feed"
fi

# The SchemaKit satellite references a SchemaKit preview, and a stable package cannot depend on a
# prerelease (NU5104). So it ships beside a prerelease Version and is held back at a stable one while
# SchemaKit is a preview (#540; PackagingConventionTests holds the csproj condition). The feed must say
# the same: five packages at a prerelease Version, four and no satellite at a stable one.
satellite=CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit
schemakit_version="$(dotnet msbuild "$repo_root/src/$satellite/$satellite.csproj" -getProperty:SchemaKitVersion | tr -d '[:space:]')"
ids=(CodoMetis.ValueRanges CodoMetis.ValueRanges.NodaTime CodoMetis.ValueRanges.EFCore.PostgreSQL CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime)
if [[ "$version" == *-* || "$schemakit_version" != *-* ]]; then
    ids+=("$satellite")
elif ls "$feed/$satellite.$version.nupkg" >/dev/null 2>&1; then
    echo "FAILED: $satellite $version was packed at a stable Version beside SchemaKit $schemakit_version (NU5104)"
    exit 1
fi
for id in "${ids[@]}"; do
    ls "$feed/$id.$version.nupkg" >/dev/null
done

# Quiet while it works, but never silent when it does not: swallowing this output once hid an
# NU1101 behind a bare "exit code 1" in CI.
run() {
    if ! output="$("$@" 2>&1)"; then
        echo "FAILED: $*"
        echo "$output" | sed 's/^/    /'
        exit 1
    fi
}

assert_contains() {
    if grep -qF -- "$1" "$2"; then
        echo "  ok: $3"
    else
        echo "  FAIL: $3 (expected '$1' in $(basename "$2"))"
        failed=1
    fi
}

assert_absent() {
    if grep -qF -- "$1" "$2"; then
        echo "  FAIL: $3 (found '$1' in $(basename "$2"))"
        failed=1
    else
        echo "  ok: $3"
    fi
}

# A whole line, so an answer that gains a field or a range fails as surely as one that loses it.
# A whole line, so an answer that gains a field or a range fails as surely as one that loses it.
assert_line() {
    if grep -qxF -- "$1" "$2"; then
        echo "  ok: $3"
    else
        echo "  FAIL: $3 (expected the line '$1' in $(basename "$2"))"
        failed=1
    fi
}

# The one verdict and exit, so a consumer skipped on a line ends the script the same way as the last one.
finish() {
    [[ $failed -eq 0 ]] || { echo; echo "consumer smoke test FAILED"; exit 1; }
    echo
    echo "consumer smoke test passed ($version)"
    exit 0
}

# The release notes in each package are its version's section of its own CHANGELOG.md, in plain
# text, ending with a link to that changelog at the version's tag (#346). PackagingConventionTests
# compares a freshly generated nuspec with the section line for line; this reads the .nupkg itself,
# which in the release workflow's mode is the package about to be pushed. The first line of the
# section is checked in the plain form nuget.org shows: no heading marker, a link as `text (url)`,
# no backticks or bold, and XML-escaped as the nuspec holds it.
echo "==> Release notes in each package"
for id in "${ids[@]}"; do
    nuspec="$work/$id.nuspec"
    notes="$work/$id.notes"
    unzip -p "$feed/$id.$version.nupkg" "$id.nuspec" > "$nuspec"
    sed -n '/<releaseNotes>/,/<\/releaseNotes>/p' "$nuspec" > "$notes"
    first="$(awk -v heading="## [$version]" '
        index($0, heading) == 1 { inside = 1; next }
        inside && /^## / { exit }
        inside && NF { print; exit }' "$repo_root/src/$id/CHANGELOG.md" \
        | sed -E -e 's/^### //' -e 's/\[([^][]+)\]\((https?:\/\/[^()[:space:]]+)\)/\1 (\2)/g' -e 's/`//g' -e 's/\*\*//g' \
                 -e 's/&/\&amp;/g' -e 's/</\&lt;/g' -e 's/>/\&gt;/g')"
    if [[ -z "$first" ]]; then
        echo "  FAIL: $id: src/$id/CHANGELOG.md has no '## [$version]' section with a line in it"
        failed=1
    else
        assert_contains "<releaseNotes>$first" "$notes" "$id: release notes open with its '## [$version]' section"
    fi
    assert_contains "Full changelog: https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/v$version/src/$id/CHANGELOG.md</releaseNotes>" "$notes" "$id: release notes end with its changelog at v$version"
    assert_absent '`' "$notes" "$id: release notes hold no Markdown backticks"
    assert_absent '](' "$notes" "$id: release notes hold no Markdown links"
done

# Writes the consumer's nuget.config into the current directory.
#
# Source mapping, not just source ordering: this repository's own ids must come from the local feed
# and nowhere else, because these versions also exist on nuget.org and a published one satisfying
# the restore would mean testing something unrelated to the working tree. Everything else (EF Core,
# Npgsql, NodaTime) has to come from nuget.org, so restricting the whole restore to the local feed
# is not an option either — that fails with NU1101 on the transitive dependencies. <clear/> drops
# any machine-level sources.
write_nuget_config() {
    cat > nuget.config <<XML
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local">
      <package pattern="CodoMetis.ValueRanges*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
XML
}

# Creates a consumer project outside the repository and installs one package of this repository, plus
# any further packages from nuget.org given as id@version. Program.cs is written by the caller
# beforehand, at $work/<name>.cs. Restores, builds, runs, and leaves the program's
# output at $work/<name>.out and the resolved package graph at $work/<name>.packages.
scaffold_consumer() {
    local name="$1" package="$2" app="$work/$1"
    shift 2

    echo "==> $name: consumer project, $package"
    mkdir -p "$app"
    cd "$app"
    run dotnet new console --framework "$tfm" --output .
    write_nuget_config

    cp "$work/$name.cs" Program.cs

    # No --source flag: it would override the mapping above and restrict the whole restore,
    # transitive dependencies included, to the local feed.
    run dotnet add package "$package" --version "$version"
    local extra
    for extra in "$@"; do
        run dotnet add package "${extra%@*}" --version "${extra#*@}"
    done
    run dotnet build
    run dotnet list package --include-transitive
    echo "$output" > "$work/$name.packages"

    echo "==> $name: running the consumer"
    run dotnet run --no-build
    echo "$output" > "$work/$name.out"
    sed 's/^/      /' "$work/$name.out"
}

# ── Core only ─────────────────────────────────────────────────────────────────────────────────────

cat > "$work/core.cs" <<'CSHARP'
using System.Text.Json;
using CodoMetis.ValueRanges;
using CodoMetis.ValueRanges.Serialization;

// Literal round trip: parsed from PostgreSQL literal syntax, printed back in canonical form.
var parsed = Int32Range.Parse("[1,3]", null);
Console.WriteLine($"parsed={parsed}");

// The algebra, in memory.
var a = Int32Range.CreateFinite(1, 10);
var b = Int32Range.CreateFinite(5, 20);
Console.WriteLine($"intersect={a.Intersect(b)}");
Console.WriteLine($"overlaps={a.Overlaps(b)}");

// JSON through the shipped converters, both directions.
var json = new JsonSerializerOptions().AddRangeConverters();
var text = JsonSerializer.Serialize(a, json);
Console.WriteLine($"json={text}");
Console.WriteLine($"roundtrip={JsonSerializer.Deserialize<Int32Range>(text, json) == a}");

// JSON with nothing registered: the types carry their converters, so the literal is the default.
var bare = JsonSerializer.Serialize(new Dictionary<Int32Range, Int32Range> { [b] = a });
Console.WriteLine($"json-unregistered={bare}");
Console.WriteLine($"roundtrip-unregistered={JsonSerializer.Deserialize<Dictionary<Int32Range, Int32Range>>(bare)![b] == a}");

// The compiler knows a range's five kinds are all there are (#149): a switch over them has no last
// arm. The mark has to arrive with the package, so a missing one is an error here, not a warning.
#pragma warning error CS8509
var kind = parsed switch
{
    Int32Range.EmptyRange     => "empty",
    Int32Range.Finite         => "finite",
    Int32Range.UnboundedStart => "unbounded-start",
    Int32Range.UnboundedEnd   => "unbounded-end",
    Int32Range.Infinity       => "infinity",
};
Console.WriteLine($"kind={kind}");

// A value set: canonical order on construction, membership.
StringSet tags = ["b", "a", "b"];
Console.WriteLine($"set={tags}");
Console.WriteLine($"contains={tags.Contains("a")}");
CSHARP

scaffold_consumer core CodoMetis.ValueRanges

echo "==> core: asserting"
assert_contains "> CodoMetis.ValueRanges " "$work/core.packages" "the core package resolved from the feed"
assert_contains "parsed=[1,3]"    "$work/core.out" "a literal parses and prints back canonically"
assert_contains "intersect=[5,10]" "$work/core.out" "intersection is computed and canonical"
assert_contains "overlaps=True"   "$work/core.out" "overlap predicate"
assert_contains "kind=finite"     "$work/core.out" "a switch over the five kinds compiles with no last arm"
assert_contains 'json="[1,10]"'   "$work/core.out" "JSON converter writes the literal form"
assert_contains "roundtrip=True"  "$work/core.out" "JSON round trip is lossless"
assert_contains 'json-unregistered={"[5,20]":"[1,10]"}' "$work/core.out" "JSON without registration writes the literal, as value and as dictionary key"
assert_contains "roundtrip-unregistered=True" "$work/core.out" "JSON without registration round-trips"
assert_contains "set={a,b}"       "$work/core.out" "value set is canonical: sorted, de-duplicated"
assert_contains "contains=True"   "$work/core.out" "value set membership"

# ── Native AOT: core + NodaTime, published and run as a native binary ────────────────────────────

cat > "$work/aot.cs" <<'CSHARP'
using System.Collections;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodoMetis.ValueRanges;
using NodaTime;

var ctx = SmokeJson.Default;

void Case(string name, Func<string> run)
{
    try { Console.WriteLine($"{name}={run()}"); }
    catch (Exception e) { Console.WriteLine($"{name}=FAILED {e.GetType().Name}: {e.Message.Split('\n')[0]}"); }
}

var h1 = DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30));

// A union, its variant and a dictionary key: closed converters named by the types' attributes.
Case("aot-range", () => JsonSerializer.Serialize(h1, ctx.DateRange));
Case("aot-variant", () => JsonSerializer.Deserialize("\"[2026-01-01,2026-06-30]\"", ctx.Finite)!.ToString());
Case("aot-key", () => JsonSerializer.Serialize(new Dictionary<DateRange, int> { [h1] = 181 }, ctx.DictionaryDateRangeInt32));

// A switch over the five kinds with no last arm, over a core and a NodaTime range (#149): the closed
// mark arrives with each package, and the native binary takes the right arm.
#pragma warning error CS8509
Case("aot-kind", () => h1 switch
{
    DateRange.EmptyRange     => "empty",
    DateRange.Finite         => "finite",
    DateRange.UnboundedStart => "unbounded-start",
    DateRange.UnboundedEnd   => "unbounded-end",
    DateRange.Infinity       => "infinity",
});
Case("aot-noda-kind", () => LocalDateRange.CreateUnboundedEnd(new LocalDate(2026, 1, 1)) switch
{
    LocalDateRange.EmptyRange     => "empty",
    LocalDateRange.Finite         => "finite",
    LocalDateRange.UnboundedStart => "unbounded-start",
    LocalDateRange.UnboundedEnd   => "unbounded-end",
    LocalDateRange.Infinity       => "infinity",
});

// Range sets: each set type names its own closed converter (#275). Until 11.0.0 the set was one generic
// type, whose converter came from a registration, and before 9.0.0 from MakeGenericType, which failed here.
Case("aot-rangeset", () => JsonSerializer.Serialize(DateRangeSet.From([h1]), ctx.DateRangeSet));
// Only ever deserialized — no code in this program constructs these types.
Case("aot-rangeset-read", () => JsonSerializer.Deserialize("\"{[1,5],[7,10]}\"", ctx.Int32RangeSet)!.ToString());
Case("aot-noda-rangeset-read", () => JsonSerializer.Deserialize("\"{[2026-01-01,2026-01-31]}\"", ctx.LocalDateRangeSet)!.ToString());
Case("aot-wrapper", () =>
{
    var keys = StringSet<Key>.From(Key.Parse("users.read", null));
    var json = JsonSerializer.Serialize(keys, ctx.StringSetKey);
    return json + (JsonSerializer.Deserialize(json, ctx.StringSetKey) == keys ? " roundtrip" : " MISMATCH");
});
// A validated-wrapper set this program only ever deserializes.
Case("aot-wrapper-read", () => JsonSerializer.Deserialize("[2,1]", ctx.Int32SetCode) is { } codes ? codes.ToString() : "null");
// An element its Parse refuses today, held through IStoredValueRebuild, is still written (#1115): the set reaches
// the static FromStored through an instance bridge, which only a compiled program shows to work.
Case("aot-stored-rebuild", () => Int32Set<StoredCode>.From([StoredCode.FromStored(-7), StoredCode.Parse("5", null)]).ToString()
                               + " " + StringSet<StoredKey>.From([StoredKey.FromStored("old:key")]).ToString()
                               + " " + (Int32Set<StoredCode>.TryParse("{-7}", null, out _) ? "READ" : "refused as input"));
// The documented minimal context for a primitive set: the set and its element type, even string.
Case("aot-stringset", () =>
{
    var tags = StringSet.From("beta", "alpha");
    var json = JsonSerializer.Serialize(tags, ctx.StringSet);
    return json + (JsonSerializer.Deserialize(json, ctx.StringSet) == tags ? " roundtrip" : " MISMATCH");
});
// A double set writes PostgreSQL's float8out text through WriteRawValue: 2^-25 reads back exactly,
// where System.Text.Json's own writer prints a text one unit lower.
Case("aot-float64set", () =>
{
    var weights = Float64Set.From(1e23, 2.9802322387695312e-08);
    var json    = JsonSerializer.Serialize(weights, ctx.Float64Set);
    return json + (JsonSerializer.Deserialize(json, ctx.Float64Set) == weights ? " roundtrip" : " MISMATCH");
});
// A double-backed wrapper set this program only ever deserializes: its own closed converters.
Case("aot-float64set-wrapper-read", () => JsonSerializer.Deserialize("[1e23,2.9802322387695312e-08]", ctx.Float64SetRatio)!.ToString());
// The float family, read only: its own closed converters, and real's text (1e+06, never 1000000).
Case("aot-float32set-wrapper-read", () => JsonSerializer.Deserialize("[1000000,0.1]", ctx.Float32SetPortion)!.ToString());
// Through object: the serializer resolves the runtime type (the variant) from the context.
Case("aot-object", () => JsonSerializer.Serialize<object>(h1, ctx.Object));
// A closed temporal set reads its elements with the literal grammar: an offset is required.
Case("aot-dtoset", () => JsonSerializer.Serialize(
    JsonSerializer.Deserialize("[\"2026-01-01T09:30:00+01:00\"]", ctx.DateTimeOffsetSet)!, ctx.DateTimeOffsetSet));
Case("aot-dtoset-offsetless", () => JsonSerializer.Deserialize("[\"2026-01-01T09:30:00\"]", ctx.DateTimeOffsetSet)!.ToString());
// Declared as an interface: written through the runtime type's contract, which the context lists.
Case("aot-interface", () => JsonSerializer.Serialize(new Declared(h1, StringSet.From("alpha")), ctx.Declared));
// A union converter on the options reaches the variant through object, and reads into a variant.
var tagged = new SmokeJson(new JsonSerializerOptions { Converters = { new TaggedDateRange() } });
Case("aot-union-converter", () => JsonSerializer.Serialize<object>(h1, tagged.Object)
                                + " " + JsonSerializer.Deserialize("\"tag:[2026-01-01,2026-06-30]\"", tagged.Finite));
// Default options under AOT: reflection-based serialization is off, so every type throws — these
// included, typed or through object. A converter attribute does not bring the reflection back.
#pragma warning disable IL2026, IL3050 // The reflection-based overloads are what is tested.
Case("aot-default-options", () => string.Join(" ", new Func<string>[]
{
    () => JsonSerializer.Serialize(h1),
    () => JsonSerializer.Serialize((DateRange.Finite)h1),
    () => JsonSerializer.Serialize(DateRangeSet.From([h1])),
    () => JsonSerializer.Serialize(StringSet.From("alpha")),
    () => JsonSerializer.Serialize<object>(h1),
    () => JsonSerializer.Serialize<object>(StringSet.From("alpha")),
}.Select(write => { try { return "WROTE " + write(); } catch (Exception e) { return e.GetType().Name; } })));
#pragma warning restore IL2026, IL3050
#pragma warning disable IL2026 // TypeDescriptor is not trim-safe in general; the converter lookup is what is tested.
Case("aot-typeconverter", () => TypeDescriptor.GetConverter(typeof(Int64RangeSet)).ConvertFromInvariantString("{[1,5]}")!.ToString()!);
#pragma warning restore IL2026

// ── The 10.0.0 additions under AOT (#254) ──────────────────────────────────────────────────────────
// The float ranges: a value, a variant and a dictionary key, and range sets this program never builds
// (the closed-converter registration case). The texts are PostgreSQL's float8out and float4out.
var f64 = Float64Range.CreateFinite(0.1, 2.9802322387695312e-08 + 1);
Case("aot-f64-range", () => JsonSerializer.Serialize(f64, ctx.Float64Range));
Case("aot-f64-range-read", () => JsonSerializer.Deserialize("\"[1e23,2e23)\"", ctx.Float64Range)!.ToString());
Case("aot-f64-variant-read", () => JsonSerializer.Deserialize("\"[1.5,)\"", ctx.Float64RangeUnboundedEnd)!.ToString());
Case("aot-f64-key", () => JsonSerializer.Serialize(new Dictionary<Float64Range, int> { [f64] = 1 }, ctx.DictionaryFloat64RangeInt32));
Case("aot-f64-rangeset-read", () => JsonSerializer.Deserialize("\"{[1,2),[3,4)}\"", ctx.Float64RangeSet)!.ToString());
Case("aot-f32-range-read", () => JsonSerializer.Deserialize("\"[0.1,1e6)\"", ctx.Float32Range)!.ToString());
Case("aot-f32-rangeset-read", () => JsonSerializer.Deserialize("\"{[0.1,1e6)}\"", ctx.Float32RangeSet)!.ToString());
Case("aot-f32-set-read", () => JsonSerializer.Deserialize("[1000000,0.1]", ctx.Float32Set)!.ToString());
Case("aot-f64-nan-refused", () => JsonSerializer.Deserialize("\"[NaN,1)\"", ctx.Float64Range)!.ToString());

// IComparable in PostgreSQL's range order, the non-generic path included (Array.Sort over object, ArrayList).
object?[] boxed = [Int32Range.CreateFinite(5, 9), null, Int32Range.Empty, Int32Range.CreateUnboundedStart(3)];
Case("aot-icomparable-object-sort", () => { Array.Sort(boxed); return string.Join(" ", boxed.Select(b => b?.ToString() ?? "null")); });
var months = new List<DateRange> { DateRange.Month(2026, 3), DateRange.Empty, DateRange.Month(2026, 1) };
Case("aot-icomparable-generic-sort", () => { months.Sort(); return string.Join(" ", months); });
var boxedSets = new ArrayList { Int64RangeSet.Parse("{[5,6]}", null), Int64RangeSet.Parse("{[1,2]}", null) };
Case("aot-icomparable-rangeset-arraylist", () => { boxedSets.Sort(); return string.Join(" ", boxedSets.Cast<object>()); });
Case("aot-icomparable-comparer-default", () => Comparer<LocalDateRange>.Default.Compare(LocalDateRange.Month(2026, 1), LocalDateRange.Month(2026, 2)).ToString());

// Shift, Expand, Split and Values(step), through JSON where the result has a converter.
Case("aot-shift-int64", () => JsonSerializer.Serialize(Int64Range.CreateFinite(1, 10).Shift(5), ctx.Int64Range));
Case("aot-expand-decimal", () => JsonSerializer.Serialize(DecimalRange.CreateFinite(1.5m, 2.5m).Expand(0.25m), ctx.DecimalRange));
Case("aot-shift-float64", () => JsonSerializer.Serialize(Float64Range.CreateFinite(0.1, 0.2).Shift(0.1), ctx.Float64Range));
Case("aot-split-int64", () => JsonSerializer.Serialize(Int64Range.CreateFinite(1, 10).Split(4).ToList(), ctx.ListInt64Range));
Case("aot-split-float32", () => JsonSerializer.Serialize(Float32Range.CreateFinite(0f, 1f).Split(0.25f).ToList(), ctx.ListFloat32Range));
Case("aot-split-datetime", () => JsonSerializer.Serialize(DateTimeRange.CreateFinite(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc)).Split(TimeSpan.FromHours(4)).ToList(), ctx.ListDateTimeRange));
Case("aot-split-by-month", () => JsonSerializer.Serialize(DateRange.CreateFinite(new DateOnly(2026, 1, 15), new DateOnly(2026, 3, 10)).Split(DateRange.Month).ToList(), ctx.ListDateRange));
Case("aot-values-step-int32", () => string.Join(",", Int32Range.CreateFinite(1, 10).Values(3)));
Case("aot-shift-localdate", () => JsonSerializer.Serialize(LocalDateRange.Month(2026, 2).Shift(Period.FromMonths(1)), ctx.LocalDateRange));

// The calendar factories, core and NodaTime, and one as a dictionary key.
Case("aot-cal-date", () => string.Join(" ", DateRange.Month(2026, 2), DateRange.Quarter(2026, 4), DateRange.Year(2026), DateRange.IsoWeek(2026, 1), DateRange.IsoWeek(new DateOnly(2027, 1, 1))));
Case("aot-cal-noda", () => string.Join(" ", LocalDateRange.IsoWeek(2026, 53), LocalDateRange.Month(new LocalDate(2024, 2, 10)), YearMonthRange.Quarter(2026, 2)));
Case("aot-cal-json", () => JsonSerializer.Serialize(new Dictionary<YearMonthRange, LocalDateRange> { [YearMonthRange.Quarter(2026, 1)] = LocalDateRange.IsoWeek(2026, 1) }, ctx.DictionaryYearMonthRangeLocalDateRange));

// Gap, Gaps and the aggregates, over ranges and over sets.
Case("aot-gaps", () => DateRangeSet.Parse("{[2026-01-01,2026-01-05],[2026-01-10,2026-01-12]}", null).Gaps().ToString());
Case("aot-gap", () => Int32Range.CreateFinite(1, 3).Gap(Int32Range.CreateFinite(10, 12)).ToString());
Case("aot-range-agg", () => JsonSerializer.Serialize(new[] { Float64Range.CreateFinite(1, 2), Float64Range.CreateFinite(1.5, 3) }.RangeAgg(), ctx.Float64RangeSet));
Case("aot-range-intersect-agg-sets", () => new[] { Int32RangeSet.Parse("{[1,2]}", null), Int32RangeSet.Parse("{[2,5]}", null) }.RangeIntersectAgg()!.ToString());

// The set type of a range, with no type argument written (#275): Union and Except read it from the range's
// IRangeSetProducer, and the aggregates over sets infer it from the source. A NodaTime set is declared,
// built and serialized, where the cases above only read one.
Case("aot-union", () => { Int32RangeSet both = Int32Range.CreateFinite(1, 3).Union(Int32Range.CreateFinite(7, 9)); return both.ToString(); });
Case("aot-except-variant", () => { var whole = (Int64Range.Finite)Int64Range.CreateFinite(1, 9); Int64RangeSet rest = whole.Except(Int64Range.CreateFinite(4, 6)); return rest.ToString(); });
Case("aot-noda-rangeset", () =>
{
    YearMonthRangeSet quarters = YearMonthRange.Quarter(2026, 1).Union(YearMonthRange.Quarter(2026, 3));
    var json = JsonSerializer.Serialize(quarters, ctx.YearMonthRangeSet);
    return json + " " + (JsonSerializer.Deserialize(json, ctx.YearMonthRangeSet)!.Equals(quarters) ? "roundtrip" : "MISMATCH");
});
Case("aot-range-agg-sets", () => new[] { InstantRangeSet.Empty, InstantRangeSet.Infinite }.RangeAgg().ToString());
// The aggregates over ranges are two generic methods since #549, closed here over a value-type element
// (Int32Range) and a NodaTime one, with a null from a nullable source skipped (#554).
Case("aot-generic-range-agg", () => { Int32Range?[] seats = [Int32Range.CreateFinite(1, 3), null, Int32Range.CreateFinite(3, 8)]; Int32RangeSet taken = seats.RangeAgg(); return taken + " " + seats.RangeIntersectAgg(); });
Case("aot-generic-range-agg-noda", () => { LocalDateRange?[] stays = [null, LocalDateRange.Month(2026, 1), LocalDateRange.CreateFinite(new LocalDate(2026, 1, 20), new LocalDate(2026, 2, 5))]; LocalDateRangeSet days = stays.RangeAgg(); return days + " " + stays.RangeIntersectAgg(); });
Case("aot-collection-expression", () => { TimeRangeSet overnight = [TimeRange.CreateUnboundedEnd(new TimeOnly(22, 0)), TimeRange.CreateUnboundedStart(new TimeOnly(6, 0))]; return overnight.Count + " " + overnight.Contains(new TimeOnly(23, 0)); });

// The span forms (#41): interpolation and Utf8.TryWrite call TryFormat, and generic code reaches it and
// TryFormatValue through the factory interfaces, a wrapper arity over a value type included (Int32Set<Code>,
// whose instantiation nothing else here creates), and a destination too small gets false and 0.
static string SpanChars<TValue>(TValue value) where TValue : ISpanFormattable
{
    Span<char> buffer = stackalloc char[128];
    Span<char> tiny   = stackalloc char[2];
    return value.TryFormat(buffer, out var n, default, null) && !value.TryFormat(tiny, out var cut, default, null) && cut == 0
        ? new string(buffer[..n]) : "MISMATCH";
}
static string SpanUtf8<TValue>(TValue value) where TValue : IUtf8SpanFormattable
{
    Span<byte> buffer = stackalloc byte[128];
    return value.TryFormat(buffer, out var n, default, null) ? $"{System.Text.Encoding.UTF8.GetString(buffer[..n])}:{n}" : "FAILED";
}
static string RangeElement<TRange, T>(T value) where TRange : CodoMetis.ValueRanges.Core.IRangeFactory<TRange, T> where T : struct, IComparable<T>, IEquatable<T>
{
    Span<char> buffer = stackalloc char[64];
    return TRange.TryFormatValue(value, buffer, out var n, default, null) ? new string(buffer[..n]) : "FAILED";
}
static string SetElement<TSet, T>(T value) where TSet : CodoMetis.ValueRanges.Core.IValueSetFactory<TSet, T>, CodoMetis.ValueRanges.Core.IValueSet<T> where T : IEquatable<T>
{
    Span<char> buffer = stackalloc char[64];
    return TSet.TryFormatValue(value, buffer, out var n, default, null) ? new string(buffer[..n]) : "FAILED";
}
Case("aot-tryformat", () => string.Join(" ", SpanChars(h1), SpanChars(Int32Range.CreateUnboundedEnd(3)), SpanChars(LocalDateRangeSet.From([LocalDateRange.Month(2026, 2)])), SpanChars(Int32Set<Code>.From(new Code(2), new Code(1))), SpanChars(YearMonthSet.From(new YearMonth(2026, 3)))));
Case("aot-tryformat-utf8", () => string.Join(" ", SpanUtf8(h1), SpanUtf8(StringSet.From("b", "a c")), SpanUtf8(InstantRangeSet.Empty), SpanUtf8(StringSet.From("\u20AC")).Split(':')[1]));
Case("aot-tryformat-interpolation", () =>
{
    Span<byte> utf8 = stackalloc byte[128];
    var written = System.Text.Unicode.Utf8.TryWrite(utf8, $"{Int64RangeSet.Parse("{[1,5],[7,10]}", null)}|{DecimalSet.From(1.5m)}", out var n);
    return $"{h1}|{TimeSet.From(new TimeOnly(9, 30))} {(written ? System.Text.Encoding.UTF8.GetString(utf8[..n]) : "FAILED")}";
});
Case("aot-tryformatvalue", () => string.Join(" ", RangeElement<Float64Range, double>(0.1), RangeElement<LocalDateRange, LocalDate>(new LocalDate(2026, 1, 2)), SetElement<Int32Set<Code>, Code>(new Code(7)), SetElement<LocalTimeSet, LocalTime>(new LocalTime(9, 30))));

public sealed record Declared(CodoMetis.ValueRanges.Core.IRange<DateOnly> Period, CodoMetis.ValueRanges.Core.IValueSet<string> Tags);

public sealed class TaggedDateRange : JsonConverter<DateRange>
{
    public override DateRange Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => DateRange.Parse(reader.GetString()!["tag:".Length..], null);

    public override void Write(Utf8JsonWriter writer, DateRange value, JsonSerializerOptions options)
        => writer.WriteStringValue($"tag:{value}");
}

public readonly record struct Key(string Value) : IFormattable, IParsable<Key>
{
    public static Key Parse(string s, IFormatProvider? provider) => new(s);
    public static bool TryParse(string? s, IFormatProvider? provider, out Key result) { result = new(s ?? ""); return s is not null; }
    public string ToString(string? format, IFormatProvider? formatProvider) => Value;
}

[JsonSerializable(typeof(DateRange))]
[JsonSerializable(typeof(DateRange.Finite))]
[JsonSerializable(typeof(Dictionary<DateRange, int>))]
[JsonSerializable(typeof(DateRangeSet))]
[JsonSerializable(typeof(Int32RangeSet))]
[JsonSerializable(typeof(LocalDateRangeSet))]
[JsonSerializable(typeof(YearMonthRangeSet))]
[JsonSerializable(typeof(StringSet<Key>))]
[JsonSerializable(typeof(Key))]
[JsonSerializable(typeof(Int32Set<Code>))]
[JsonSerializable(typeof(Code))]
[JsonSerializable(typeof(StringSet))]
[JsonSerializable(typeof(Float64Set))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(Float64Set<Ratio>))]
[JsonSerializable(typeof(Ratio))]
[JsonSerializable(typeof(Float32Set<Portion>))]
[JsonSerializable(typeof(Portion))]
[JsonSerializable(typeof(float))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(object))]
[JsonSerializable(typeof(DateTimeOffsetSet))]
[JsonSerializable(typeof(Float64Range))]
[JsonSerializable(typeof(Float64Range.UnboundedEnd), TypeInfoPropertyName = "Float64RangeUnboundedEnd")]
[JsonSerializable(typeof(Dictionary<Float64Range, int>))]
[JsonSerializable(typeof(Float64RangeSet))]
[JsonSerializable(typeof(Float32Range))]
[JsonSerializable(typeof(Float32RangeSet))]
[JsonSerializable(typeof(Float32Set))]
[JsonSerializable(typeof(Int64Range))]
[JsonSerializable(typeof(DecimalRange))]
[JsonSerializable(typeof(List<Int64Range>))]
[JsonSerializable(typeof(List<Float32Range>))]
[JsonSerializable(typeof(List<DateTimeRange>))]
[JsonSerializable(typeof(List<DateRange>))]
[JsonSerializable(typeof(LocalDateRange))]
[JsonSerializable(typeof(Dictionary<YearMonthRange, LocalDateRange>))]
[JsonSerializable(typeof(DateTimeOffset))]
[JsonSerializable(typeof(Declared))]
internal partial class SmokeJson : JsonSerializerContext;

public readonly record struct Ratio(double Value) : IFormattable, IParsable<Ratio>, IComparable<Ratio>
{
    public static Ratio Parse(string s, IFormatProvider? provider) => new(double.Parse(s, System.Globalization.CultureInfo.InvariantCulture));
    public static bool TryParse(string? s, IFormatProvider? provider, out Ratio result)
    {
        var ok = double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v);
        result = new(v);
        return ok;
    }
    public int CompareTo(Ratio other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
}

public readonly record struct Portion(float Value) : IFormattable, IParsable<Portion>, IComparable<Portion>
{
    public static Portion Parse(string s, IFormatProvider? provider) => new(float.Parse(s, System.Globalization.CultureInfo.InvariantCulture));
    public static bool TryParse(string? s, IFormatProvider? provider, out Portion result)
    {
        var ok = float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v);
        result = new(v);
        return ok;
    }
    public int CompareTo(Portion other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
}

public readonly record struct StoredCode(int Value) : IFormattable, IParsable<StoredCode>, IComparable<StoredCode>, CodoMetis.ValueRanges.Core.IStoredValueRebuild<StoredCode, int>
{
    public static StoredCode FromStored(int stored) => new(stored);
    public static StoredCode Parse(string s, IFormatProvider? provider)
        => int.Parse(s, System.Globalization.CultureInfo.InvariantCulture) is var v && v < 0 ? throw new FormatException("Negative codes are refused today.") : new(v);
    public static bool TryParse(string? s, IFormatProvider? provider, out StoredCode result)
    {
        var ok = int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0;
        result = new(v);
        return ok;
    }
    public int CompareTo(StoredCode other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public readonly record struct StoredKey(string Value) : IFormattable, IParsable<StoredKey>, CodoMetis.ValueRanges.Core.IStoredValueRebuild<StoredKey, string>
{
    public static StoredKey FromStored(string stored) => new(stored);
    public static StoredKey Parse(string s, IFormatProvider? provider)
        => s.StartsWith("old:", StringComparison.Ordinal) ? throw new FormatException("Old keys are refused today.") : new(s);
    public static bool TryParse(string? s, IFormatProvider? provider, out StoredKey result) { result = new(s ?? ""); return s is not null && !s.StartsWith("old:", StringComparison.Ordinal); }
    public string ToString(string? format, IFormatProvider? formatProvider) => Value;
}

public readonly record struct Code(int Value) : IFormattable, IParsable<Code>, IComparable<Code>
{
    public static Code Parse(string s, IFormatProvider? provider) => new(int.Parse(s, System.Globalization.CultureInfo.InvariantCulture));
    public static bool TryParse(string? s, IFormatProvider? provider, out Code result)
    {
        var ok = int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var v);
        result = new(v);
        return ok;
    }
    public int CompareTo(Code other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
CSHARP

scaffold_consumer aot CodoMetis.ValueRanges.NodaTime

echo "==> aot: publishing with Native AOT"
rid="$(dotnet --info | awk '/^ *RID:/ { print $2; exit }')"
{
    echo '<Project><ItemGroup>'
    for arg in ${SMOKE_AOT_LINKER_ARGS:-}; do echo "  <LinkerArg Include=\"$arg\" />"; done
    echo '</ItemGroup></Project>'
} > "$work/aot/Directory.Build.targets"
run dotnet publish "$work/aot" -c Release -r "$rid" -p:PublishAot=true -p:TrimmerSingleWarn=false -o "$work/aot/native"
echo "$output" > "$work/aot.publish"
"$work/aot/native/aot" > "$work/aot.native.out" 2>&1 || true
sed 's/^/      /' "$work/aot.native.out"

echo "==> aot: asserting"
if grep -E "warning IL[0-9]+" "$work/aot.publish" | grep -q "CodoMetis"; then
    echo "  FAIL: the packages raise trim/AOT warnings in a consumer's publish"
    grep -E "warning IL[0-9]+" "$work/aot.publish" | grep "CodoMetis" | sed 's/^/      /'
    failed=1
else
    echo "  ok: no trim/AOT warnings from the packages"
fi
assert_contains 'aot-range="[2026-01-01,2026-06-30]"'          "$work/aot.native.out" "AOT: a range serializes through its attribute"
assert_contains 'aot-variant=[2026-01-01,2026-06-30]'          "$work/aot.native.out" "AOT: a variant deserializes"
assert_contains 'aot-key={"[2026-01-01,2026-06-30]":181}'      "$work/aot.native.out" "AOT: a range is a dictionary key"
assert_contains 'aot-kind=finite'                              "$work/aot.native.out" "AOT: a switch over the five kinds compiles with no last arm"
assert_contains 'aot-noda-kind=unbounded-end'                  "$work/aot.native.out" "AOT: so does one over a NodaTime range"
assert_contains 'aot-generic-range-agg={[1,8]} [3,3]'           "$work/aot.native.out" "AOT: RangeAgg and RangeIntersectAgg over ranges are generic, a null skipped"
assert_contains 'aot-generic-range-agg-noda={[2026-01-01,2026-02-05]} [2026-01-20,2026-01-31]' "$work/aot.native.out" "AOT: the same over NodaTime ranges"
assert_contains 'aot-rangeset="{[2026-01-01,2026-06-30]}"'     "$work/aot.native.out" "AOT: a range set serializes"
assert_contains 'aot-rangeset-read={[1,5],[7,10]}'             "$work/aot.native.out" "AOT: a range set the program never constructs deserializes"
assert_contains 'aot-noda-rangeset-read={[2026-01-01,2026-01-31]}' "$work/aot.native.out" "AOT: a NodaTime range set the program never constructs deserializes"
assert_contains 'aot-wrapper=["users.read"] roundtrip'         "$work/aot.native.out" "AOT: a validated-wrapper set round-trips"
assert_contains 'aot-stored-rebuild={-7,5} {old:key} refused as input' "$work/aot.native.out" "AOT: a set writes an element its Parse refuses, through IStoredValueRebuild"
assert_contains 'aot-wrapper-read={1,2}'                       "$work/aot.native.out" "AOT: a validated-wrapper set the program never constructs deserializes"
assert_contains 'aot-stringset=["alpha","beta"] roundtrip'     "$work/aot.native.out" "AOT: a primitive set round-trips through the documented minimal context"
assert_contains 'aot-float64set=[2.9802322387695312e-08,9.999999999999999e+22] roundtrip' "$work/aot.native.out" "AOT: a Float64Set writes PostgreSQL's text and round-trips 2^-25"
assert_contains 'aot-float64set-wrapper-read={2.9802322387695312e-08,9.999999999999999e+22}' "$work/aot.native.out" "AOT: a Float64Set<T> the program never constructs deserializes"
assert_contains 'aot-float32set-wrapper-read={0.1,1e+06}' "$work/aot.native.out" "AOT: a Float32Set<T> the program never constructs deserializes and prints real's text"
assert_contains 'aot-object="[2026-01-01,2026-06-30]"'         "$work/aot.native.out" "AOT: a range serializes through object"
assert_contains 'aot-dtoset=["2026-01-01T09:30:00+01:00"]'     "$work/aot.native.out" "AOT: a DateTimeOffsetSet round-trips"
assert_contains 'aot-dtoset-offsetless=FAILED JsonException'   "$work/aot.native.out" "AOT: a DateTimeOffsetSet element without an offset is refused"
assert_contains 'aot-default-options=InvalidOperationException InvalidOperationException InvalidOperationException InvalidOperationException InvalidOperationException InvalidOperationException' "$work/aot.native.out" "AOT: default options throw InvalidOperationException for a range, a variant, a range set and a value set, typed or through object"
assert_contains 'aot-typeconverter={[1,5]}'                    "$work/aot.native.out" "AOT: TypeConverter for a range set the program never constructs"
assert_contains 'aot-interface={"Period":"[2026-01-01,2026-06-30]","Tags":["alpha"]}' "$work/aot.native.out" "AOT: interface-declared properties write through the runtime type"
assert_contains 'aot-union-converter="tag:[2026-01-01,2026-06-30]" [2026-01-01,2026-06-30]' "$work/aot.native.out" "AOT: a union converter on the options reaches the variant"
assert_contains 'aot-f64-range="[0.1,1.0000000298023224)"' "$work/aot.native.out" "AOT: a Float64Range serializes as float8out text"
assert_contains 'aot-f64-range-read=[9.999999999999999e+22,1.9999999999999998e+23)' "$work/aot.native.out" "AOT: a Float64Range deserializes"
assert_contains 'aot-f64-variant-read=[1.5,)' "$work/aot.native.out" "AOT: a Float64Range variant deserializes"
assert_contains 'aot-f64-key={"[0.1,1.0000000298023224)":1}' "$work/aot.native.out" "AOT: a Float64Range is a dictionary key"
assert_contains 'aot-f64-rangeset-read={[1,2),[3,4)}' "$work/aot.native.out" "AOT: a Float64RangeSet the program never constructs deserializes"
assert_contains 'aot-f32-range-read=[0.1,1e+06)' "$work/aot.native.out" "AOT: a Float32Range deserializes and prints float4out text"
assert_contains 'aot-f32-rangeset-read={[0.1,1e+06)}' "$work/aot.native.out" "AOT: a Float32RangeSet the program never constructs deserializes"
assert_contains 'aot-f32-set-read={0.1,1e+06}' "$work/aot.native.out" "AOT: a Float32Set deserializes"
assert_contains 'aot-f64-nan-refused=FAILED JsonException' "$work/aot.native.out" "AOT: a NaN bound is refused"
assert_contains 'aot-icomparable-object-sort=null empty (,2] [5,9]' "$work/aot.native.out" "AOT: Array.Sort over object uses the non-generic IComparable"
assert_contains 'aot-icomparable-generic-sort=empty [2026-01-01,2026-01-31] [2026-03-01,2026-03-31]' "$work/aot.native.out" "AOT: List<DateRange>.Sort uses the range order"
assert_contains 'aot-icomparable-rangeset-arraylist={[1,2]} {[5,6]}' "$work/aot.native.out" "AOT: ArrayList.Sort over range sets"
assert_contains 'aot-icomparable-comparer-default=-1' "$work/aot.native.out" "AOT: Comparer<LocalDateRange>.Default"
assert_contains 'aot-shift-int64="[6,15]"' "$work/aot.native.out" "AOT: Shift"
assert_contains 'aot-expand-decimal="[1.25,2.75)"' "$work/aot.native.out" "AOT: Expand"
assert_contains 'aot-shift-float64="[0.2,0.30000000000000004)"' "$work/aot.native.out" "AOT: Shift on a Float64Range is IEEE addition"
assert_contains 'aot-split-int64=["[1,4]","[5,8]","[9,10]"]' "$work/aot.native.out" "AOT: Split on a discrete range"
assert_contains 'aot-split-float32=["[0,0.25)","[0.25,0.5)","[0.5,0.75)","[0.75,1)"]' "$work/aot.native.out" "AOT: Split on a Float32Range"
assert_contains 'aot-split-datetime=["[2026-01-01T00:00:00.0000000Z,2026-01-01T04:00:00.0000000Z)","[2026-01-01T04:00:00.0000000Z,2026-01-01T08:00:00.0000000Z)","[2026-01-01T08:00:00.0000000Z,2026-01-01T12:00:00.0000000Z)"]' "$work/aot.native.out" "AOT: Split by a TimeSpan"
assert_contains 'aot-split-by-month=["[2026-01-15,2026-01-31]","[2026-02-01,2026-02-28]","[2026-03-01,2026-03-10]"]' "$work/aot.native.out" "AOT: Split(DateRange.Month)"
assert_contains 'aot-values-step-int32=1,4,7,10' "$work/aot.native.out" "AOT: Values(step)"
assert_contains 'aot-shift-localdate="[2026-03-01,2026-03-31]"' "$work/aot.native.out" "AOT: Shift by a NodaTime Period"
assert_contains 'aot-cal-date=[2026-02-01,2026-02-28] [2026-10-01,2026-12-31] [2026-01-01,2026-12-31] [2025-12-29,2026-01-04] [2026-12-28,2027-01-03]' "$work/aot.native.out" "AOT: the DateRange calendar factories"
assert_contains 'aot-cal-noda=[2026-12-28,2027-01-03] [2024-02-01,2024-02-29] [2026-04,2026-06]' "$work/aot.native.out" "AOT: the NodaTime calendar factories"
assert_contains 'aot-cal-json={"[2026-01,2026-03]":"[2025-12-29,2026-01-04]"}' "$work/aot.native.out" "AOT: calendar ranges as JSON key and value"
assert_contains 'aot-gaps={[2026-01-06,2026-01-09]}' "$work/aot.native.out" "AOT: Gaps"
assert_contains 'aot-gap=[4,9]' "$work/aot.native.out" "AOT: Gap"
assert_contains 'aot-range-agg="{[1,3)}"' "$work/aot.native.out" "AOT: RangeAgg over Float64Range"
assert_contains 'aot-range-intersect-agg-sets={[2,2]}' "$work/aot.native.out" "AOT: RangeIntersectAgg over range sets"
assert_contains 'aot-union={[1,3],[7,9]}' "$work/aot.native.out" "AOT: Union of two ranges is the range's set type, no type argument"
assert_contains 'aot-except-variant={[1,3],[7,9]}' "$work/aot.native.out" "AOT: Except on a sealed variant is the range's set type"
assert_contains 'aot-noda-rangeset="{[2026-01,2026-03],[2026-07,2026-09]}" roundtrip' "$work/aot.native.out" "AOT: a NodaTime range set is built from two ranges, serializes and reads back"
assert_contains 'aot-range-agg-sets={(,)}' "$work/aot.native.out" "AOT: RangeAgg over range sets infers the set type"
assert_contains 'aot-collection-expression=2 True' "$work/aot.native.out" "AOT: a collection expression builds a range set through the type's own From"
assert_contains 'aot-tryformat=[2026-01-01,2026-06-30] [3,) {[2026-02-01,2026-02-28]} {1,2} {2026-03}' "$work/aot.native.out" "AOT: TryFormat on a range, a NodaTime range set and a wrapper set, generic over ISpanFormattable (#41)"
assert_contains 'aot-tryformat-utf8=[2026-01-01,2026-06-30]:23 {"a c",b}:9 {}:2 5' "$work/aot.native.out" "AOT: the UTF-8 TryFormat counts bytes, quoting included (#41)"
assert_contains 'aot-tryformat-interpolation=[2026-01-01,2026-06-30]|{09:30:00.0000000} {[1,5],[7,10]}|{1.5}' "$work/aot.native.out" "AOT: interpolation and Utf8.TryWrite write the literal (#41)"
assert_contains 'aot-tryformatvalue=0.1 2026-01-02 7 09:30:00' "$work/aot.native.out" "AOT: TryFormatValue through the factory interfaces, a wrapper arity's included (#41)"

# ── EF Core + NodaTime satellite: the whole dependency chain ──────────────────────────────────────

cat > "$work/postgres.cs" <<'CSHARP'
using CodoMetis.ValueRanges;
using Microsoft.EntityFrameworkCore;
using NodaTime;

await using var db = new SmokeContext();

// Constants inline, so they render as SQL literals through the package's own literal generation
// rather than binding as parameters.
Console.WriteLine("bcl=" + db.Bookings.Where(x => x.Period.Contains(new DateOnly(2024, 6, 15))).ToQueryString());
Console.WriteLine("noda=" + db.Bookings.Where(x => x.Stay.Contains(new LocalDate(2024, 6, 15))).ToQueryString());
Console.WriteLine("set=" + db.Bookings.Where(x => x.Tags.Contains("x")).ToQueryString());

public sealed class Booking
{
    public int Id { get; set; }

    // Core package: BCL range -> daterange.
    public DateRange Period { get; set; } = DateRange.Empty;

    // NodaTime satellite: NodaTime range -> daterange, via the NodaTime EF satellite.
    public LocalDateRange Stay { get; set; } = LocalDateRange.Empty;

    // Value set -> text[].
    public StringSet Tags { get; set; } = StringSet.Empty;
}

public sealed class SmokeContext : DbContext
{
    public DbSet<Booking> Bookings => Set<Booking>();

    // ToQueryString never opens the connection; the connection string only has to parse.
    protected override void OnConfiguring(DbContextOptionsBuilder options)
        => options.UseNpgsql("Host=localhost;Database=smoke", npgsql => npgsql.UseValueRangesNodaTime());
}
CSHARP

scaffold_consumer postgres CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime

echo "==> postgres: asserting"
# The nuspec dependency chain: installing the top satellite must bring every package at this
# version, from the local feed (source mapping guarantees the feed; this guarantees the chain).
for id in CodoMetis.ValueRanges CodoMetis.ValueRanges.NodaTime CodoMetis.ValueRanges.EFCore.PostgreSQL CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime; do
    assert_contains "> $id " "$work/postgres.packages" "$id resolved through the dependency chain"
    if grep -F "> $id " "$work/postgres.packages" | grep -qvF " $version"; then
        echo "  FAIL: $id resolved at a version other than $version"
        grep -F "> $id " "$work/postgres.packages" | sed 's/^/      /'
        failed=1
    fi
done
# The translations only exist if the plugins registered from the packaged assemblies; without them
# EF would refuse the query or evaluate it on the client, and neither prints these operators.
assert_contains '"Period" @> DATE '"'"'2024-06-15'"'"'' "$work/postgres.out" "BCL range predicate translates to @> (core plugin)"
assert_contains '"Stay" @> DATE '"'"'2024-06-15'"'"''   "$work/postgres.out" "NodaTime range predicate translates to @> (NodaTime satellite)"
assert_contains '"Tags" @> ARRAY['"'"'x'"'"']::text[]'  "$work/postgres.out" "value set membership translates to array containment"

# ── The walkthrough: samples/Bookings as a web app against PostgreSQL ────────────────────────────
#
# docs/walkthrough.md quotes this sample, and WalkthroughSampleConventionTests holds the quotes to its
# source. This runs it the way a reader would: copied out of the repository, its package reference and
# target framework moved to the version under test and this line's, built against the feed, started against a PostgreSQL container,
# and driven over HTTP. Every response the walkthrough shows is asserted here as
# a whole line, with the SQL EF Core logs and the rows PostgreSQL stores, so a changed answer fails
# even when every request still succeeds.
# Stops the walkthrough's app and container. The EXIT trap would too, but not before the remaining consumers ran.
stop_walkthrough() {
    if [[ -n "$app_pid" ]]; then
        kill "$app_pid" 2>/dev/null || true
        wait "$app_pid" 2>/dev/null || true
        app_pid=""
    fi
    if [[ -n "$postgres_container" ]]; then
        docker rm -f "$postgres_container" >/dev/null 2>&1 || true
        postgres_container=""
    fi
}

# $1 is "line" (the sample moved to the version under test and this line's framework, built against the
# feed) or "pinned" (the sample as it is checked in: the release it names, from nuget.org, on that
# release's framework). The requests and the assertions are the same for both.
walkthrough_consumer() {
    local mode="$1"
    local name="walkthrough" label="the version under test" app_tfm="$tfm" app_version="$version" origin="the feed"
    if [[ "$mode" == pinned ]]; then
        name="walkthrough-pinned" label="as checked in" app_tfm="$sample_tfm" app_version="$sample_version" origin="nuget.org"
    fi
    local app="$work/$name" out="$work/$name.out" log="$work/$name.log" stored="$work/$name.stored"
    local image="${VALUERANGES_POSTGRES_IMAGE:-postgres:16-alpine}"

    echo "==> walkthrough ($label): samples/Bookings, CodoMetis.ValueRanges.EFCore.PostgreSQL $app_version, $app_tfm"
    cp -R "$repo_root/samples/Bookings" "$app"
    rm -rf "${app:?}/bin" "${app:?}/obj"
    cd "$app"
    if [[ "$mode" == pinned ]]; then
        # What a reader gets who copies the project: the release it names, from nuget.org alone. The
        # packages of the working tree play no part, so no source mapping to the feed.
        cat > nuget.config <<XML
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
XML
    else
        write_nuget_config
        # The sample in the repository names the newest release on nuget.org and the framework it targets,
        # so it restores anywhere. Here it moves to the version under test and this line's framework.
        sed -i.bak "s|<TargetFramework>[^<]*</TargetFramework>|<TargetFramework>$tfm</TargetFramework>|" Bookings.csproj
        rm -f Bookings.csproj.bak
        grep -qF "<TargetFramework>$tfm</TargetFramework>" Bookings.csproj || { echo "  FAIL: walkthrough: could not retarget Bookings.csproj to $tfm"; failed=1; return; }
        run dotnet add package CodoMetis.ValueRanges.EFCore.PostgreSQL --version "$version"
    fi
    run dotnet build
    run dotnet list package --include-transitive
    echo "$output" > "$work/$name.packages"

    # Which API the sample was compiled against. docs/walkthrough.md shows the availability code once per
    # package line, and the sample holds both under #if: the 10.x packages have one generic set type,
    # RangeSet<DateRange, DateOnly>, and from 11.0.0 each range type has its own, DateRangeSet (#275). The
    # type names are in the assembly's metadata, so a build that took the other branch fails here.
    local dll="$app/bin/Debug/$app_tfm/Bookings.dll" major="${app_tfm#net}"
    major="${major%%.*}"
    if (( major >= 11 )); then
        assert_contains 'DateRangeSet' "$dll" "walkthrough ($label): built against the 11.x API, DateRangeSet"
        assert_absent 'RangeSet`2' "$dll" "walkthrough ($label): the 10.x RangeSet<TRange, T> is not referenced"
    else
        assert_contains 'RangeSet`2' "$dll" "walkthrough ($label): built against the 10.x API, RangeSet<DateRange, DateOnly>"
        assert_absent 'DateRangeSet' "$dll" "walkthrough ($label): the 11.x DateRangeSet is not referenced"
    fi

    # The pinned sample runs where its runtime is installed. Elsewhere it stops here, built and checked
    # for its API: CI installs this line's SDK alone, and the answers are asserted on this line's build.
    if [[ "$mode" == pinned ]] && ! dotnet --list-runtimes | grep -qF "Microsoft.AspNetCore.App ${app_tfm#net}."; then
        echo "  walkthrough ($label): built; not run, no ${app_tfm} runtime is installed here"
        return
    fi

    if ! docker info >/dev/null 2>&1; then
        if [[ "${CI:-}" == "true" ]]; then
            echo "  FAIL: walkthrough ($label): Docker is unavailable, and CI=true makes the live consumer mandatory"
            failed=1
        else
            echo "==> walkthrough ($label): built; not run, Docker is unavailable (CI=true makes this a failure)"
        fi
        return
    fi

    # Published on a free loopback port. The wait is for a TCP connection, not the socket: the image's
    # entrypoint runs initdb behind a temporary server that listens on the socket only, then restarts.
    postgres_container="$(docker run -d -e POSTGRES_PASSWORD=postgres -e POSTGRES_DB=bookings -p 127.0.0.1::5432 "$image")"
    local port="" i
    for i in $(seq 1 60); do
        if docker exec "$postgres_container" pg_isready -h 127.0.0.1 -U postgres -q 2>/dev/null; then
            port="$(docker port "$postgres_container" 5432/tcp | head -1 | sed 's/.*://')"
            break
        fi
        sleep 1
    done
    if [[ -z "$port" ]]; then
        echo "  FAIL: walkthrough: PostgreSQL ($image) did not accept connections within 60 seconds"
        docker logs "$postgres_container" 2>&1 | tail -20 | sed 's/^/      /'
        stop_walkthrough
        failed=1
        return
    fi

    # Port 0: Kestrel picks a free one and logs it. The app migrates and seeds on startup. The built
    # assembly rather than `dotnet run`, so the process stopped below is the app itself.
    ConnectionStrings__Bookings="Host=127.0.0.1;Port=$port;Database=bookings;Username=postgres;Password=postgres" \
    ASPNETCORE_URLS="http://127.0.0.1:0" \
        dotnet "bin/Debug/$app_tfm/Bookings.dll" > "$log" 2>&1 &
    app_pid=$!
    local base=""
    for i in $(seq 1 120); do
        base="$(sed -n 's/.*Now listening on: \(http:[^ ]*\).*/\1/p' "$log" | head -1)"
        [[ -n "$base" ]] && break
        kill -0 "$app_pid" 2>/dev/null || break
        sleep 0.5
    done
    if [[ -z "$base" ]]; then
        echo "  FAIL: walkthrough: the app did not start"
        tail -40 "$log" | sed 's/^/      /'
        stop_walkthrough
        failed=1
        return
    fi

    # One line per request: its name, the status code, the body.
    call() {
        local name="$1" status
        shift
        : > "$work/$name.body"
        status="$(curl -s --max-time 30 -o "$work/$name.body" -w '%{http_code}' "$@" || true)"
        echo "$name $status $(cat "$work/$name.body")" >> "$out"
    }
    local json=(-H 'Content-Type: application/json')
    call search            -G "$base/rooms" --data-urlencode 'stay=[2026-07-01,2026-07-05)' --data-urlencode 'features={sea-view,balcony}'
    call book              -X POST "$base/bookings" "${json[@]}" -d '{"roomId":1,"guest":"Ada","stay":"[2026-07-01,2026-07-05)","arrival":"[2026-07-01T15:00:00.1234567+02:00,2026-07-01T18:00:00+02:00)"}'
    call read              "$base/bookings/1"
    call overlap           -X POST "$base/bookings" "${json[@]}" -d '{"roomId":1,"guest":"Grace","stay":"[2026-07-04,2026-07-06)"}'
    call adjacent          -X POST "$base/bookings" "${json[@]}" -d '{"roomId":1,"guest":"Grace","stay":"[2026-07-05,2026-07-08)"}'
    call open-ended        -X POST "$base/bookings" "${json[@]}" -d '{"roomId":1,"guest":"Linus","stay":"[2026-08-01,)"}'
    call no-guest          -X POST "$base/bookings" "${json[@]}" -d '{"roomId":1,"stay":"[2026-08-01,2026-08-03)"}'
    call out-of-season     -X POST "$base/bookings" "${json[@]}" -d '{"roomId":2,"guest":"Linus","stay":"[2026-10-01,2026-10-03)"}'
    call reversed-body     -X POST "$base/bookings" "${json[@]}" -d '{"roomId":1,"guest":"Linus","stay":"[2026-07-10,2026-07-01)"}'
    call reversed-query    -G "$base/rooms" --data-urlencode 'stay=[2026-07-10,2026-07-01)'
    call search-again      -G "$base/rooms" --data-urlencode 'stay=[2026-07-01,2026-07-05)' --data-urlencode 'features={sea-view,balcony}'
    call availability      -G "$base/rooms/1/availability" --data-urlencode 'window=[2026-07-01,2026-07-31]'
    call availability-open -G "$base/rooms/1/availability" --data-urlencode 'window=[2026-06-28,)'
    call availability-free -G "$base/rooms/3/availability" --data-urlencode 'window=[2026-07-01,2026-07-31]'
    sed 's/^/      /' "$out"

    # The same two queries docs/walkthrough.md shows, and the constraint the migration added.
    docker exec "$postgres_container" psql -U postgres -d bookings -At \
        -c 'SELECT "Id", "Period", "Arrival" FROM "Bookings" ORDER BY "Id"' \
        -c 'SELECT "Id", "Features", "Bookable" FROM "Rooms" ORDER BY "Id"' \
        -c "SELECT conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'x'" > "$stored"
    sed 's/^/      /' "$stored"

    # The app's own log, when it stopped answering: a crash shows here, not in the responses.
    kill -0 "$app_pid" 2>/dev/null || { echo "  the app exited early:"; tail -40 "$log" | sed 's/^/      /'; }
    stop_walkthrough

    echo "==> walkthrough ($label): asserting"
    assert_contains "> CodoMetis.ValueRanges.EFCore.PostgreSQL " "$work/$name.packages" "the EF Core package resolved from $origin"
    if grep -E "> CodoMetis\.ValueRanges(\.EFCore\.PostgreSQL)? " "$work/$name.packages" | grep -qvF " $app_version"; then
        echo "  FAIL: a CodoMetis package resolved at a version other than $app_version"
        failed=1
    fi

    # Binding: the literal from the query string, canonical on the way in; the set sorted.
    assert_line 'search 200 {"stay":"[2026-07-01,2026-07-04]","features":["balcony","sea-view"],"rooms":[{"id":1,"name":"Harbour","features":["balcony","sea-view"]},{"id":3,"name":"Lighthouse","features":["balcony","bathtub","sea-view"]}]}' "$out" "query string: the stay binds and comes back closed, the features sorted"
    # The JSON body: the POST echoes what was sent; reading it back shows what PostgreSQL kept.
    assert_line 'book 201 {"id":1,"roomId":1,"guest":"Ada","stay":"[2026-07-01,2026-07-04]","arrival":"[2026-07-01T15:00:00.1234567+02:00,2026-07-01T18:00:00.0000000+02:00)"}' "$out" "JSON body: the booking is created and echoed as sent"
    assert_line 'read 200 {"id":1,"roomId":1,"guest":"Ada","stay":"[2026-07-01,2026-07-04]","arrival":"[2026-07-01T13:00:00.1234560+00:00,2026-07-01T16:00:00.0000000+00:00)"}' "$out" "read back: the arrival is UTC and truncated to the microsecond"
    # The exclusion constraint, and the adjacent stay it lets through. The failed insert used id 2.
    assert_line 'overlap 409 {"error":"Harbour is already booked for some of those nights."}' "$out" "an overlapping stay of the same room is a 409 from 23P01"
    assert_line 'adjacent 201 {"id":3,"roomId":1,"guest":"Grace","stay":"[2026-07-05,2026-07-07]","arrival":null}' "$out" "an adjacent stay of the same room is accepted"
    # Validation.
    assert_line 'open-ended 400 {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation errors occurred.","status":400,"errors":{"stay":["The stay needs a first and a last night."]}}' "$out" "an open-ended stay is a validation problem"
    assert_line 'no-guest 400 {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation errors occurred.","status":400,"errors":{"guest":["Name the guest."]}}' "$out" "a booking with no guest is a validation problem"
    assert_line 'out-of-season 400 {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation errors occurred.","status":400,"errors":{"stay":["Garden takes bookings for [2026-05-01,2026-09-30] only."]}}' "$out" "a stay outside the room's bookable period is a validation problem"
    assert_line 'reversed-body 400 ' "$out" "a literal that does not parse fails the JSON body with 400"
    assert_line 'reversed-query 400 ' "$out" "a literal that does not parse fails the query string with 400"
    assert_line 'search-again 200 {"stay":"[2026-07-01,2026-07-04]","features":["balcony","sea-view"],"rooms":[{"id":3,"name":"Lighthouse","features":["balcony","bathtub","sea-view"]}]}' "$out" "the booked room drops out of the search"
    # Availability: range_agg merges the adjacent bookings, Except leaves the gaps; an open end stays open.
    assert_line 'availability 200 {"roomId":1,"window":"[2026-07-01,2026-07-31]","booked":"{[2026-07-01,2026-07-07]}","free":"{[2026-07-08,2026-07-31]}"}' "$out" "availability: the bookings merge into one range and the rest is free"
    assert_line 'availability-open 200 {"roomId":1,"window":"[2026-06-28,)","booked":"{[2026-07-01,2026-07-07]}","free":"{[2026-06-28,2026-06-30],[2026-07-08,)}"}' "$out" "availability over an open-ended window ends open"
    assert_line 'availability-free 200 {"roomId":3,"window":"[2026-07-01,2026-07-31]","booked":"{}","free":"{[2026-07-01,2026-07-31]}"}' "$out" "availability of a room with no bookings is the whole window"

    # The SQL EF Core ran, from its own log: every line of the two statements docs/walkthrough.md shows.
    assert_contains 'SELECT r."Id", r."Name", r."Features"' "$log" "search: the projection"
    assert_contains 'FROM "Rooms" AS r' "$log" "search: the table"
    assert_contains 'WHERE r."Features" @> @required AND r."Bookable" @> @stay AND NOT EXISTS (' "$log" "search: @> on text[] and on daterange"
    assert_contains 'SELECT 1' "$log" "search: the correlated subquery"
    assert_contains 'FROM "Bookings" AS b' "$log" "search: the subquery's table"
    assert_contains 'WHERE b."RoomId" = r."Id" AND b."Period" && @stay)' "$log" "search: the overlap check runs as &&"
    assert_contains 'ORDER BY r."Id"' "$log" "search: the order"
    assert_contains 'SELECT range_agg(b."Period")' "$log" "availability: the bookings' range set is computed by range_agg"
    assert_contains 'WHERE b."RoomId" = @id AND b."Period" && @window' "$log" "availability: the room's bookings in the window"
    assert_contains 'GROUP BY b."RoomId"' "$log" "availability: one group per room"
    assert_contains 'LIMIT 2' "$log" "availability: SingleOrDefault"
    # EF Core 11 logs the statements of a migration it applies; EF Core 10 logs only that it applies one.
    # The constraint itself is read from pg_constraint below, for both.
    if [[ "$mode" != pinned ]]; then
        assert_contains 'EXCLUDE USING gist ("RoomId" WITH =, "Period" WITH &&);' "$log" "the migration adds the exclusion constraint"
    fi

    # What PostgreSQL stores: its own half-open daterange text, UTC with six fraction digits, an open end.
    assert_line '1|[2026-07-01,2026-07-05)|["2026-07-01 13:00:00.123456+00","2026-07-01 16:00:00+00")' "$stored" "stored: PostgreSQL's daterange text, the arrival in UTC to the microsecond"
    assert_line '3|[2026-07-05,2026-07-08)|' "$stored" "stored: no arrival is NULL"
    assert_line '1|{balcony,sea-view}|[2026-01-01,)' "$stored" "stored: the features sorted, the open end unbounded and not infinity"
    assert_line '2|{garden,step-free}|[2026-05-01,2026-10-01)' "$stored" "stored: a finite bookable period"
    assert_line '3|{balcony,bathtub,sea-view}|[2026-01-01,)' "$stored" "stored: the third room"
    assert_line 'ex_bookings_room_period EXCLUDE USING gist ("RoomId" WITH =, "Period" WITH &&)' "$stored" "the exclusion constraint exists"
}

walkthrough_consumer line

# The sample as it is checked in names the newest release on nuget.org and that release's framework.
# While that is another package line than this one, the sample holds that line's code under #if too, and
# docs/walkthrough.md shows it beside this line's. Nothing else compiles that branch, so it is built here
# against the release it names, and run where its runtime is installed. Once the sample names a release of
# this line the two builds are the same build, and this is skipped.
sample_tfm="$(sed -n 's|.*<TargetFramework>\([^<]*\)</TargetFramework>.*|\1|p' "$repo_root/samples/Bookings/Bookings.csproj" | head -1)"
sample_version="$(sed -n 's|.*Include="CodoMetis.ValueRanges.EFCore.PostgreSQL" Version="\([^"]*\)".*|\1|p' "$repo_root/samples/Bookings/Bookings.csproj" | head -1)"
if [[ -z "$sample_tfm" || -z "$sample_version" ]]; then
    echo "  FAIL: walkthrough: could not read the framework and package version of samples/Bookings/Bookings.csproj"
    failed=1
elif [[ "$sample_tfm" != "$tfm" ]]; then
    walkthrough_consumer pinned
else
    echo "==> walkthrough (as checked in): the sample names this line ($sample_tfm), built once above"
fi

# ── The SchemaKit satellite: typed Overlaps under SchemaKit's exclusion constraints ───────────────
#
# SchemaKit is the EF Core 11 successor of EFCore.ComplexIndexes, and it owns the model differ and the
# migrations SQL generator, which this package never replaces. The satellite (#540) adds a typed
# Overlaps for every range and range set type; the integration suite holds its constraints on a live
# server (SchemaKitCrossTests). This proves the packages restore and compose in one consumer from the
# feeds a consumer uses: the satellite from the local feed brings SchemaKit from nuget.org at the one
# preview its nuspec names exactly, and NodaTime's LocalDateRange, the type AuditOffice's constraints
# are over, compiles under Overlaps. GenerateCreateScript runs SchemaKit's differ, which renders the
# statements a migration would, and needs no database. On release/10.x this consumer pairs the EF
# package with EFCore.ComplexIndexes.PostgreSQL 5.x.
if [[ " ${ids[*]} " != *" $satellite "* ]]; then
    echo "==> schemakit: skipped, $satellite is held back at the stable Version $version while SchemaKit is $schemakit_version"
    finish
fi

cat > "$work/schemakit.cs" <<'CSHARP'
using CodoMetis.EFCore.SchemaKit.PostgreSQL;
using CodoMetis.ValueRanges;
using Microsoft.EntityFrameworkCore;

await using var db = new SmokeContext();
Console.WriteLine(db.Database.GenerateCreateScript());

public sealed class Booking
{
    public int Id { get; set; }

    public int RoomId { get; set; }

    public DateRange Period { get; set; } = DateRange.Empty;

    public DateRangeSet Days { get; set; } = DateRangeSet.Empty;

    public TimeRange Hours { get; set; } = TimeRange.Empty;

    public LocalDateRange Stay { get; set; } = LocalDateRange.Empty;
}

public sealed class SmokeContext : DbContext
{
    public DbSet<Booking> Bookings => Set<Booking>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
        => options.UseNpgsql("Host=localhost;Database=smoke", npgsql =>
        {
            npgsql.UseValueRangesNodaTime();
            npgsql.UseSchemaKit();
        });

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasPostgresRange("timerange", "time");
        model.Entity<Booking>().DeclarePostgres(pg =>
        [
            pg.Exclusion(pg.Equal(b => b.RoomId).Overlaps(b => b.Period), name: "ex_period"),
            pg.Exclusion(pg.Equal(b => b.RoomId).Overlaps(b => b.Days), name: "ex_days"),
            pg.Exclusion(pg.Equal(b => b.RoomId).Overlaps(b => b.Hours), name: "ex_hours"),
            pg.Exclusion(pg.Overlaps(b => b.Stay), name: "ex_stay")
        ]);
    }
}
CSHARP

scaffold_consumer schemakit "$satellite" "CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime@$version"

echo "==> schemakit: asserting"
for pair in "$satellite $version" "CodoMetis.ValueRanges.EFCore.PostgreSQL $version" "CodoMetis.EFCore.SchemaKit.PostgreSQL $schemakit_version"; do
    id="${pair% *}" expected="${pair#* }"
    assert_contains "> $id " "$work/schemakit.packages" "$id installed"
    if grep -F "> $id " "$work/schemakit.packages" | grep -qvF " $expected"; then
        echo "  FAIL: $id resolved at a version other than $expected"
        grep -F "> $id " "$work/schemakit.packages" | sed 's/^/      /'
        failed=1
    fi
done
assert_contains 'CREATE EXTENSION IF NOT EXISTS btree_gist'                         "$work/schemakit.out" "SchemaKit brings btree_gist for the scalar key"
assert_contains 'CREATE TYPE timerange AS RANGE'                                    "$work/schemakit.out" "HasPostgresRange creates timerange"
assert_contains '"Period" daterange NOT NULL'                                       "$work/schemakit.out" "DateRange column is daterange"
assert_contains 'EXCLUDE USING gist ("RoomId" WITH =, "Period" WITH &&)'            "$work/schemakit.out" "Overlaps over a DateRange column"
assert_contains 'EXCLUDE USING gist ("RoomId" WITH =, "Days" WITH &&)'              "$work/schemakit.out" "Overlaps over a range set (datemultirange) column"
assert_contains 'EXCLUDE USING gist ("RoomId" WITH =, "Hours" WITH &&)'             "$work/schemakit.out" "Overlaps over a TimeRange (timerange) column"
assert_contains 'EXCLUDE USING gist ("Stay" WITH &&)'                               "$work/schemakit.out" "Overlaps alone over a NodaTime LocalDateRange column"

finish
