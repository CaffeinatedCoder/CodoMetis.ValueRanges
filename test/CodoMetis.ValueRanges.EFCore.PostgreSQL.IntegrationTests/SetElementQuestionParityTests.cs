using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Conventions.Tests;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Fuzzing;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A question asked of a value set's elements (#95), <c>Values.Any</c>, <c>All</c>, <c>Count</c> and
/// <c>LongCount</c>, after <c>Where</c> and <c>Select</c>, answers in PostgreSQL as it does in memory, for
/// every discovered value set type, wrapper arities and the NodaTime satellite included.
/// </summary>
/// <remarks>
/// <para>
/// Per type, six rows: the empty set, one element, every probe, the last probe, a NULL column, and every
/// probe as another tool might store it: reversed and each element twice. Each question is asked with its
/// comparand inlined as a constant and bound as a parameter, in a projection and in a filter. Memory is the
/// question compiled and run over the row as loaded. A NULL column answers by the value set rule (#355):
/// <c>Any</c> and <c>All</c> are false and <c>Count</c> is NULL.
/// </para>
/// </remarks>
[TestClass]
public sealed class SetElementQuestionParityTests
{
    private const int NullRow = 5, OtherToolRow = 6;

    [ClassInitialize]
    public static Task CreateDatabase(TestContext _) => QuestionDbContext.EnsureDatabase();

    [TestMethod]
    public async Task EveryValueSetType_AnswersAsInMemory()
    {
        ContainerLifecycle.RequireDatabase();
        Assert.IsGreaterThanOrEqualTo(30, FuzzTypes.Sets.Count, "value set type discovery found too few types");

        var method   = typeof(SetElementQuestionParityTests).GetMethod(nameof(Sweep), BindingFlags.NonPublic | BindingFlags.Static)!;
        var failures = new ConcurrentBag<string>();
        var asked    = 0;

        await Parallel.ForEachAsync(FuzzTypes.Sets, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (type, _) =>
        {
            var (lines, count) = await (Task<(List<string>, int)>)method.MakeGenericMethod(type.Set, type.Element).Invoke(null, [])!;
            foreach (var line in lines) failures.Add(line);
            Interlocked.Add(ref asked, count);
        });

        Assert.IsGreaterThan(1000, asked, "too few questions were asked");
        Assert.IsEmpty(failures, $"{failures.Count} of {asked} answers differ:\n" + string.Join('\n', failures.Order(StringComparer.Ordinal).Take(60)));
    }

    private sealed class Box<T>
    {
        public T Value = default!;
    }

    private static async Task<(List<string>, int)> Sweep<TSet, T>()
        where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
        where T : IEquatable<T>
    {
        var probes = SetProbes.For<T>();
        var name   = FuzzTypes.Name(typeof(TSet));

        await using (var write = new QuestionDbContext())
        {
            write.AddRange(
                new QuestionRow<TSet> { Id = 1, Value = TSet.Empty },
                new QuestionRow<TSet> { Id = 2, Value = TSet.From([probes[0]]) },
                new QuestionRow<TSet> { Id = 3, Value = TSet.From(probes) },
                new QuestionRow<TSet> { Id = 4, Value = TSet.From([probes[^1]]) },
                new QuestionRow<TSet> { Id = NullRow, Value = null },
                new QuestionRow<TSet> { Id = OtherToolRow, Value = TSet.From(probes) });
            await write.SaveChangesAsync();

            // As another tool might store it: out of order, every element twice.
            var sql =
                $"UPDATE \"{QuestionDbContext.Table(typeof(TSet))}\" SET \"Value\" = "
              + $"ARRAY(SELECT v FROM unnest(\"Value\" || \"Value\") WITH ORDINALITY AS u(v, n) ORDER BY n DESC) WHERE \"Id\" = {OtherToolRow}";
            await write.Database.ExecuteSqlRawAsync(sql);
        }

        List<QuestionRow<TSet>> rows;
        await using (var read = new QuestionDbContext())
            rows = await read.Set<QuestionRow<TSet>>().AsNoTracking().OrderBy(r => r.Id).ToListAsync();

        var failures = new List<string>();
        var asked    = 0;

        // The comparands as loaded, not as built: a temporal finer than the store's microsecond is
        // truncated on the way in (TemporalStoreParityTests), and a consumer compares values read back.
        var loaded = rows[2].Value!.Values;
        foreach (var comparand in new[] { loaded[0], loaded[^1] })
        {
            Expression inlined = Expression.Constant(comparand, typeof(T));
            Expression bound   = Expression.Field(Expression.Constant(new Box<T> { Value = comparand }), nameof(Box<T>.Value));

            foreach (var (form, c) in new[] { ("constant", inlined), ("parameter", bound) })
            {
                foreach (var (question, body, nullAnswer) in Questions<TSet, T>(c))
                {
                    var label = $"{name} {question} with {comparand} as a {form}";
                    asked++;
                    failures.AddRange(await QuestionParity.Projected(label, rows, body, nullAnswer));
                    if (body.ReturnType == typeof(bool))
                    {
                        asked++;
                        failures.AddRange(await QuestionParity.Filtered(label, rows, (Expression<Func<QuestionRow<TSet>, bool>>)body));
                    }
                }
            }
        }

        return (failures, asked);
    }

    /// <summary>The questions, as lambdas over a row, with the answer a NULL column gives.</summary>
    private static IEnumerable<(string Name, LambdaExpression Body, object? NullAnswer)> Questions<TSet, T>(Expression c)
        where TSet : class, IValueSet<T>
        where T : IEquatable<T>
    {
        var row    = Expression.Parameter(typeof(QuestionRow<TSet>), "r");
        var values = Expression.Property(Expression.Property(row, nameof(QuestionRow<TSet>.Value)), nameof(IValueSet<T>.Values));
        var e      = Expression.Parameter(typeof(T), "e");

        LambdaExpression Element(Func<Expression, Expression> body) => Expression.Lambda(body(e), e);
        Expression Equal(Expression left)    => Expression.Equal(left, c, false, typeof(T).GetMethod("op_Equality", [typeof(T), typeof(T)]));
        Expression NotEqual(Expression left) => Expression.Not(Equal(left));

        Expression Call(string method, params Expression[] arguments)
        {
            var generic = typeof(Enumerable).GetMethods()
                                            .Single(m => m.Name == method && m.GetParameters().Length == arguments.Length + 1
                                                      && (arguments.Length == 0 || m.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2));
            return Expression.Call(generic.MakeGenericMethod(typeof(T)), [Expression.Convert(values, typeof(IEnumerable<T>)), .. arguments]);
        }

        Expression Chain(string inner, LambdaExpression innerLambda, string outer, params Expression[] arguments)
        {
            var whereMethod = typeof(Enumerable).GetMethods().First(m => m.Name == inner && m.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2)
                                                .MakeGenericMethod(typeof(T));
            var source  = Expression.Call(whereMethod, Expression.Convert(values, typeof(IEnumerable<T>)), innerLambda);
            var generic = typeof(Enumerable).GetMethods()
                                            .Single(m => m.Name == outer && m.GetParameters().Length == arguments.Length + 1
                                                      && (arguments.Length == 0 || m.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2));
            return Expression.Call(generic.MakeGenericMethod(typeof(T)), [source, .. arguments]);
        }

        (string, LambdaExpression, object?) Q(string name, Expression body, object? nullAnswer)
            => (name, Expression.Lambda(body, row), nullAnswer);

        yield return Q("Any()", Call("Any"), false);
        yield return Q("Any(==)", Call("Any", Element(Equal)), false);
        yield return Q("Any(!=)", Call("Any", Element(NotEqual)), false);
        yield return Q("All(==)", Call("All", Element(Equal)), false);
        yield return Q("All(!=)", Call("All", Element(NotEqual)), false);
        yield return Q("!Any(==)", Expression.Not(Call("Any", Element(Equal))), true);
        yield return Q("Count(==)", Expression.Convert(Call("Count", Element(Equal)), typeof(int?)), null);
        yield return Q("Count(!=)", Expression.Convert(Call("Count", Element(NotEqual)), typeof(int?)), null);
        yield return Q("LongCount(!=)", Expression.Convert(Call("LongCount", Element(NotEqual)), typeof(long?)), null);
        yield return Q("Where(!=).Any()", Chain("Where", Element(NotEqual), "Any"), false);
        yield return Q("Where(!=).Count()", Expression.Convert(Chain("Where", Element(NotEqual), "Count"), typeof(int?)), null);
    }
}

/// <summary>Runs one question projected and filtered, and compares the database's answers with memory's, row by row.</summary>
internal static class QuestionParity
{
    internal static async Task<List<string>> Projected<TSet>(
        string label, List<QuestionRow<TSet>> rows, LambdaExpression body, object? nullAnswer, string databaseName = QuestionDbContext.DatabaseName)
        where TSet : class
    {
        var boxed = Expression.Lambda<Func<QuestionRow<TSet>, object?>>(Expression.Convert(body.Body, typeof(object)), body.Parameters);
        var memory = boxed.Compile();

        try
        {
            await using var db = new QuestionDbContext(databaseName);
            var database = await db.Set<QuestionRow<TSet>>().AsNoTracking().OrderBy(r => r.Id).Select(boxed).ToListAsync();

            var lines = new List<string>();
            for (var index = 0; index < rows.Count; index++)
            {
                var expected = rows[index].Value is null ? nullAnswer : memory(rows[index]);
                if (!Equals(expected, database[index]))
                    lines.Add($"{label}, projected, row {rows[index].Id} ({rows[index].Value?.ToString() ?? "NULL"}): memory {expected ?? "NULL"}, database {database[index] ?? "NULL"}");
            }

            return lines;
        }
        catch (Exception exception)
        {
            var inner = exception.InnerException ?? exception;
            return [$"{label}, projected: {inner.GetType().Name}: {inner.Message.Split('\n')[0]}"];
        }
    }

    internal static async Task<List<string>> Filtered<TSet>(
        string label, List<QuestionRow<TSet>> rows, Expression<Func<QuestionRow<TSet>, bool>> predicate, string databaseName = QuestionDbContext.DatabaseName)
        where TSet : class
    {
        var memory = predicate.Compile();
        try
        {
            await using var db = new QuestionDbContext(databaseName);
            var database = await db.Set<QuestionRow<TSet>>().AsNoTracking().Where(predicate).Select(r => r.Id).OrderBy(id => id).ToListAsync();
            var expected = rows.Where(r => r.Value is not null && memory(r)).Select(r => r.Id)
                               .Concat(rows.Where(r => r.Value is null && NullMatches(predicate)).Select(r => r.Id))
                               .Order().ToList();

            return expected.SequenceEqual(database)
                       ? []
                       : [$"{label}, filtered: memory [{string.Join(",", expected)}], database [{string.Join(",", database)}]"];
        }
        catch (Exception exception)
        {
            var inner = exception.InnerException ?? exception;
            return [$"{label}, filtered: {inner.GetType().Name}: {inner.Message.Split('\n')[0]}"];
        }
    }

    /// <summary>A NULL column satisfies only a negated question (<c>!Any</c>): every question over it is false.</summary>
    private static bool NullMatches(LambdaExpression predicate) => predicate.Body.NodeType == ExpressionType.Not;
}

public sealed class QuestionRow<TSet> where TSet : class
{
    public int Id { get; set; }

    public TSet? Value { get; set; }
}

/// <summary>
/// The tables of <see cref="SetElementQuestionParityTests"/>, <see cref="RangeSetElementQuestionParityTests"/>,
/// <see cref="RangeValuesQuestionParityTests"/> and <see cref="RangeSplitQuestionParityTests"/>, one per discovered value set,
/// range set, and discrete or splittable range type, in a database of their own.
/// </summary>
public sealed class QuestionDbContext(string database = QuestionDbContext.DatabaseName) : DbContext
{
    internal const string DatabaseName = "valueranges_questions";

    private static readonly ConcurrentDictionary<string, Lazy<Task>> Created = new();

    /// <summary>
    /// Creates <paramref name="database"/> once for the sweeps, which MSTest may initialize at the same time. A sweep
    /// that writes rows another sweep writes to the same table (the range types of <see cref="RangeSplitQuestionParityTests"/>
    /// and <see cref="RangeValuesQuestionParityTests"/>) uses a database of its own.
    /// </summary>
    internal static Task EnsureDatabase(string database = DatabaseName) => Created.GetOrAdd(database, name => new Lazy<Task>(async () =>
    {
        if (ContainerLifecycle.ConnectionString is null) return;

        await using (var connection = new NpgsqlConnection(ContainerLifecycle.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
            await command.ExecuteNonQueryAsync();
        }

        await using var context = new QuestionDbContext(name);
        await context.Database.EnsureCreatedAsync();
    })).Value;

    internal static string Table(Type setType) => $"question_{FuzzTypes.Name(setType)}";

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(
            new NpgsqlConnectionStringBuilder(ContainerLifecycle.ConnectionString) { Database = database }.ConnectionString,
            npgsql => npgsql.UseValueRangesNodaTime().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var type in FuzzTypes.Sets.Select(t => t.Set)
                                      .Concat(RangeSetElementQuestionParityTests.RangeSets.Select(t => t.Set))
                                      .Concat(RangeValuesQuestionParityTests.Discrete.Select(t => t.Range))
                                      .Concat(RangeSplitQuestionParityTests.Splittable.Select(t => t.Range))
                                      .Distinct())
        {
            var row = modelBuilder.Entity(typeof(QuestionRow<>).MakeGenericType(type));
            row.ToTable(Table(type));
            row.Property(nameof(QuestionRow<StringSet>.Id)).ValueGeneratedNever();
            row.Property(nameof(QuestionRow<StringSet>.Value)).IsRequired(false);
        }

        modelBuilder.HasPostgresRange("timerange", "time");
        modelBuilder.HasPostgresRange("float8range", "double precision");
        modelBuilder.HasPostgresRange("float4range", "real");
    }
}
