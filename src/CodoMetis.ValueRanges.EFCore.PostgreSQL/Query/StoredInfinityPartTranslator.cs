using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Translates a part of a temporal value read out of a range, range set or value set: a property or an instance method of
/// it, or a chain of them, <c>Month</c>, <c>Date.Year</c>, <c>InUtc().Day</c>, <c>AddDays(n)</c> (#940).
/// </summary>
/// <remarks>
/// <para>
/// It sees the value as SQL, where <see cref="TemporalOrigin"/> tells whether it is this library's, however the query
/// carried it (#1011), and answers <see langword="null"/> for any other: a plain column's part is translated as if this
/// package were not there. The query itself is not changed, so a part nobody translates runs in memory as it is written.
/// </para>
/// <para>
/// How a part is computed is the provider's to say. It is asked for the part of the value, once as a finite one and once at
/// each stand-in, through <see cref="IMemberTranslatorProvider"/> and <see cref="IMethodCallTranslatorProvider"/>, where this
/// translator steps aside. A chain is translated one member at a time, so what one step learned is kept in its result
/// (<see cref="StoredInfinityPart.Pack"/>), and the next one goes on from there.
/// </para>
/// <para>
/// One answer of the provider is not kept as it is: <c>Second</c>, which it rounds where memory cuts the fraction off
/// (<see cref="WholeSeconds"/>).
/// </para>
/// <para>
/// It is the first plugin (<see cref="Register"/>): Npgsql's NodaTime plugin would take the parts of its types before it.
/// </para>
/// </remarks>
internal sealed class StoredInfinityPartTranslator(IServiceProvider services, ISqlExpressionFactory sqlExpressionFactory, IRelationalTypeMappingSource typeMappingSource)
    : IMemberTranslator, IMethodCallTranslator
{
    private readonly StoredInfinityPart _part = new(sqlExpressionFactory, typeMappingSource);

    /// <summary>The provider is being asked, so this translator is not.</summary>
    private bool _asking;

    /// <summary>Puts both plugins before every other. Idempotent.</summary>
    internal static void Register(IServiceCollection services)
    {
        First<IMemberTranslatorPlugin, MemberPlugin>(services);
        First<IMethodCallTranslatorPlugin, MethodPlugin>(services);
    }

    private static void First<TService, TPlugin>(IServiceCollection services)
    {
        for (var i = services.Count - 1; i >= 0; i--)
            if (services[i].ServiceType == typeof(TService) && services[i].ImplementationType == typeof(TPlugin)) services.RemoveAt(i);
        services.Insert(0, ServiceDescriptor.Scoped(typeof(TService), typeof(TPlugin)));
    }

    private sealed class MemberPlugin(IServiceProvider services, ISqlExpressionFactory sql, IRelationalTypeMappingSource mappings) : IMemberTranslatorPlugin
    {
        public IEnumerable<IMemberTranslator> Translators { get; } = [new StoredInfinityPartTranslator(services, sql, mappings)];
    }

    private sealed class MethodPlugin(IServiceProvider services, ISqlExpressionFactory sql, IRelationalTypeMappingSource mappings) : IMethodCallTranslatorPlugin
    {
        public IEnumerable<IMethodCallTranslator> Translators { get; } = [new StoredInfinityPartTranslator(services, sql, mappings)];
    }

    /// <inheritdoc />
    public SqlExpression? Translate(SqlExpression? instance, MemberInfo member, Type returnType, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        // DateTimeOffset.LocalDateTime is a change of time zone, as ToLocalTime() is: an arm would be built in the process's zone (review of PR #1102).
        if (member is PropertyInfo { Name: nameof(DateTimeOffset.LocalDateTime) } local && local.DeclaringType == typeof(DateTimeOffset)) return null;

        var second = IsSecond(member);
        return Part(instance, member, [], returnType, Provider, second ? WholeSeconds : null) ?? (second ? SecondOfATime(instance, Provider) : null);

        SqlExpression? Provider(SqlExpression value, IReadOnlyList<SqlExpression> given)
            => services.GetRequiredService<IMemberTranslatorProvider>().Translate(value, member, returnType, logger);
    }

    /// <summary><c>Second</c> of a <see cref="DateTime"/>, <see cref="DateTimeOffset"/> or <see cref="TimeOnly"/>, which Npgsql rounds (<see cref="WholeSeconds"/>).</summary>
    private static bool IsSecond(MemberInfo member)
        => member is PropertyInfo { Name: nameof(DateTime.Second) } property
        && (property.DeclaringType == typeof(DateTime) || property.DeclaringType == typeof(DateTimeOffset) || property.DeclaringType == typeof(TimeOnly));

    /// <summary>
    /// Npgsql's SQL of <c>Second</c> with the fraction cut off, as memory answers it. Npgsql writes
    /// <c>date_part('second', x)::int</c>, and PostgreSQL's cast to <c>integer</c> rounds: 30.75 seconds are 31, and 59.5 are 60,
    /// a second no clock shows (#989, #1156). It becomes <c>floor(date_part('second', x))::int</c>, as Npgsql itself writes
    /// <c>Millisecond</c> and the seconds of a <see cref="TimeSpan"/>.
    /// </summary>
    /// <remarks>
    /// It is rewritten here and not in the query: in SQL it is right in a filter, an ordering and a grouping too, and nothing
    /// around it has to run in memory (the review of PR #1157 lists what that broke). An answer that is neither Npgsql's cast
    /// over <c>date_part('second', …)</c> nor floored already is not passed on: nobody has shown that it does not round.
    /// </remarks>
    private SqlExpression WholeSeconds(SqlExpression answer)
        => answer switch
        {
            SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: SqlFunctionExpression { Name: "date_part", Arguments: [SqlConstantExpression { Value: "second" }, _] } seconds } cast
                => cast.Update(sqlExpressionFactory.Function("floor", [seconds], nullable: true, argumentsPropagateNullability: [true], seconds.Type, seconds.TypeMapping)),
            SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: SqlFunctionExpression { Name: "floor", Arguments: [SqlFunctionExpression { Name: "date_part", Arguments: [SqlConstantExpression { Value: "second" }, _] }] } }
                => answer,
            _ => throw new InvalidOperationException(
                     $"Cannot read Second of a value of a range or set in the database: the provider wrote it as '{ExpressionPrinter.Print(answer)}', a form this version of "
                   + "CodoMetis.ValueRanges.EFCore.PostgreSQL does not know, so it cannot tell whether the fraction of a second is cut off or rounded. "
                   + "Read the value itself in the query and call Second on the loaded value.")
        };

    /// <summary>
    /// <c>Second</c> of a <see cref="TimeOnly"/> read out of a type of this library, a bound of a <c>TimeRange</c> or an element
    /// of a <c>TimeSet</c>: a time has no stored infinity, so <see cref="Part"/> does not take it, and Npgsql's SQL rounds
    /// it as it does a timestamp's (<see cref="WholeSeconds"/>). A plain <c>time</c> column is left to Npgsql.
    /// </summary>
    private SqlExpression? SecondOfATime(SqlExpression? instance, Func<SqlExpression, IReadOnlyList<SqlExpression>, SqlExpression?> translate)
    {
        if (_asking || instance is null || StoredInfinityPart.Underlying(instance.Type) != typeof(TimeOnly) || TemporalOrigin.Of(instance) != Origin.Library) return null;

        _asking = true;
        try { return translate(instance, []) is { } answer ? WholeSeconds(answer) : null; }
        finally { _asking = false; }
    }

    /// <inheritdoc />
    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        // A comparison is not a part: its other operand may be an infinity too, which a finite stand-in is not. Nor is a change
        // of time zone: memory's answer at an extreme is in the process's zone, the server's for every other row in the session's,
        // so an arm would order and compare the extremes apart from the rest (#1081). It is Npgsql's, as in 10.7.0.
        if (method.Name is nameof(Equals) or "CompareTo" or nameof(DateTime.ToUniversalTime) or nameof(DateTime.ToLocalTime)
         || method.DeclaringType == typeof(TimeZoneInfo)) return null;

        // DateOnly.FromDateTime(x), TimeOnly.FromDateTime(x) and DateTime.SpecifyKind(x, kind) are parts of x, written the other
        // way round. Npgsql's translators of them know only its own mappings, as those of an instance member do (#949).
        return method is { IsStatic: true, Name: nameof(DateOnly.FromDateTime) or nameof(DateTime.SpecifyKind) } && arguments.Count > 0
                   ? Part(arguments[0], method, [.. arguments.Skip(1)], method.ReturnType, (value, given) => Provider(null, [value, .. given]))
                   : Part(instance, method, arguments, method.ReturnType, Provider);

        SqlExpression? Provider(SqlExpression? value, IReadOnlyList<SqlExpression> given)
            => services.GetRequiredService<IMethodCallTranslatorProvider>().Translate(Model(), value, method, given, logger);
    }

    private Microsoft.EntityFrameworkCore.Metadata.IModel Model() => services.GetRequiredService<SqlExpressionFactoryDependencies>().Model;

    /// <summary>
    /// The readings of values a provider has not finished: what NodaTime's <c>InZone(zone)</c> gives is a node that can be
    /// neither visited nor written, until a member of it is read. The query gets that node as it is, as it would without this
    /// package, and the member finds the reading here.
    /// </summary>
    private static readonly ConditionalWeakTable<SqlExpression, StoredInfinityPart.Reading> Unfinished = [];

    /// <summary>
    /// The part of <paramref name="instance"/> the provider gives through <paramref name="translate"/>, at a finite value and at
    /// each extreme. <paramref name="ofTheLibrary"/> is what its answer becomes where the value is this library's
    /// (<see cref="WholeSeconds"/>); without one it is the answer itself.
    /// </summary>
    private SqlExpression? Part(
        SqlExpression? instance, MemberInfo member, IReadOnlyList<SqlExpression> arguments, Type returnType, Func<SqlExpression, IReadOnlyList<SqlExpression>, SqlExpression?> translate,
        Func<SqlExpression, SqlExpression>? ofTheLibrary = null)
    {
        if (_asking || instance is null
         || (StoredInfinityPart.Unpack(instance) ?? (Unfinished.TryGetValue(instance, out var pending) ? pending : Begin(instance))) is not { } reading
            // The difference of two timestamps is an interval, which Npgsql gives its left side's type: TotalDays is no part of a date.
         || StoredInfinityPart.As(reading, member is MethodInfo { IsStatic: true } from ? from.GetParameters()[0].ParameterType : member.DeclaringType) is not { } read) return null;
        var viewed = !ReferenceEquals(read, reading);
        reading = read;

        // The provider's answer as it is: of a value that may turn out to be a plain column, which is Npgsql's to read. A part too
        // large to write with its arms is this reading alone, so there a derived table's column keeps Npgsql's Second.
        SqlExpression? AskPlain(SqlExpression value, IReadOnlyList<SqlExpression>? given = null)
        {
            _asking = true;
            try { return translate(value, given ?? arguments); }
            finally { _asking = false; }
        }

        SqlExpression? Ask(SqlExpression value, IReadOnlyList<SqlExpression>? given = null)
            => AskPlain(value, given) is { } answer ? ofTheLibrary is null ? answer : ofTheLibrary(answer) : null;

        // A value on the way is held in the domain, so the next step goes on from its edge.
        SqlExpression Held(SqlExpression value) => reading.Arms.Steps == 0 ? value : _part.Within(value, reading.Arms.Type);

        // Where the step is by a part of the value itself, that part is read in the same arm: x.AddDays(1 - x.Day).
        IReadOnlyList<SqlExpression> In(Func<StoredInfinityPart.Reading, SqlExpression?> arm) => _part.InArm(arguments, reading.Value, arm);

        // A string, or another class, has no arms: it is Npgsql's reading of the value as it is stored.
        if (!returnType.IsValueType)
            return reading.Arms.Library ? Ask(reading.Arms.Steps == 0 ? reading.Finite : instance) : null;

        var asked = reading.Arms.TooLarge ? reading.Plain : Held(reading.Finite);
        if (Ask(asked, reading.Arms.TooLarge ? null : In(part => part.Finite)) is not { } finite) return null;

        // The same value under another .NET type, as Instant.InUtc() gives: it stays the node it was. Any other member Npgsql
        // answers with the value itself, DateTimeOffset.UtcDateTime, is packed like every part, so it is read with the provider's
        // mapping and not the library's.
        if (viewed && ReferenceEquals(finite, asked)) return Ask(instance);

        var plain = reading.Arms.Library ? Ask(reading.Plain) : AskPlain(reading.Plain);
        if (plain is null) return null;

        var atMax = reading.AtMax is { } max ? Ask(Held(max), In(part => _part.Arm(part, isMax: true))) : null;
        var atMin = reading.AtMin is { } min ? Ask(Held(min), In(part => _part.Arm(part, isMax: false))) : null;

        var constants = arguments.Select(a => (a as SqlConstantExpression)?.Value).ToArray();
        var constant  = reading.Arms.Constant && arguments.All(a => a is SqlConstantExpression);
        object? Next(object? answer) => constant && answer is not null ? StoredInfinityPart.Step(answer, member, constants) : null;

        var result = new StoredInfinityPart.Reading(
            reading.Value, plain, finite, atMax, atMin,
            new StoredInfinityPart.Arms(reading.Arms.Library, constant, Next(reading.Arms.Max), Next(reading.Arms.Min), reading.Arms.Steps + 1,
                returnType, Temporal: StoredInfinity.For(returnType) is not null && finite.Type == returnType, reading.Arms.TooLarge),
            [.. reading.Arguments, .. arguments.Where(a => a is not SqlConstantExpression)]);

        if (!StoredInfinityPart.IsFinished(finite))
        {
            if (Ask(instance) is not { } unfinished) return null;
            Unfinished.AddOrUpdate(unfinished, result);
            return unfinished;
        }

        var mapping = finite.TypeMapping ?? plain.TypeMapping
                   ?? (StoredInfinity.For(returnType) is { } extremes ? typeMappingSource.FindMapping(returnType, extremes.StoreType) : typeMappingSource.FindMapping(finite.Type));

        if (mapping is null) return reading.Arms.Library ? finite : null;

        // Npgsql finds the mapping of AT TIME ZONE by its store type alone, which the NodaTime plugin answers with its own: the
        // DateTime of SpecifyKind(x, Utc) carries an Instant's, which cannot read it. The mapping reads and binds as the part's
        // type's in that store type does (review of PR #1102). It is not that mapping itself: Npgsql refuses a comparison of its
        // own timestamptz mapping with its timestamp one, and the plugin's, which a plain column carries here, it compares.
        if (mapping.ClrType != StoredInfinityPart.Underlying(returnType) && finite.Type == returnType
         && typeMappingSource.FindMapping(StoredInfinityPart.Underlying(returnType), mapping.StoreType) is { } own)
            mapping = new SessionZoneTimestampMapping(own);

        // The bound itself under another .NET type, DateTimeOffset.UtcDateTime: typed as 10.7.0 typed it toward a timestamp
        // column, and bound as Npgsql binds the type (#1081).
        if (!viewed && ReferenceEquals(finite, asked) && finite.Type != StoredInfinityPart.Underlying(returnType)
         && typeMappingSource.FindMapping(StoredInfinityPart.Underlying(returnType), mapping.StoreType) is { } provider)
            mapping = new SessionZoneTimestampMapping(provider);

        // Npgsql's cast back to date is kept, which EF Core would drop as one between equal types.
        SqlExpression? Mapped(SqlExpression? value) => value is null ? null : _part.Typed(sqlExpressionFactory.ApplyTypeMapping(value, mapping));

        return _part.Pack(
            result with
            {
                // A value that may be a plain column keeps Npgsql's text for it, which EF Core writes without the cast (main's #940 control).
                Plain = reading.Arms.Library ? Mapped(plain)! : sqlExpressionFactory.ApplyTypeMapping(plain, mapping), Finite = Mapped(finite)!, AtMax = Mapped(atMax), AtMin = Mapped(atMin),
                Arguments = [.. result.Arguments.Select(a => sqlExpressionFactory.ApplyDefaultTypeMapping(a))]
            },
            Kept(reading, returnType, mapping));
    }

    /// <summary>
    /// The mapping a part is packed with: the value's own where the part is a value of the same type, as a step of a bound
    /// is (#1091). Npgsql refuses its own <c>timestamp</c> mapping beside a <c>timestamptz</c> in every binary expression
    /// (<c>NotSupportedException</c>), but not the library's, so a step typed as Npgsql gives it,
    /// <c>r.Wall.LowerBound()!.Value.AddDays(1) == r.CreatedAt</c>, was refused where the bound itself is compared, and where
    /// 10.7.0 answered. <see cref="TimestampAtUtc"/> then brings the pair to one type in UTC. Only the two timestamp types
    /// are refused so; every other part keeps the provider's mapping.
    /// </summary>
    private static RelationalTypeMapping Kept(StoredInfinityPart.Reading reading, Type returnType, RelationalTypeMapping mapping)
        => reading.Arms.Library && reading.Value.TypeMapping is { } own && ConvertedElement.IsOwn(own)
        && StoredInfinityPart.Underlying(reading.Value.Type) == returnType && own.ClrType == mapping.ClrType
        && string.Equals(own.StoreType, mapping.StoreType, StringComparison.OrdinalIgnoreCase)
        && own.StoreType.StartsWith("timestamp", StringComparison.OrdinalIgnoreCase)
               ? own
               : mapping;

    /// <summary>The start of a chain: <paramref name="instance"/> as a temporal value of this library, or one that may be; <see langword="null"/> for any other.</summary>
    private StoredInfinityPart.Reading? Begin(SqlExpression instance)
    {
        var type = StoredInfinityPart.Underlying(instance.Type);
        if ((StoredInfinity.For(type, instance.TypeMapping?.StoreType) ?? StoredInfinity.For(type)) is not { } extremes) return null;

        var origin = TemporalOrigin.Of(instance);
        if (origin == Origin.Plain) return null;

        if (instance.TypeMapping is null) instance = sqlExpressionFactory.ApplyTypeMapping(instance, typeMappingSource.FindMapping(extremes.ClrType, extremes.StoreType));

        var read = _part.ForTheProvider(instance);
        return new StoredInfinityPart.Reading(
            instance, read, read,
            extremes.Infinity ? _part.StandIn(instance, isMax: true) : null, extremes.Infinity ? _part.StandIn(instance, isMax: false) : null,
            new StoredInfinityPart.Arms(origin == Origin.Library, Constant: true, extremes.Infinity ? extremes.Max.Value : null, extremes.Infinity ? extremes.Min.Value : null, Steps: 0, StoredInfinityPart.Underlying(instance.Type), Temporal: true), []);
    }
}
