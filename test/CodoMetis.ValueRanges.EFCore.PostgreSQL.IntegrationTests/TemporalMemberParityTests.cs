using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// Every public member of the date and time types, found by reflection, read from a bound and from a plain column that
/// holds the same value: what the column answers, the bound answers (#1054). The date part grids ask the members somebody
/// listed; this asks the one nobody thought of.
/// </summary>
/// <remarks>
/// <para>
/// <b>The members</b> are the properties, methods and operators of the types below, the static and extension methods of their
/// assemblies and of Npgsql's <see cref="DbFunctions"/> that take one, and the same again of what each gives, so that
/// <c>InZone(zone).Date.At(time)</c> is one. <b>The arguments</b> are written in the query, captured, and read from a column.
/// <b>The questions</b> are a final <c>Select</c>, the same as a nullable and in a <c>?:</c>, and a filter by equality.
/// </para>
/// <para>
/// The rows are ordinary ones: what a bound answers at the first and last values is <see cref="DatePartExtremeGrid"/>'s.
/// Where the column's query fails, as many do, the bound's may do as it likes.
/// </para>
/// </remarks>
[TestClass]
public sealed class TemporalMemberParityTests
{
    public TestContext TestContext { get; set; } = null!;

    internal static readonly Type[] Types =
    [
        typeof(DateOnly), typeof(DateTime), typeof(DateTimeOffset), typeof(TimeOnly),
        typeof(LocalDate), typeof(LocalDateTime), typeof(Instant), typeof(LocalTime), typeof(ZonedDateTime), typeof(OffsetDateTime), typeof(YearMonth)
    ];

    /// <summary>What a query starts from: the plain column, and the bounds that hold its value.</summary>
    private static readonly (Type Type, LambdaExpression Column, LambdaExpression[] Bounds)[] Subjects =
    [
        S(r => r.Day, r => r.Days.LowerBound()!.Value, r => r.Days2.UpperBound()!.Value),
        S(r => r.Stamp, r => r.Stamps.LowerBound()!.Value, r => r.Stamps.UpperBound()!.Value),
        S(r => r.Moment, r => r.Moments.LowerBound()!.Value, r => r.Moments.UpperBound()!.Value),
        S(r => r.Clock, r => r.Clocks.LowerBound()!.Value),
        S(r => r.LocalDay, r => r.LocalDays.LowerBound()!.Value, r => r.LocalDays2.UpperBound()!.Value),
        S(r => r.LocalStamp, r => r.LocalStamps.LowerBound()!.Value, r => r.LocalStamps.UpperBound()!.Value),
        S(r => r.Point, r => r.Points.LowerBound()!.Value, r => r.Points.UpperBound()!.Value),
    ];

    private static (Type, LambdaExpression, LambdaExpression[]) S<T>(Expression<Func<MemberRow, T>> column, params Expression<Func<MemberRow, T>>[] bounds) => (typeof(T), column, bounds);

    [TestMethod]
    public async Task EveryMember_OfABound_AnswersAsOfAPlainColumn()
    {
        ContainerLifecycle.RequireServer();
        await MemberDbContext.Create();

        var failures = new ConcurrentBag<string>();
        var (asked, members, answered, kept) = (0, new ConcurrentDictionary<string, byte>(), new ConcurrentDictionary<string, byte>(), new ConcurrentDictionary<string, byte>());

        await Parallel.ForEachAsync(Subjects, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (subject, _) =>
        {
            await Task.Yield();
            foreach (var chain in Chains(subject.Type))
            {
                members.TryAdd(chain.Name, 0);
                // What the library keeps in memory in a final Select, as 10.7.0 did, answers as memory does there, where a plain
                // column runs Npgsql's SQL: DatePartReleaseParityTests holds it against 10.7.0 (#1093). In a filter it runs the
                // SQL a plain column runs (review of PR #1102).
                var inMemory = KeptInMemory.Finds(chain.Of(subject.Bounds[0]));
                if (inMemory) kept.TryAdd(chain.Name, 0);
                var column = chain.Of(subject.Column);
                foreach (var (form, ask) in Forms(chain.Type))
                {
                    if (inMemory && form.StartsWith("Select", StringComparison.Ordinal)) continue;
                    var expected = ask(column, null, out var value);
                    if (expected.StartsWith('!')) continue;
                    answered.TryAdd(chain.Name, 0);
                    foreach (var bound in chain.Depth == 1 ? subject.Bounds : subject.Bounds[^1..])
                    {
                        Interlocked.Increment(ref asked);
                        var actual = ask(chain.Of(bound), value, out var _);
                        if (actual != expected) failures.Add($"{subject.Type.Name}.{chain.Name}, {form} | {Text(bound.Body)}: column [{expected}], bound [{actual}]");
                    }

                    // The column itself, after a Concat, in a query that reads a bound too.
                    if (chain.Depth > 1 || form != "Select") continue;
                    Interlocked.Increment(ref asked);
                    var beside = Beside(column);
                    if (beside != expected) failures.Add($"{subject.Type.Name}.{chain.Name}, column after a Concat beside a bound: alone [{expected}], beside [{beside}]");
                }
            }
        });

        TestContext.WriteLine($"{members.Count} members and chains, {answered.Count} of them answered by a column, {kept.Count} kept in memory, {asked} questions of a bound");
        Assert.IsGreaterThan(500, answered.Count, "too few members were found");
        Candidates.Verdict(nameof(TemporalMemberParityTests), [.. failures], $"{failures.Count} of {asked} answers differ ({answered.Count} of {members.Count} members answered)", shown: 150,
                           method: nameof(EveryMember_OfABound_AnswersAsOfAPlainColumn));
    }

    /// <summary>
    /// Whether a chain reads a member the library keeps in memory where it reads a bound: a change of time zone or a
    /// <c>Period</c> of a step, and <c>ToString()</c> of a <see cref="DateTime"/> or <see cref="DateTimeOffset"/> (DatePartInMemory).
    /// </summary>
    private sealed class KeptInMemory : ExpressionVisitor
    {
        private bool _found;

        public static bool Finds(LambdaExpression chain)
        {
            var finder = new KeptInMemory();
            finder.Visit(chain.Body);
            return finder._found;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var method = node.Method;
            var value  = node.Object ?? (node.Arguments.Count > 0 ? node.Arguments[0] : null);
            _found |= value is not null && BeyondTheStore(value);
            _found |= method.Name == nameof(ToString) && (method.DeclaringType == typeof(DateTime) || method.DeclaringType == typeof(DateTimeOffset)
                                                       || node.Object?.Type == typeof(DateTime) || node.Object?.Type == typeof(DateTimeOffset))
                   || value is not null && Step(value)
                   && (method.Name is nameof(DateTime.ToUniversalTime) or nameof(DateTime.ToLocalTime) && (method.DeclaringType == typeof(DateTime) || method.DeclaringType == typeof(DateTimeOffset))
                    || method.DeclaringType == typeof(TimeZoneInfo) && method.Name.StartsWith("ConvertTime", StringComparison.Ordinal)
                    || method.DeclaringType == typeof(LocalDate) && method.ReturnType == typeof(Period));
            return base.VisitMethodCall(node);
        }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            _found |= node.Method is { DeclaringType: var owner, ReturnType: var type } && owner == typeof(LocalDate) && type == typeof(Period) && (Step(node.Left) || Step(node.Right))
                   // A step after one a final Select keeps in memory runs in memory too: LocalDate.At(time) - LocalDateTime is memory's Period.
                   || BeyondTheStore(node.Left) || BeyondTheStore(node.Right);
            return base.VisitBinary(node);
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            _found |= node.Expression is { } inner && BeyondTheStore(inner);
            return base.VisitMember(node);
        }

        private static bool BeyondTheStore(Expression value) => value switch
        {
            MethodCallExpression { Method: { Name: nameof(LocalDate.At), DeclaringType: var owner } } when owner == typeof(LocalDate) => true,
            BinaryExpression { Method: { Name: "op_Addition", DeclaringType: var owner, ReturnType: var type } } when owner == typeof(LocalDate) && type == typeof(LocalDateTime) => true,
            MemberExpression { Member: { Name: nameof(DateTime.TimeOfDay), DeclaringType: var owner }, Expression: var of } when (owner == typeof(DateTime) || owner == typeof(DateTimeOffset))
                && !(of is MemberExpression { Expression.Type: var through } && through == typeof(DateTimeOffset)) => true,
            _ => false
        };

        /// <summary>A part computed from the bound, not the bound itself.</summary>
        private static bool Step(Expression value) => value is not MemberExpression { Member.Name: "Value" } && value is MethodCallExpression or MemberExpression or BinaryExpression or UnaryExpression;
    }

    // ---- members -------------------------------------------------------------------------------------------------

    /// <summary>One member, or one read from what another gives, of a value it is handed.</summary>
    internal sealed record Chain(string Name, Type Type, int Depth, Func<Expression, ParameterExpression, Expression> Body)
    {
        public LambdaExpression Of(LambdaExpression value) => Expression.Lambda(Body(value.Body, value.Parameters[0]), value.Parameters[0]);
    }

    internal static IEnumerable<Chain> Chains(Type type)
    {
        foreach (var first in Members(type))
        {
            yield return first;
            // The first step's argument is written in the query; the second's in every way.
            if (first.Name.EndsWith("@captured)", StringComparison.Ordinal) || first.Name.EndsWith("@column)", StringComparison.Ordinal) || !Types.Contains(first.Type)) continue;
            foreach (var second in Members(first.Type))
                yield return new Chain($"{first.Name}.{second.Name}", second.Type, 2, (value, row) => second.Body(first.Body(value, row), row));
        }
    }

    private static readonly ConcurrentDictionary<Type, IReadOnlyList<Chain>> Known = new();

    private static IReadOnlyList<Chain> Members(Type type) => Known.GetOrAdd(type, static type => [.. Find(type)]);

    private static IEnumerable<Chain> Find(Type type)
    {
        const BindingFlags instance = BindingFlags.Public | BindingFlags.Instance, statics = BindingFlags.Public | BindingFlags.Static;

        foreach (var property in type.GetProperties(instance).Where(p => p.GetIndexParameters().Length == 0).OrderBy(p => p.Name, StringComparer.Ordinal))
            yield return new Chain(property.Name, property.PropertyType, 1, (value, _) => Expression.Property(value, property));

        var methods = type.GetMethods(instance).Where(m => !m.IsSpecialName)
                          .Concat(Types.Append(typeof(TimeZoneInfo)).Append(typeof(Period)).SelectMany(t => t.GetMethods(statics)))
                          .Concat(new[] { typeof(LocalDate).Assembly }.SelectMany(a => a.GetExportedTypes()).Where(t => t.IsDefined(typeof(ExtensionAttribute))).SelectMany(t => t.GetMethods(statics)))
                          .Concat(typeof(NpgsqlDbFunctionsExtensions).GetMethods(statics))
                          .Concat(typeof(NpgsqlNodaTimeDbFunctionsExtensions).GetMethods(statics))
                          .Where(m => !m.IsGenericMethod && m.ReturnType != typeof(void) && !m.ReturnType.IsByRefLike && m.Name is not (nameof(GetHashCode) or nameof(GetType)))
                          .Distinct();
        foreach (var method in methods.OrderBy(m => m.ToString(), StringComparer.Ordinal))
        {
            var parameters = method.GetParameters();
            var functions  = parameters is [{ ParameterType: var first }, ..] && first == typeof(DbFunctions) ? 1 : 0;
            var at         = method.IsStatic ? functions : -1;
            if (method.IsStatic && (parameters.Length <= at || parameters[at].ParameterType != type)) continue;

            var given = parameters.Skip(at + 1).Select(p => Arguments.GetValueOrDefault(p.ParameterType)).ToList();
            if (given.Contains(null)) continue;

            foreach (var how in given.Count == 0 ? new[] { "" } : ["inline", "@captured", "@column"])
            {
                if (how == "@column" && given.Any(g => g!.Column is null)) continue;
                yield return new Chain($"{method.Name}({string.Join(", ", given.Select((_, i) => parameters[at + 1 + i].ParameterType.Name))}{(how == "" ? "" : " " + how)})", method.ReturnType, 1,
                    (value, row) =>
                    {
                        var arguments = given.Select(g => g!.Write(how, row));
                        if (!method.IsStatic) return Expression.Call(value, method, arguments);
                        if (Operator(method, value, arguments) is { } binary) return binary;
                        return Expression.Call(method, [.. functions == 1 ? [Expression.Constant(EF.Functions, typeof(DbFunctions))] : Array.Empty<Expression>(), value, .. arguments]);
                    });
            }
        }
    }

    /// <summary>An operator as the compiler writes it, <c>x + y</c>, where it has an expression.</summary>
    private static Expression? Operator(MethodInfo method, Expression value, IEnumerable<Expression> arguments)
        => method.IsSpecialName && arguments.ToList() is [var other]
               ? method.Name switch
               {
                   "op_Addition"           => Expression.Add(value, other, method),
                   "op_Subtraction"        => Expression.Subtract(value, other, method),
                   "op_Equality"           => Expression.Equal(value, other, false, method),
                   "op_Inequality"         => Expression.NotEqual(value, other, false, method),
                   "op_LessThan"           => Expression.LessThan(value, other, false, method),
                   "op_LessThanOrEqual"    => Expression.LessThanOrEqual(value, other, false, method),
                   "op_GreaterThan"        => Expression.GreaterThan(value, other, false, method),
                   "op_GreaterThanOrEqual" => Expression.GreaterThanOrEqual(value, other, false, method),
                   _                       => null
               }
               : null;

    private sealed record Argument(Type Type, object Value, LambdaExpression? Column)
    {
        public Expression Write(string how, ParameterExpression row)
        {
            switch (how)
            {
                case "inline": return Expression.Constant(Value, Type);
                case "@column": return new DatePartExtremeGrid.Replacer(Column!.Parameters[0], row).Visit(Column.Body)!;
            }

            var box = Activator.CreateInstance(typeof(StrongBox<>).MakeGenericType(Type), Value)!;
            return Expression.Field(Expression.Constant(box), nameof(StrongBox<int>.Value));
        }
    }

    private static readonly Dictionary<Type, Argument> Arguments = new Argument[]
    {
        A(2, r => r.Number), A(2.0, r => r.Real), A(2L, r => r.Long), A("Europe/Berlin", r => r.Zone),
        A(new TimeOnly(9, 30), r => r.Clock), A(TimeSpan.FromHours(3), r => r.Span), A(new DateOnly(2026, 2, 3), r => r.Day2),
        A(new DateTime(2026, 2, 3, 4, 5, 6), r => r.Stamp), A(new DateTimeOffset(2026, 2, 3, 4, 5, 6, TimeSpan.Zero), r => r.Moment),
        A(new LocalTime(9, 30), r => r.LocalClock), A(new LocalDate(2026, 2, 3), r => r.LocalDay3), A(new LocalDateTime(2026, 2, 3, 4, 5), r => r.LocalStamp),
        A(Instant.FromUtc(2026, 2, 3, 4, 5), r => r.Point), A(Duration.FromHours(3), r => r.Elapsed), A(Period.FromDays(3), r => r.Months),
        A(DateTimeZoneProviders.Tzdb["Europe/Berlin"], null), A(DateTimeKind.Utc, null), A(TimeZoneInfo.Utc, null), A(Offset.FromHours(2), null),
        A(CalendarSystem.Iso, null), A(IsoDayOfWeek.Monday, null), A(MidpointRounding.ToEven, null), A<IFormatProvider>(CultureInfo.InvariantCulture, null),
    }.ToDictionary(a => a.Type);

    private static Argument A<T>(T value, Expression<Func<MemberRow, T>>? column) => new(typeof(T), value!, column);

    // ---- questions -----------------------------------------------------------------------------------------------

    private delegate string Question(LambdaExpression member, object? value, out object? first);

    private static IEnumerable<(string, Question)> Forms(Type type)
    {
        yield return ("Select", (LambdaExpression member, object? _, out object? first) => Read(member, out first));

        if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
        {
            var nullable = typeof(Nullable<>).MakeGenericType(type);
            yield return ("Select as a nullable", (LambdaExpression member, object? _, out object? first) => Read(Expression.Lambda(Expression.Convert(member.Body, nullable), member.Parameters), out first));
            yield return ("Select in a ?:", (LambdaExpression member, object? _, out object? first) => Read(
                Expression.Lambda(Expression.Condition(
                    Expression.GreaterThan(Expression.Property(member.Parameters[0], nameof(MemberRow.Id)), Expression.Constant(1)),
                    Expression.Convert(member.Body, nullable), Expression.Constant(null, nullable)), member.Parameters), out first));
        }

        yield return ("Where ==", (LambdaExpression member, object? value, out object? first) =>
        {
            first = value;
            if (value is null && Read(member, out first).StartsWith('!') || first is null) return "!no value";
            try
            {
                var equal = Expression.Equal(member.Body, Expression.Field(Expression.Constant(Activator.CreateInstance(typeof(StrongBox<>).MakeGenericType(type), first)), nameof(StrongBox<int>.Value)));
                var test  = Expression.Lambda<Func<MemberRow, bool>>(equal, member.Parameters);
                using var db = new MemberDbContext();
                return string.Join(",", db.Rows.Where(test).OrderBy(r => r.Id).Select(r => r.Id));
            }
            catch (Exception exception) { return Failed(exception); }
        });
    }

    private static string Read(LambdaExpression member, out object? first)
    {
        object?[] arguments = [member, null];
        var text = (string)typeof(TemporalMemberParityTests).GetMethod(nameof(Select), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(member.ReturnType).Invoke(null, arguments)!;
        first = arguments[1];
        return text;
    }

    private static string Select<T>(LambdaExpression member, out object? first)
    {
        first = null;
        try
        {
            using var db = new MemberDbContext();
            var answers = db.Rows.OrderBy(r => r.Id).Select((Expression<Func<MemberRow, T>>)member).ToList();
            first = answers[0];
            return string.Join(", ", answers.Select(a => Text(a)));
        }
        catch (Exception exception) { return Failed(exception); }
    }

    private static string Beside(LambdaExpression member)
        => (string)typeof(TemporalMemberParityTests).GetMethod(nameof(SelectBeside), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(member.ReturnType).Invoke(null, [member])!;

    private static string SelectBeside<T>(LambdaExpression member)
    {
        try
        {
            using var db = new MemberDbContext();
            return string.Join(", ", db.Rows.Where(r => r.Id < 2 && r.Days.LowerBound() != null).Concat(db.Rows.Where(r => r.Id >= 2)).OrderBy(r => r.Id)
                                       .Select((Expression<Func<MemberRow, T>>)member).ToList().Select(a => Text(a)));
        }
        catch (Exception exception) { return Failed(exception); }
    }

    private static string Failed(Exception exception)
    {
        while (exception.InnerException is { } inner) exception = inner;
        return $"!{exception.GetType().Name} {(exception as PostgresException)?.SqlState} {exception.Message.Split('\n')[0]}";
    }

    private static string Text(object? value) => value switch
    {
        null           => "NULL",
        DateTime time  => time.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset => ((DateTimeOffset)value).ToString("O", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _              => value.ToString() ?? ""
    };

    // ---- rows ----------------------------------------------------------------------------------------------------

    public sealed class MemberRow
    {
        public int Id { get; set; }

        public DateOnly Day { get; set; }
        public DateRange Days { get; set; } = null!;
        public DateRange Days2 { get; set; } = null!;
        public DateTime Stamp { get; set; }
        public DateTimeRange Stamps { get; set; } = null!;
        public DateTimeOffset Moment { get; set; }
        public DateTimeOffsetRange Moments { get; set; } = null!;
        public TimeOnly Clock { get; set; }
        public TimeRange Clocks { get; set; } = null!;
        public LocalDate LocalDay { get; set; }
        public LocalDateRange LocalDays { get; set; } = null!;
        public LocalDateRange LocalDays2 { get; set; } = null!;
        public LocalDateTime LocalStamp { get; set; }
        public LocalDateTimeRange LocalStamps { get; set; } = null!;
        public Instant Point { get; set; }
        public InstantRange Points { get; set; } = null!;

        public int Number { get; set; }
        public long Long { get; set; }
        public double Real { get; set; }
        public string Zone { get; set; } = "Europe/Berlin";
        public TimeSpan Span { get; set; }
        public DateOnly Day2 { get; set; }
        public LocalTime LocalClock { get; set; }
        public LocalDate LocalDay3 { get; set; }
        public Duration Elapsed { get; set; }
        public Period Months { get; set; } = null!;
    }

    private sealed class MemberDbContext : DbContext
    {
        private const string Name = "valueranges_temporal_members";

        public DbSet<MemberRow> Rows => Set<MemberRow>();

        public static async Task Create()
        {
            await using (var connection = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString))
            {
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Name} WITH (FORCE); CREATE DATABASE {Name}", connection);
                await command.ExecuteNonQueryAsync();
            }

            await using var db = new MemberDbContext();
            await db.Database.EnsureCreatedAsync();
            foreach (var (id, at) in new[] { (1, new DateTime(2026, 3, 15, 10, 30, 15, 123).AddTicks(4560)), (2, new DateTime(2024, 12, 31, 23, 5, 59)), (3, new DateTime(1999, 1, 1)) })
            {
                var day   = DateOnly.FromDateTime(at);
                var clock = TimeOnly.FromDateTime(at);
                var local = LocalDateTime.FromDateTime(at);
                var point = local.InUtc().ToInstant();
                var zero  = new DateTimeOffset(at, TimeSpan.Zero);
                db.Add(new MemberRow
                {
                    Id = id, Day = day, Days = DateRange.CreateFinite(day, day.AddDays(9), true, true), Days2 = DateRange.CreateFinite(day.AddDays(-9), day, true, true),
                    Stamp = at, Stamps = DateTimeRange.CreateFinite(at, at, true, true), Moment = zero, Moments = DateTimeOffsetRange.CreateFinite(zero, zero, true, true),
                    Clock = clock, Clocks = TimeRange.CreateFinite(clock, clock, true, true),
                    LocalDay = local.Date, LocalDays = LocalDateRange.CreateFinite(local.Date, local.Date.PlusDays(9), true, true), LocalDays2 = LocalDateRange.CreateFinite(local.Date.PlusDays(-9), local.Date, true, true),
                    LocalStamp = local, LocalStamps = LocalDateTimeRange.CreateFinite(local, local, true, true), Point = point, Points = InstantRange.CreateFinite(point, point, true, true),
                    Number = id, Long = id, Real = id + 0.5, Span = TimeSpan.FromMinutes(id), Day2 = day.AddDays(id), LocalClock = new LocalTime(7, id), LocalDay3 = local.Date.PlusDays(id),
                    Elapsed = Duration.FromMinutes(id), Months = Period.FromMonths(id)
                });
            }

            await db.SaveChangesAsync();
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                new NpgsqlConnectionStringBuilder(ContainerLifecycle.ServerConnectionString) { Database = Name }.ConnectionString,
                npgsql => npgsql.UseValueRangesNodaTime().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("timerange", "time without time zone");
            var row = modelBuilder.Entity<MemberRow>();
            row.Property(r => r.Id).ValueGeneratedNever();
            row.Property(r => r.Stamp).HasColumnType("timestamp without time zone");
        }
    }
}
