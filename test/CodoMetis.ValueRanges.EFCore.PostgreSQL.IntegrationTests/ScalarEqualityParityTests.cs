using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Conventions.Tests;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Fuzzing;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// Every scalar the package reads from a range, a range set or a value set, wherever EF Core compares it as an object: as a
/// key of <c>Join</c>, <c>GroupJoin</c>, <c>LeftJoin</c> and <c>RightJoin</c>, as a member of a composite key, in every form
/// of <c>Equals</c>, and as the item of a <c>Contains</c>; and as the key of a <c>GroupBy</c> that ends the query (#1032).
/// </summary>
/// <remarks>
/// <para>
/// EF Core answers such a comparison with <c>FALSE</c> when the two sides are declared as different types, and a bound was
/// declared <c>int?</c> beside an <c>int</c>: the join returned nothing, and <c>==</c> was right. So <c>==</c> says nothing
/// about the forms here.
/// </para>
/// <para>
/// The bounds, <c>Clamp</c> and <c>Length</c> of every discovered range type and the bounds and <c>Count</c> of its range set
/// meet a column of their own type, with rows that match and rows that do not. A value without an answer, the bound of an
/// empty range, equals nothing. Memory is the rule <c>value is { } v &amp;&amp; v.Equals(column)</c> over the rows as loaded:
/// <c>.Value</c> throws there for a row without one. In a <c>GroupBy</c> those rows are a group, which EF Core cannot read
/// unless the key is declared as nullable.
/// </para>
/// </remarks>
[TestClass]
public sealed class ScalarEqualityParityTests
{
    private static string s_connectionString = "";

    /// <summary>Each range type with its element and the type of its <c>Length</c>, <c>int</c> where that is no scalar. Its range set is <c>RangeSet&lt;TRange, T&gt;</c>.</summary>
    private static readonly IReadOnlyList<Type[]> Ranges =
        [.. FuzzTypes.Ranges.Select(t => new[] { t.Range, t.Element, LengthOf(t.Range) ?? typeof(int) })];

    /// <summary>The type of <c>Length</c> where this line translates it: <see cref="Int32Range"/> and <see cref="Int64Range"/>. It runs in memory on the others.</summary>
    private static Type? LengthOf(Type range)
        => range == typeof(Int32Range) || range == typeof(Int64Range)
            ? Nullable.GetUnderlyingType(range.GetProperty("Length")!.PropertyType)
            : null;

    [ClassInitialize]
    public static async Task CreateDatabase(TestContext _)
    {
        if (ContainerLifecycle.ConnectionString is null) return;

        s_connectionString = await CompositionDatabase.Create("scalar_equality");
        await using var context = new ScalarContext(s_connectionString);
        await context.Database.EnsureCreatedAsync();
    }

    [TestMethod]
    public Task RangeScalars_EqualWhatTheyEqualInMemory() => Run(nameof(SweepRange), Ranges, 2500);

    [TestMethod]
    public Task ValueSetScalars_EqualWhatTheyEqualInMemory()
        => Run(nameof(SweepSet), [.. FuzzTypes.Sets.Select(t => new[] { t.Set, t.Element })], 1000);

    /// <summary>A grouping key that reads no value of this library, in a query that does: EF Core's own, as it would be without it.</summary>
    [TestMethod]
    public async Task GroupingKeysOfTheModel_AnswerAsInMemoryBesideARangeQuestion()
    {
        ContainerLifecycle.RequireDatabase();

        await using var db = new ScalarContext(s_connectionString);
        db.AddRange(
            new PlainRow { Id = 1, Range = DecimalRange.Parse("[1,2)", null), Number = 1, Place = new Place { Shelf = 1, Box = 2 } },
            new PlainRow { Id = 2, Range = DecimalRange.Parse("[1,3)", null), Number = 0, Place = new Place { Shelf = 2, Box = 2 } },
            new PlainRow { Id = 3, Range = DecimalRange.Parse("(,3)", null), Number = 1, Place = new Place { Shelf = 1, Box = 2 } },
            new PlainRow { Id = 4, Range = DecimalRange.Empty, Number = 1, Place = new Place { Shelf = 4, Box = 2 } });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var rows  = db.Set<PlainRow>().AsNoTracking().Where(r => r.Range.UpperBound() != null);
        var local = (await db.Set<PlainRow>().AsNoTracking().ToListAsync()).Where(r => r.Range.UpperBound() != null).AsQueryable();

        static string Text<TKey>(IEnumerable<IGrouping<TKey, int>> groups)
            => string.Join(' ', groups.Select(g => $"{g.Key}:{string.Join(',', g.Order())}").Order(StringComparer.Ordinal));

        Assert.AreEqual(Text(local.GroupBy(r => r.Place, r => r.Id)), Text(await rows.GroupBy(r => r.Place, r => r.Id).ToListAsync()), "a complex property");
        Assert.AreEqual(
            Text(local.Select(r => new { r.Id, r.Place, Low = r.Range.LowerBound() }).GroupBy(r => r.Place, r => r.Id)),
            Text(await rows.Select(r => new { r.Id, r.Place, Low = r.Range.LowerBound() }).GroupBy(r => r.Place, r => r.Id).ToListAsync()), "a complex property projected beside a bound");
        Assert.AreEqual(Text(local.GroupBy(r => (int?)(r.Number + 1), r => r.Id)), Text(await rows.GroupBy(r => (int?)(r.Number + 1), r => r.Id).ToListAsync()), "a computed key");
        CollectionAssert.AreEquivalent(
            local.GroupBy(r => (int?)(r.Number + 1), (k, g) => new { k, Is = k.Equals(1), Count = g.Count() }).ToList(),
            await rows.GroupBy(r => (int?)(r.Number + 1), (k, g) => new { k, Is = k.Equals(1), Count = g.Count() }).ToListAsync(), "a computed key in a result selector");
    }

    private static async Task Run(string sweep, IReadOnlyList<Type[]> types, int atLeast)
    {
        ContainerLifecycle.RequireDatabase();

        var method   = typeof(ScalarEqualityParityTests).GetMethod(sweep, BindingFlags.NonPublic | BindingFlags.Static)!;
        var failures = new ConcurrentBag<string>();
        var asked    = 0;
        await Parallel.ForEachAsync(types, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (type, _) =>
        {
            var (lines, count) = await (Task<(List<string>, int)>)method.MakeGenericMethod(type).Invoke(null, [])!;
            foreach (var line in lines) failures.Add(line);
            Interlocked.Add(ref asked, count);
        });

        Assert.IsEmpty(failures, $"{failures.Count} of {asked} answers differ:\n" + string.Join('\n', failures.Order(StringComparer.Ordinal).Take(60)));
        Assert.IsGreaterThan(atLeast, asked, "too few questions were asked");
    }

    private static async Task<(List<string>, int)> SweepRange<TRange, T, TLength>()
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        where TLength : struct, IEquatable<TLength>
    {
        var shapes = RangeProbes.Shapes<TRange, T>();
        var other  = TRange.CreateFinite((T)RangeProbes.Bounds[typeof(T)].High, (T)RangeProbes.Bounds[typeof(T)].High, true, true);

        // Every shape beside every value a bound has here: the lower one and the upper one or, on a discrete type, two.
        List<ScalarRow<TRange, T, RangeSet<TRange, T>, TLength>> rows = [];
        for (var i = 0; i < shapes.Length * 3; i++)
        {
            var range = shapes[i % shapes.Length];
            rows.Add(new() { Id = i + 1, Range = range, Ranges = i % 2 == 0 ? RangeSet<TRange, T>.From([range]) : RangeSet<TRange, T>.From([range, other]), Number = i % 3 });
        }

        T[]       values  = [.. rows.SelectMany(r => new[] { r.Range.LowerBound(), r.Range.UpperBound() }).OfType<T>().Select(Utc).Distinct()];
        Assert.IsGreaterThan(1, values.Length, $"{typeof(TRange).Name}: a lower bound and an upper one");
        var       length  = LengthOf(typeof(TRange)) is null ? null : typeof(TRange).GetProperty("Length");
        TLength[] lengths = length is null ? [default] : [.. rows.Select(r => length.GetValue(r.Range)).OfType<TLength>().Distinct()];
        for (var i = 0; i < rows.Count; i++)
            (rows[i].Item, rows[i].Span) = (values[i / shapes.Length % values.Length], lengths[i % lengths.Length]);

        await using (var write = new ScalarContext(s_connectionString))
        {
            write.AddRange(rows);
            await write.SaveChangesAsync();
        }

        var sweep = await Sweep<ScalarRow<TRange, T, RangeSet<TRange, T>, TLength>>.Over(typeof(TRange).Name);
        await sweep.Keys("LowerBound()", r => r.Range.LowerBound(), r => r.Item);
        await sweep.Keys("UpperBound()", r => r.Range.UpperBound(), r => r.Item);
        await sweep.Keys("Clamp(column)", r => r.Range.Clamp(r.Item), r => r.Item);
        await sweep.Keys("set LowerBound()", r => r.Ranges.LowerBound(), r => r.Item);
        await sweep.Keys("set UpperBound()", r => r.Ranges.UpperBound(), r => r.Item);
        await sweep.Keys("set Count", r => (int?)r.Ranges.Count, r => r.Number);
        if (length is not null)
        {
            var r = Expression.Parameter(typeof(ScalarRow<TRange, T, RangeSet<TRange, T>, TLength>), "r");
            await sweep.Keys(
                "Length",
                Expression.Lambda<Func<ScalarRow<TRange, T, RangeSet<TRange, T>, TLength>, TLength?>>(Expression.Property(Expression.Property(r, "Range"), length), r),
                row => row.Span);
        }

        return sweep.Result;

        // Npgsql writes a DateTimeOffset column in UTC only.
        static T Utc(T value) => value is DateTimeOffset moment ? (T)(object)moment.ToUniversalTime() : value;
    }

    private static async Task<(List<string>, int)> SweepSet<TSet, T>()
        where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
        where T : IEquatable<T>
    {
        var probes = SetProbes.For<T>();
        await using (var write = new ScalarContext(s_connectionString))
        {
            write.AddRange(
                new SetScalarRow<TSet, T> { Id = 1, Set = TSet.Empty, Number = 0 },
                new SetScalarRow<TSet, T> { Id = 2, Set = TSet.From([probes[0]]), Number = 1 },
                new SetScalarRow<TSet, T> { Id = 3, Set = TSet.From(probes), Number = 7 },
                new SetScalarRow<TSet, T> { Id = 4, Set = TSet.From([probes[^1]]), Number = 1 });
            await write.SaveChangesAsync();

            // The elements as the store holds them, some in the row's own set and some not.
            write.ChangeTracker.Clear();
            var rows     = await write.Set<SetScalarRow<TSet, T>>().OrderBy(r => r.Id).ToListAsync();
            var elements = rows[2].Set.Values;
            for (var i = 0; i < rows.Count; i++) rows[i].Item = elements[i % 2 == 0 ? 0 : elements.Length - 1];
            rows[2].Number = elements.Length;
            await write.SaveChangesAsync();
        }

        var sweep = await Sweep<SetScalarRow<TSet, T>>.Over(FuzzTypes.Name(typeof(TSet)));
        var count = Expression.Parameter(typeof(SetScalarRow<TSet, T>), "r");
        await sweep.Keys(
            "Count",
            Expression.Lambda<Func<SetScalarRow<TSet, T>, int?>>(
                Expression.Convert(Expression.Property(Expression.Property(count, "Set"), "Count"), typeof(int?)), count),
            r => r.Number);

        // An element is reached inside a question only. A wrapper's own column needs a converter of the consumer's; it is asked
        // for with captured values.
        var loaded = sweep.Rows[2].Set.Values;
        foreach (var wanted in new[] { loaded[0], loaded[^1] })
        {
            List<T> list = [wanted];
            await sweep.Where("Values.Any(v => v.Equals(@captured))", r => r.Set.Values.Any(v => v.Equals(wanted)));
            await sweep.Where("Values.Any(v => @captured.Equals(v))", r => r.Set.Values.Any(v => wanted.Equals(v)));
            await sweep.Where("Values.Any(v => object.Equals(v, @captured))", r => r.Set.Values.Any(v => Equals(v, wanted)));
            await sweep.Where("Values.Any(v => object.Equals(@captured, v))", r => r.Set.Values.Any(v => Equals(wanted, v)));
            await sweep.Where("Values.Any(v => !v.Equals(@captured))", r => r.Set.Values.Any(v => !v.Equals(wanted)));
            await sweep.Where("Values.Any(v => @captured.Contains(v))", r => r.Set.Values.Any(v => list.Contains(v)));
            await sweep.Keys("Values.Count(v => v.Equals(@captured))", r => (int?)r.Set.Values.Count(v => v.Equals(wanted)), r => r.Number);
        }

        if (!typeof(TSet).IsGenericType)
        {
            await sweep.Where("Values.Any(v => v.Equals(column))", r => r.Set.Values.Any(v => v.Equals(r.Item)));
            await sweep.Where("Values.Any(v => column.Equals(v))", r => r.Set.Values.Any(v => r.Item.Equals(v)));
            await sweep.Where("Values.Any(v => object.Equals(v, column))", r => r.Set.Values.Any(v => Equals(v, r.Item)));
            await sweep.Where("Values.Any(v => object.Equals(column, v))", r => r.Set.Values.Any(v => Equals(r.Item, v)));
            await sweep.Where("!Values.Any(v => v.Equals(column))", r => !r.Set.Values.Any(v => v.Equals(r.Item)));
        }

        return sweep.Result;
    }

    /// <summary>The two rows a join pairs; the side without a row is <see langword="null"/>.</summary>
    private sealed record Pair(int? A, int? B);

    /// <summary>The rows of one type, as loaded, and every form a value read from them is compared in.</summary>
    private sealed class Sweep<TRow> where TRow : class, IScalarRow
    {
        private readonly List<string> _failures = [];
        private          int          _asked;

        private Sweep(string subject, List<TRow> rows) => (Subject, Rows) = (subject, rows);

        private string Subject { get; }

        public List<TRow> Rows { get; }

        public (List<string>, int) Result => (_failures, _asked);

        public static async Task<Sweep<TRow>> Over(string subject)
        {
            await using var read = new ScalarContext(s_connectionString);
            return new Sweep<TRow>(subject, await read.Set<TRow>().AsNoTracking().OrderBy(r => r.Id).ToListAsync());
        }

        /// <summary>A filter whose memory is itself.</summary>
        public Task Where(string name, Expression<Func<TRow, bool>> filter) => Where(name, filter, filter.Compile());

        private Task Where(string name, Expression<Func<TRow, bool>> filter, Func<TRow, bool> memory)
            => Judge(name, rows => rows.Where(filter).Select(r => new Pair(r.Id, null)), [.. Rows.Where(memory).Select(r => new Pair(r.Id, null))]);

        /// <summary><paramref name="value"/> against <paramref name="column"/> as a key, in <c>Equals</c> and as an item.</summary>
        public async Task Keys<TKey>(string name, Expression<Func<TRow, TKey?>> value, Expression<Func<TRow, TKey>> column)
            where TKey : struct, IEquatable<TKey>
        {
            var read    = value.Compile();
            var compare = column.Compile();
            bool Same(TRow a, TRow b) => read(a) is { } v && v.Equals(compare(b));
            bool Both(TRow a, TRow b) => read(a) is { } v && read(b) is { } w && v.Equals(w);

            var alone = Rows.Where(r => Same(r, r)).ToList();
            var pairs = (from a in Rows from b in Rows where Same(a, b) select new Pair(a.Id, b.Id)).ToList();
            Assert.IsTrue(pairs.Count > 0 && pairs.Count < Rows.Count * Rows.Count, $"{Subject} {name}: the rows need both a match and a pair without one");

            // x is the value and y the column, of the row r.
            Expression<Func<TRow, TResult>> Of<TResult>(Expression<Func<TRow, TKey?, TKey, TResult>> form)
            {
                var r    = Expression.Parameter(typeof(TRow), "r");
                var body = new Replace(form.Parameters[0], r).Visit(form.Body);
                body = new Replace(form.Parameters[1], new Replace(value.Parameters[0], r).Visit(value.Body)).Visit(body);
                body = new Replace(form.Parameters[2], new Replace(column.Parameters[0], r).Visit(column.Body)).Visit(body);
                return Expression.Lambda<Func<TRow, TResult>>(body, r);
            }

            var key         = Of((_, x, _) => x!.Value);
            var nullableKey = Of((_, x, _) => x);
            var other       = Of((_, _, y) => y);
            var asNullable  = Of((_, _, y) => (TKey?)y);

            await Judge($"{name}.Value as the outer key", rows => rows.Join(rows, key, other, (a, b) => new Pair(a.Id, b.Id)), pairs);
            await Judge($"{name}.Value as the inner key", rows => rows.Join(rows, other, key, (b, a) => new Pair(a.Id, b.Id)), pairs);
            await Judge($"{name} as the outer key", rows => rows.Join(rows, nullableKey, asNullable, (a, b) => new Pair(a.Id, b.Id)), pairs);
            await Judge($"{name} as the inner key", rows => rows.Join(rows, asNullable, nullableKey, (b, a) => new Pair(a.Id, b.Id)), pairs);
            await Judge($"{name}.Value as both keys", rows => rows.Join(rows, key, key, (a, b) => new Pair(a.Id, b.Id)),
                        [.. from a in Rows from b in Rows where Both(a, b) select new Pair(a.Id, b.Id)]);

            List<Pair> left  = [.. pairs, .. Rows.Where(a => !Rows.Any(b => Same(a, b))).Select(a => new Pair(a.Id, null))];
            List<Pair> right = [.. pairs, .. Rows.Where(b => !Rows.Any(a => Same(a, b))).Select(b => new Pair(null, b.Id))];
            await Judge($"{name}.Value in LeftJoin", rows => rows.LeftJoin(rows, key, other, (a, b) => new Pair(a.Id, b == null ? null : b.Id)), left);
            await Judge($"{name}.Value in RightJoin", rows => rows.RightJoin(rows, key, other, (a, b) => new Pair(a == null ? null : a.Id, b.Id)), right);
            await Judge($"{name}.Value in GroupJoin",
                        rows => rows.GroupJoin(rows, key, other, (a, bs) => new { a, bs })
                                    .SelectMany(g => g.bs.DefaultIfEmpty(), (g, b) => new Pair(g.a.Id, b == null ? null : b.Id)), left);
            await Judge($"{name}.Value as the inner key of GroupJoin",
                        rows => rows.GroupJoin(rows, other, key, (b, @as) => new { b, @as })
                                    .SelectMany(g => g.@as.DefaultIfEmpty(), (g, a) => new Pair(a == null ? null : a.Id, g.b.Id)), right);

            // Through a derived table, whose column is declared as what it projects, and through a condition.
            var derived = Of((r, x, _) => new { r.Id, Key = x });
            await Judge($"{name} as a derived column",
                        rows => rows.Select(derived).Distinct().Where(d => d.Key != null).Join(rows, d => d.Key!.Value, other, (d, b) => new Pair(d.Id, b.Id)), pairs);
            await Where($"{name} (Number > 0 ? x : null).Equals(column)", Of((r, x, y) => (r.Number > 0 ? x : null).Equals(y)), r => r.Number > 0 && Same(r, r));

            List<Pair> composite = [.. from a in Rows from b in Rows where Same(a, b) && a.Number == b.Number select new Pair(a.Id, b.Id)];
            var compositeValue  = Of((r, x, _) => new { Key = x!.Value, r.Number });
            var compositeColumn = Of((r, _, y) => new { Key = y, r.Number });
            await Judge($"{name}.Value in a composite key", rows => rows.Join(rows, compositeValue, compositeColumn, (a, b) => new Pair(a.Id, b.Id)), composite);
            await Judge($"{name}.Value in a composite inner key", rows => rows.Join(rows, compositeColumn, compositeValue, (b, a) => new Pair(a.Id, b.Id)), composite);

            foreach (var (form, filter) in new[]
                     {
                         ("x.Value.Equals(column)", Of((_, x, y) => x!.Value.Equals(y))),
                         ("column.Equals(x.Value)", Of((_, x, y) => y.Equals(x!.Value))),
                         ("x.Equals(column)", Of((_, x, y) => x.Equals(y))),
                         ("column.Equals(x)", Of((_, x, y) => y.Equals(x))),
                         ("object.Equals(x.Value, column)", Of((_, x, y) => Equals(x!.Value, y))),
                         ("object.Equals(column, x.Value)", Of((_, x, y) => Equals(y, x!.Value))),
                         ("object.Equals(x, column)", Of((_, x, y) => Equals(x, y))),
                         ("object.Equals(column, x)", Of((_, x, y) => Equals(y, x)))
                     })
            {
                await Where($"{name} {form}", filter, r => Same(r, r));
                await Where($"{name} !{form}", Expression.Lambda<Func<TRow, bool>>(Expression.Not(filter.Body), filter.Parameters), r => !Same(r, r));
            }

            foreach (var wanted in alone.Select(compare).Distinct())
            {
                List<TKey>        list      = [wanted];
                IEnumerable<TKey> sequence  = list;
                List<TKey?>       nullables = [wanted];
                bool Is(TRow r) => read(r) is { } v && v.Equals(wanted);
                await Where($"{name} x.Value.Equals(@captured)", Of((_, x, _) => x!.Value.Equals(wanted)), Is);
                await Where($"{name} @captured.Equals(x.Value)", Of((_, x, _) => wanted.Equals(x!.Value)), Is);
                await Where($"{name} @list.Contains(x.Value)", Of((_, x, _) => list.Contains(x!.Value)), Is);
                await Where($"{name} @sequence.Contains(x.Value)", Of((_, x, _) => sequence.Contains(x!.Value)), Is);
                await Where($"{name} @nullables.Contains(x)", Of((_, x, _) => nullables.Contains(x)), Is);
            }

            // A GroupBy that ends the query, where the rows without an answer are a group of their own.
            var grouped   = Of((r, x, _) => new { r.Id, r.Number, Key = x });
            var withOther = Of((r, x, _) => new { r.Number, Key = x });
            await Groups($"{name} as a grouping key", rows => rows.GroupBy(nullableKey), k => k, r => r.Id, _ => 0, read);
            await Groups($"{name} as a grouping key, tagged", rows => rows.GroupBy(nullableKey).TagWith("grouped").AsNoTracking(), k => k, r => r.Id, _ => 0, read);
            await Groups($"{name} in a composite grouping key", rows => rows.GroupBy(withOther), k => k.Key, r => r.Id, r => r.Number, read);
            await Groups($"{name} in an initialized grouping key", rows => rows.GroupBy(Of((r, x, _) => new Keyed<TKey> { Number = r.Number, Key = x })), k => k.Key, r => r.Id, r => r.Number, read);
            await Groups($"{name} as a grouping key after Distinct", rows => rows.Select(grouped).Distinct().GroupBy(d => d.Key), k => k, d => d.Id, _ => 0, read);
            await Groups($"{name} in a composite grouping key after Distinct", rows => rows.Select(grouped).Distinct().GroupBy(d => new { d.Number, d.Key }), k => k.Key, d => d.Id, r => r.Number, read);
            await Groups($"{name} as a grouping key after a join", rows => rows.Join(rows, a => a.Id, b => b.Id, (a, b) => b).Select(grouped).GroupBy(d => d.Key), k => k, d => d.Id, _ => 0, read);
            await Groups($"{name} as a grouping key after Take", rows => rows.OrderBy(r => r.Id).Select(grouped).Take(1000).GroupBy(d => d.Key), k => k, d => d.Id, _ => 0, read);
            await Groups($"{name} as a grouping key through EF.Property", rows => rows.Select(grouped).Distinct().GroupBy(d => EF.Property<TKey?>(d, "Key")), k => k, d => d.Id, _ => 0, read);
            await Groups($"{name} as a boxed grouping key", rows => rows.GroupBy(Of((_, x, _) => (object?)x)), k => (TKey?)k, r => r.Id, _ => 0, read);
            await Groups($"{name} boxed in a composite grouping key", rows => rows.GroupBy(Of((r, x, _) => new { r.Number, Key = (object?)x })), k => (TKey?)k.Key, r => r.Id, r => r.Number, read);
            await Groups($"{name} boxed before Distinct", rows => rows.Select(Of((r, x, _) => new { r.Id, Key = (object?)x })).Distinct().GroupBy(d => d.Key), k => (TKey?)k, d => d.Id, _ => 0, read);

            // The key is an object an earlier projection made, which the key selector names only by its member.
            var let    = Of((r, x, _) => new { r, k = new { Key = x, r.Number } });
            var held   = Of((r, x, _) => new { r.Id, N = new { r.Number, Key = x } });
            var nested = Of((r, x, _) => new { r.Id, N = new { r.Number, Inner = new { Key = x } } });
            var made   = Of((r, x, _) => new { r.Id, N = new Keyed<TKey> { Number = r.Number, Key = x } });
            await Groups($"{name} in a grouping key of a let", rows => rows.Select(let).Where(t => t.r.Number >= 0).GroupBy(t => t.k, t => t.r.Id), k => k.Key, i => i, r => r.Number, read);
            await Groups($"{name} in an object as a grouping key after Distinct", rows => rows.Select(held).Distinct().GroupBy(d => d.N), k => k.Key, d => d.Id, r => r.Number, read);
            await Groups($"{name} in a nested object as a grouping key", rows => rows.Select(nested).Distinct().GroupBy(d => d.N), k => k.Inner.Key, d => d.Id, r => r.Number, read);
            await Groups($"{name} in an object in a composite grouping key", rows => rows.Select(held).Distinct().GroupBy(d => new { d.N, Other = 1 }), k => k.N.Key, d => d.Id, r => r.Number, read);
            await Groups($"{name} in an initialized object as a grouping key", rows => rows.Select(made).Distinct().GroupBy(d => d.N), k => k.Key, d => d.Id, r => r.Number, read);
            await Groups($"{name} as a grouping key and element", rows => rows.GroupBy(nullableKey, grouped), k => k, d => d.Id, _ => 0, read);

            // With a result selector the key is compared inside the statement.
            var first = Rows.Select(read).First(v => v is not null)!.Value;
            var id    = Expression.Lambda<Func<TRow, int>>(Expression.Property(key.Parameters[0], nameof(IScalarRow.Id)), key.Parameters);
            List<Pair> Selected(Func<TRow, int> beside, Func<TKey?, int, int> answer)
                => [.. Rows.GroupBy(r => (Key: read(r), beside(r))).Select(g => new Pair(g.Min(r => r.Id), answer(g.Key.Key, g.Count())))];
            var equal = Selected(_ => 0, (k, count) => k is { } v && v.Equals(first) ? count : -1);
            await Judge($"{name} GroupBy(x, (k, g) => k.Equals(@captured))",
                        rows => rows.GroupBy(nullableKey, (k, g) => new Pair(g.Min(r => r.Id), k.Equals(first) ? g.Count() : -1)), equal);
            await Judge($"{name} GroupBy(x, (k, g) => object.Equals(k, @captured))",
                        rows => rows.GroupBy(nullableKey, (k, g) => new Pair(g.Min(r => r.Id), Equals(k, first) ? g.Count() : -1)), equal);
            await Judge($"{name} GroupBy(x, element, (k, g) => k.Equals(@captured))",
                        rows => rows.GroupBy(nullableKey, id, (k, g) => new Pair(g.Min(), k.Equals(first) ? g.Count() : -1)), equal);
            await Judge($"{name} GroupBy(composite, (k, g) => k.Key.Equals(@captured))",
                        rows => rows.GroupBy(withOther, (k, g) => new Pair(g.Min(r => r.Id), k.Key.Equals(first) ? g.Count() : -1)),
                        Selected(r => r.Number, (k, count) => k is { } v && v.Equals(first) ? count : -1));
            await Judge($"{name} GroupBy(x, (k, g) => rows.Count(r => k.Equals(column)))",
                        rows => rows.GroupBy(nullableKey, (k, g) => new Pair(g.Min(r => r.Id), rows.Select(other).Count(y => k.Equals(y)))),
                        Selected(_ => 0, (k, _) => Rows.Count(r => k is { } v && v.Equals(compare(r)))));

            await Judge($"{name} rows.Select(column).Contains(x.Value)",
                        rows => rows.Where(Of((_, x, _) => rows.Select(other).Contains(x!.Value))).Select(r => new Pair(r.Id, null)),
                        [.. Rows.Where(a => Rows.Any(b => Same(a, b))).Select(a => new Pair(a.Id, null))]);
            await Judge($"{name} rows.Select(x.Value).Contains(column)",
                        rows => rows.Where(Of((_, _, y) => rows.Select(key).Contains(y))).Select(r => new Pair(r.Id, null)),
                        [.. Rows.Where(b => Rows.Any(a => Same(a, b))).Select(b => new Pair(b.Id, null))]);
        }

        private async Task Judge(string name, Func<IQueryable<TRow>, IQueryable<Pair>> query, List<Pair> memory)
        {
            _asked++;
            try
            {
                await using var db = new ScalarContext(s_connectionString);
                var expected = Text(memory);
                var actual   = Text(await query(db.Set<TRow>().AsNoTracking()).ToListAsync());
                if (expected != actual) _failures.Add($"{Subject} {name}: memory={expected}, database={actual}");
            }
            catch (Exception exception)
            {
                _failures.Add($"{Subject} {name} threw {exception.GetType().Name}: {exception.Message.ReplaceLineEndings(" ")}");
            }
        }

        /// <summary>The groups of a final <c>GroupBy</c>, each under the key its rows have in memory.</summary>
        private async Task Groups<TGroupKey, TElement, TKey>(
            string name, Func<IQueryable<TRow>, IQueryable<IGrouping<TGroupKey, TElement>>> query,
            Func<TGroupKey, TKey?> keyOf, Func<TElement, int> idOf, Func<TRow, int> beside, Func<TRow, TKey?> read)
            where TKey : struct, IEquatable<TKey>
        {
            _asked++;
            try
            {
                var memory = Rows.GroupBy(r => (read(r), beside(r))).Select(g => g.Select(r => r.Id)).ToList();
                Assert.IsGreaterThan(1, memory.Count, $"{Subject} {name}: more than one group");

                await using var db = new ScalarContext(s_connectionString);
                var groups   = await query(db.Set<TRow>().AsNoTracking()).ToListAsync();
                var expected = Members(memory);
                var actual   = Members(groups.Select(g => g.Select(idOf)));
                if (expected != actual) _failures.Add($"{Subject} {name}: memory={expected}, database={actual}");
                else if (groups.FirstOrDefault(g => !Equals(keyOf(g.Key), read(Rows.Single(r => r.Id == idOf(g.First()))))) is { } wrong)
                    _failures.Add($"{Subject} {name}: the key of the group of row {idOf(wrong.First())} is {keyOf(wrong.Key)}");
            }
            catch (Exception exception)
            {
                _failures.Add($"{Subject} {name} threw {exception.GetType().Name}: {exception.Message.ReplaceLineEndings(" ")}");
            }

            static string Members(IEnumerable<IEnumerable<int>> groups)
                => string.Join(' ', groups.Select(g => string.Join(',', g.Order())).Order(StringComparer.Ordinal));
        }

        private static string Text(IEnumerable<Pair> pairs)
            => "[" + string.Join(' ', pairs.OrderBy(p => p.A).ThenBy(p => p.B).Select(p => $"{p.A?.ToString() ?? "-"}:{p.B?.ToString() ?? "-"}")) + "]";
    }

    private sealed class Keyed<TKey> where TKey : struct
    {
        public int Number { get; set; }

        public TKey? Key { get; set; }
    }

    private sealed class Replace(ParameterExpression parameter, Expression with) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == parameter ? with : node;
    }

    private interface IScalarRow
    {
        int Id { get; }

        int Number { get; }
    }

    private sealed class ScalarRow<TRange, T, TSet, TLength> : IScalarRow
    {
        public int Id { get; set; }

        public required TRange Range { get; set; }

        public required TSet Ranges { get; set; }

        public T Item { get; set; } = default!;

        public TLength Span { get; set; } = default!;

        public int Number { get; set; }
    }

    private sealed class SetScalarRow<TSet, T> : IScalarRow
    {
        public int Id { get; set; }

        public required TSet Set { get; set; }

        public T Item { get; set; } = default!;

        public int Number { get; set; }
    }

    private sealed class PlainRow
    {
        public int Id { get; set; }

        public required DecimalRange Range { get; set; }

        public int Number { get; set; }

        public Place? Place { get; set; }
    }

    private record struct Place
    {
        public int Shelf { get; set; }

        public int Box { get; set; }
    }

    private sealed class ScalarContext(string connectionString) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRangesNodaTime().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            foreach (var type in Ranges)
                Map(typeof(ScalarRow<,,,>).MakeGenericType(type[0], type[1], typeof(RangeSet<,>).MakeGenericType(type[0], type[1]), type[2]), FuzzTypes.Name(type[0]), type[1]);

            foreach (var (set, element, _) in FuzzTypes.Sets)
                Map(typeof(SetScalarRow<,>).MakeGenericType(set, element), FuzzTypes.Name(set), set.IsGenericType ? null : element);

            var plain = modelBuilder.Entity<PlainRow>();
            plain.ToTable("scalar_plain").Property(r => r.Id).ValueGeneratedNever();
            plain.ComplexProperty(r => r.Place);

            modelBuilder.HasPostgresRange("timerange", "time");
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.HasPostgresRange("float4range", "real");

            void Map(Type entity, string name, Type? element)
            {
                var row = modelBuilder.Entity(entity);
                row.ToTable($"scalar_{name}");
                row.Property(nameof(IScalarRow.Id)).ValueGeneratedNever();
                if (element is null) row.Ignore("Item");
                if (element == typeof(DateTime)) row.Property("Item").HasColumnType("timestamp without time zone");
                if (element == typeof(YearMonth))
                    row.Property(typeof(YearMonth), "Item").HasConversion(
                        new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<YearMonth, LocalDate>(
                            month => month.OnDayOfMonth(1), date => date.ToYearMonth()));
            }
        }
    }
}
