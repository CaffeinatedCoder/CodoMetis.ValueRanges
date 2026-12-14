using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// <c>ExecuteUpdate</c> refuses a value that may be null for a required range or range set inside a JSON column (#787),
/// and no other (#843): every public member that returns a range or a range set, over required columns only, gives a
/// value on every row, so its result has to reach the command.
/// </summary>
/// <remarks>
/// <para>
/// The guard read a NULL argument as a NULL result. An absent bound is one, <c>int4range(r."Id", NULL, '[)')</c>, so
/// every open-ended range was refused, and every operator over one.
/// </para>
/// <para>
/// The types and the members are discovered: the static factories of each range type, the members of its range set
/// type, and the extension methods over either. Parameters take a required column of their type, an <c>int</c> the id,
/// and a <c>bool</c> the constant <c>true</c>. A member that doesn't translate is none of this test's business; the
/// count of those that reach the command keeps the discovery honest.
/// </para>
/// </remarks>
[TestClass]
public sealed class JsonSetterNullabilityTests
{
    public static IEnumerable<object[]> RangeTypes()
        => typeof(Int32Range).Assembly.GetTypes()
                             .Where(type => type is { IsPublic: true, IsAbstract: true, IsGenericType: false } && Interface(type, typeof(IRangeFactory<,>)) is not null)
                             .OrderBy(type => type.Name, StringComparer.Ordinal)
                             .SelectMany(type => new object[] { null!, 16 }, (type, major) => new[] { type, major });

    [TestMethod]
    public void EveryRangeType_IsDiscovered() => Assert.IsGreaterThanOrEqualTo(8, RangeTypes().Select(row => row[0]).Distinct().Count());

    [TestMethod]
    [DynamicData(nameof(RangeTypes))]
    public void AMemberOverRequiredColumns_IntoARequiredPropertyOfADocument_IsNotRefusedAsMaybeNull(Type range, int? postgresMajor)
        => ((Action<int?>)typeof(JsonSetterNullabilityTests).GetMethod(nameof(Sweep), BindingFlags.NonPublic | BindingFlags.Static)!
                                                      .MakeGenericMethod(SetOf(Interface(range, typeof(IRangeFactory<,>))!.GetGenericArguments()))
                                                      .CreateDelegate(typeof(Action<int?>)))(postgresMajor);

    private static Type[] SetOf(Type[] family) => [.. family, typeof(RangeSet<,>).MakeGenericType(family)];

    private static void Sweep<TRange, T, TSet>(int? postgresMajor)
        where TRange : class
        where T : struct
        where TSet : class
    {
        var row     = Expression.Parameter(typeof(Row<TRange, T, TSet>), "r");
        var reached = new List<string>();
        var refused = new List<string>();
        var other   = new List<string>();

        foreach (var (name, call) in Calls(row, typeof(TRange), typeof(T), typeof(TSet)))
        {
            using var context = new Context<TRange, T, TSet>(postgresMajor);
            try
            {
                if (call.Type == typeof(TRange))
                    context.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Range, Expression.Lambda<Func<Row<TRange, T, TSet>, TRange>>(call, row)));
                else
                    context.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Set, Expression.Lambda<Func<Row<TRange, T, TSet>, TSet>>(call, row)));
            }
            catch (Exception thrown)
            {
                var message = Messages(thrown);
                (message.Contains("UPDATE ") ? reached : message.Contains("inside a JSON column to null") ? refused : other).Add(name);
            }
        }

        Assert.AreEqual("", string.Join(", ", refused), $"{typeof(TRange).Name}: refused as maybe null; reached the command: {string.Join(", ", reached)}; neither: {string.Join(", ", other)}");
        foreach (var member in new[] { "CreateFinite", "CreateUnboundedEnd", "CreateUnboundedStart", $"Intersect({typeof(TRange).Name},", $"Merge({typeof(TRange).Name},", $"Union({typeof(TRange).Name},", "Complement()" })
            Assert.IsTrue(reached.Any(name => name.StartsWith(member, StringComparison.Ordinal)), $"{typeof(TRange).Name}: {member} did not reach the command, so the discovery is broken. Neither: {string.Join(", ", other)}");
    }

    /// <summary>
    /// An operator over an open-ended range is NULL where its other operand is, and only there: the open side must not
    /// hide a nullable column.
    /// </summary>
    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void AnOperatorOverAnOpenEndedRange_IsJudgedByItsOtherOperand(int? postgresMajor)
    {
        using var context = new Context<Int32Range, int, RangeSet<Int32Range, int>>(postgresMajor);

        foreach (var runs in new Action[]
                 {
                     () => context.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Range, r => r.A.Intersect(Int32Range.CreateUnboundedEnd(r.Id, true)))),
                     () => context.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Range, r => r.Id > 0 ? Int32Range.CreateUnboundedStart(r.Id, true) : r.A)),
                     () => context.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Range, r => r.Maybe ?? Int32Range.CreateUnboundedEnd(r.Id, true)))
                 })
            StringAssert.Contains(Messages(Assert.Throws<Exception>(runs)), "UPDATE ");

        foreach (var refused in new Action[]
                 {
                     () => context.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Range, r => r.Maybe!.Intersect(Int32Range.CreateUnboundedEnd(r.Id, true)))),
                     () => context.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Range, r => r.Id > 0 ? Int32Range.CreateUnboundedEnd(r.Id, true) : r.Maybe!))
                 })
            StringAssert.Contains(Messages(Assert.Throws<Exception>(refused)), "'Doc.Range' inside a JSON column to null");
    }

    /// <summary>Every call that gives a range or a range set from the row's required columns.</summary>
    private static IEnumerable<(string Name, Expression Call)> Calls(ParameterExpression row, Type range, Type element, Type set)
    {
        Expression Column(string name) => Expression.Property(row, name);

        Expression? Argument(Type type, int index)
            => type == range           ? Column(index % 2 == 0 ? "A" : "B")
             : type == set             ? Column(index % 2 == 0 ? "Sets" : "Others")
             : type == element         ? Column(index % 2 == 0 ? "From" : "To")
             : type == typeof(int)     ? Column("Id")
             : type == typeof(DateOnly) ? Column("Day")
             : type == typeof(bool)    ? Expression.Constant(true)
             : type.IsAssignableTo(typeof(System.Collections.IEnumerable)) ? null // an aggregate's input, not a column's value
             : type.IsAssignableFrom(range) ? Column(index % 2 == 0 ? "A" : "B")  // an interface parameter takes the column
             : type.IsAssignableFrom(set)   ? Column(index % 2 == 0 ? "Sets" : "Others")
             : null;

        (string, Expression)? Call(MethodInfo method, Expression? instance)
        {
            if (method.ReturnType != range && method.ReturnType != set) return null;

            var offset    = instance is null ? 0 : 1;
            var arguments = method.GetParameters().Select((parameter, index) => Argument(parameter.ParameterType, index + offset)).ToList();
            return arguments.Contains(null)
                       ? null
                       : ($"{method.Name}({string.Join(",", method.GetParameters().Select(parameter => parameter.ParameterType.Name))})",
                          Expression.Call(instance, method, arguments!));
        }

        const BindingFlags Declared = BindingFlags.Public | BindingFlags.DeclaredOnly;
        foreach (var method in range.GetMethods(Declared | BindingFlags.Static).Concat(set.GetMethods(Declared | BindingFlags.Static)).Where(method => !method.IsGenericMethod))
            if (Call(method, null) is { } call) yield return call;

        foreach (var method in set.GetMethods(Declared | BindingFlags.Instance).Where(method => !method.IsGenericMethod))
            if (Call(method, Column("Sets")) is { } call) yield return call;

        foreach (var method in range.Assembly.GetTypes().Where(type => type is { IsPublic: true, IsSealed: true, IsAbstract: true })
                                    .SelectMany(type => type.GetMethods(Declared | BindingFlags.Static))
                                    .Where(method => method.IsDefined(typeof(ExtensionAttribute), false)))
            if (Closed(method, range, element, set) is { } closed && Call(closed, null) is { } call) yield return call;
    }

    /// <summary>A generic extension method closed over the family by the names of its type parameters.</summary>
    private static MethodInfo? Closed(MethodInfo method, Type range, Type element, Type set)
    {
        if (!method.IsGenericMethodDefinition) return method;

        var arguments = method.GetGenericArguments().Select(argument => argument.Name switch { "TRange" => range, "T" => element, "TSet" => set, _ => null }).ToArray();
        if (arguments.Contains(null)) return null;
        try { return method.MakeGenericMethod(arguments!); }
        catch (ArgumentException) { return null; }
    }

    private static Type? Interface(Type type, Type definition)
        => type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == definition);

    private static string Messages(Exception exception)
        => string.Join(" | ", Chain(exception).Select(e => e.Message));

    private static IEnumerable<Exception> Chain(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException) yield return exception;
    }

    public sealed class Row<TRange, T, TSet>
        where T : struct
    {
        public int Id { get; set; }

        public DateOnly Day { get; set; }

        public T From { get; set; }

        public T To { get; set; }

        public TRange A { get; set; } = default!;

        public TRange B { get; set; } = default!;

        public TRange? Maybe { get; set; }

        public TSet Sets { get; set; } = default!;

        public TSet Others { get; set; } = default!;

        public Document<TRange, TSet> Doc { get; set; } = new();
    }

    public sealed class Document<TRange, TSet>
    {
        public TRange Range { get; set; } = default!;

        public TSet Set { get; set; } = default!;
    }

    /// <param name="postgresMajor">The PostgreSQL version Npgsql is told it targets: it decides the form of the setter (see <see cref="ExecuteUpdateGuardTests"/>).</param>
    private sealed class Context<TRange, T, TSet>(int? postgresMajor) : DbContext
        where TRange : class
        where T : struct
        where TSet : class
    {
        public DbSet<Row<TRange, T, TSet>> Rows => Set<Row<TRange, T, TSet>>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql =>
            {
                npgsql.UseValueRanges();
                if (postgresMajor is { } major) npgsql.SetPostgresVersion(major, 0);
            }).AddInterceptors(new StopBeforeTheCommand());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Row<TRange, T, TSet>>(row =>
            {
                row.ToTable("Rows");
                foreach (var name in new[] { "A", "B", "Sets", "Others" }) row.Property(name).IsRequired();
                row.ComplexProperty(r => r.Doc, doc =>
                {
                    doc.ToJson();
                    doc.Property(d => d.Range).IsRequired();
                    doc.Property(d => d.Set).IsRequired();
                });
            });
    }

    private sealed class StopBeforeTheCommand : DbCommandInterceptor
    {
        public override DbCommand CommandInitialized(CommandEndEventData eventData, DbCommand result)
            => throw new InvalidOperationException(result.CommandText);
    }
}
