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
/// Translates a part of a temporal value read out of a range or range set: a property or an instance method of
/// it, or a chain of them, <c>Month</c>, <c>Date.Year</c>, <c>InUtc().Day</c>, <c>AddDays(n)</c> (#1054).
/// </summary>
/// <remarks>
/// <para>
/// It sees the value as SQL, where <see cref="TemporalOrigin"/> tells whether it is this library's, however the query
/// carried it (#1056), and answers <see langword="null"/> for any other: a plain column's part is translated as if this
/// package were not there. The query itself is not changed, so a part nobody translates runs in memory as it is written.
/// </para>
/// <para>
/// How a part is computed is the provider's to say. It is asked for the part of the value, once as a finite one and once at
/// each stand-in, through <see cref="IMemberTranslatorProvider"/> and <see cref="IMethodCallTranslatorProvider"/>, where this
/// translator steps aside. A chain is translated one member at a time, so what one step learned is kept in its result
/// (<see cref="StoredInfinityPart.Pack"/>), and the next one goes on from there.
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
        public IEnumerable<IMethodCallTranslator> Translators { get; } = [new StoredInfinityPartTranslator(services, sql, mappings), new DatePartInMemory.Translator(services)];
    }

    /// <summary>Npgsql alone is being asked, by <see cref="IsNpgsqls"/>: neither plugin's translator is.</summary>
    [ThreadStatic] private static bool _npgsqlOnly;

    /// <summary>
    /// Whether Npgsql translates <paramref name="member"/> of <paramref name="value"/> as it stands, a bound's mapping included. Where it does
    /// not, EF Core computed the member in memory before this translator was there (#1055).
    /// </summary>
    internal static bool IsNpgsqls(IServiceProvider services, SqlExpression value, MemberInfo member, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        try { return Alone(services, value, member, arguments, logger) is not null; }
        catch (Exception exception) when (IsOfTheMapping(exception)) { return true; }
    }

    /// <summary>Whether Npgsql failed on a bound's mapping, and the query with it.</summary>
    private static bool IsOfTheMapping(Exception exception) => exception is InvalidCastException or InvalidOperationException or System.Diagnostics.UnreachableException;

    private static SqlExpression? Alone(IServiceProvider services, SqlExpression value, MemberInfo member, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        // A part before this one is asked of as Npgsql typed it.
        if (value is SqlFunctionExpression { Arguments: { } parts, ArgumentsPropagateNullability: { } propagate, TypeMapping: SessionZoneTimestampMapping { Provider: var provider } } part)
            value = new SqlFunctionExpression(part.Name, parts, part.IsNullable, propagate, part.Type, provider);

        if (value is ColumnExpression { TypeMapping: SessionZoneTimestampMapping { Provider: var typed } } column) value = column.ApplyTypeMapping(typed);

        _npgsqlOnly = true;
        try { return Translated(services, value, member, arguments, logger); }
        finally { _npgsqlOnly = false; }
    }

    /// <summary><paramref name="member"/> of <paramref name="value"/> in SQL; Npgsql's own where <paramref name="asNpgsql"/> and it has one.</summary>
    internal static SqlExpression? Translated(
        IServiceProvider services, SqlExpression value, MemberInfo member, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger, bool asNpgsql)
    {
        try { if (asNpgsql && Alone(services, value, member, arguments, logger) is { } own) return own; }
        catch (Exception exception) when (IsOfTheMapping(exception)) { }

        return Translated(services, value, member, arguments, logger);
    }

    private static SqlExpression? Translated(IServiceProvider services, SqlExpression value, MemberInfo member, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
        => member switch
        {
            PropertyInfo property => services.GetRequiredService<IMemberTranslatorProvider>().Translate(value, property, property.PropertyType, logger),
            MethodInfo method     => services.GetRequiredService<IMethodCallTranslatorProvider>().Translate(Model(services), value, method, arguments, logger),
            _                     => null
        };

    /// <inheritdoc />
    public SqlExpression? Translate(SqlExpression? instance, MemberInfo member, Type returnType, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
        => _npgsqlOnly ? null
         // Under the legacy timestamp behaviour the DateTime such an offset is made of is on the process's clock. The conversion alone is given, as in 10.8.0: what reads it
         // says which kind of timestamp it is cast to (#1055).
         : TimestampAtUtc.Legacy && member.Name == nameof(DateTimeOffset.UtcDateTime) && instance is { TypeMapping: null } && StoredInfinityPart.IsAConvertedDateTime(instance) ? instance
         // DateTimeOffset.LocalDateTime is a change of time zone, as ToLocalTime() is: an arm would be built in the process's zone (review of PR #1102).
         : member is PropertyInfo { Name: nameof(DateTimeOffset.LocalDateTime) } local && local.DeclaringType == typeof(DateTimeOffset)
               ? Local(() => services.GetRequiredService<IMemberTranslatorProvider>().Translate(instance, member, returnType, logger))
         // PostgreSQL has no days of a time, which x.TimeOfDay.Days asks for: an interval of it has none (#1055).
         : member.Name == nameof(TimeSpan.Days) && member.DeclaringType == typeof(TimeSpan) && instance?.TypeMapping?.StoreType.StartsWith("time", StringComparison.Ordinal) == true
        && !_asking && TemporalOrigin.Of(instance) != Origin.Plain
               ? services.GetRequiredService<IMemberTranslatorProvider>().Translate(
                   sqlExpressionFactory.Convert(instance, typeof(TimeSpan), typeMappingSource.FindMapping(typeof(TimeSpan), "interval")), member, returnType, logger)
         : Part(instance, member, [], returnType, (value, _) => services.GetRequiredService<IMemberTranslatorProvider>().Translate(value, member, returnType, logger));

    /// <inheritdoc />
    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        if (_npgsqlOnly) return null;

        // A comparison is not a part: its other operand may be an infinity too, which a finite stand-in is not. Nor is a change
        // of time zone: memory's answer at an extreme is in the process's zone, the server's for every other row in the session's,
        // so an arm would order and compare the extremes apart from the rest (#1081). It is Npgsql's, as in 10.7.0.
        if (method.Name is nameof(DateTime.ToLocalTime) or nameof(DateTime.ToUniversalTime) && method.DeclaringType == typeof(DateTime) || method.DeclaringType == typeof(TimeZoneInfo)) return Local(() => Provider(instance, arguments));
        if (method.Name is nameof(Equals) or "CompareTo" or nameof(DateTime.ToUniversalTime) or nameof(DateTime.ToLocalTime)) return null;

        // DateOnly.FromDateTime(x), TimeOnly.FromDateTime(x) and DateTime.SpecifyKind(x, kind) are parts of x, written the other
        // way round. Npgsql's translators of them know only its own mappings, as those of an instance member do (#949).
        return method is { IsStatic: true, Name: nameof(DateOnly.FromDateTime) or nameof(DateTime.SpecifyKind) } && arguments.Count > 0
                   ? Part(arguments[0], method, [.. arguments.Skip(1)], method.ReturnType, (value, given) => Provider(null, [value, .. given]))
                   : Part(instance, method, arguments, method.ReturnType, Provider);

        SqlExpression? Provider(SqlExpression? value, IReadOnlyList<SqlExpression> given)
            => services.GetRequiredService<IMethodCallTranslatorProvider>().Translate(Model(services), value, method, given, logger);
    }

    /// <summary>Npgsql's own answer, a cast in the session's time zone, marked as one the query asked for (<see cref="TimestampAtUtc.SessionClock"/>).</summary>
    private SqlExpression? Local(Func<SqlExpression?> translate)
    {
        if (_asking) return null;
        _asking = true;
        try { return TimestampAtUtc.SessionClock.On(translate()); }
        finally { _asking = false; }
    }

    private static Microsoft.EntityFrameworkCore.Metadata.IModel Model(IServiceProvider services) => services.GetRequiredService<SqlExpressionFactoryDependencies>().Model;

    /// <summary>
    /// The readings of values a provider has not finished: what NodaTime's <c>InZone(zone)</c> gives is a node that can be
    /// neither visited nor written, until a member of it is read. The query gets that node as it is, as it would without this
    /// package, and the member finds the reading here.
    /// </summary>
    private static readonly ConditionalWeakTable<SqlExpression, StoredInfinityPart.Reading> Unfinished = [];

    private SqlExpression? Part(
        SqlExpression? instance, MemberInfo member, IReadOnlyList<SqlExpression> arguments, Type returnType, Func<SqlExpression, IReadOnlyList<SqlExpression>, SqlExpression?> translate)
    {
        if (_asking || instance is null
         || (StoredInfinityPart.Unpack(instance) ?? (Unfinished.TryGetValue(instance, out var pending) ? pending : Begin(instance))) is not { } reading
            // The difference of two timestamps is an interval, which Npgsql gives its left side's type: TotalDays is no part of a date.
         || StoredInfinityPart.As(reading, member is MethodInfo { IsStatic: true } from ? from.GetParameters()[0].ParameterType : member.DeclaringType) is not { } read) return null;
        // Under the legacy timestamp behaviour the clock time of a timestamp(3) with time zone, which Npgsql declares as a moment, and a step of it are Npgsql's own, as in
        // 10.8.0: with the arms of a moment the part was one, in the session's time zone (#1055).
        if (TimestampAtUtc.Legacy && TimestampAtUtc.IsAClockTimeDeclaredAsAMoment(reading.Value)) return null;
        // So is a member of x.V of a derived table that EF Core converts to a DateTime: what it is compared with says which kind of timestamp it is cast to.
        if (TimestampAtUtc.Legacy && member.DeclaringType == typeof(DateTime) && instance is SqlUnaryExpression { OperatorType: ExpressionType.Convert, TypeMapping: null }) return null;
        // So is every member of the UtcDateTime of a converted DateTime, and of a step of it: what reads one says which kind of timestamp it is cast to.
        if (TimestampAtUtc.Legacy && member.DeclaringType == typeof(DateTime) && IsOfAConvertedDateTime(instance)) return null;
        var viewed = !ReferenceEquals(read, reading);
        reading = read;

        RelationalTypeMapping? declared = null;

        SqlExpression? Ask(SqlExpression value, IReadOnlyList<SqlExpression>? given = null)
        {
            _asking = true;
            try
            {
                var answer = translate(AsAsked(value), given ?? arguments);
                var typed  = TimestampAtUtc.AsHeld(answer, typeMappingSource);
                if (!ReferenceEquals(answer, typed)) declared = answer!.TypeMapping;
                return typed;
            }
            finally { _asking = false; }
        }

        // Npgsql types a step as what it steps from. A month after ((DateTimeOffset)x).UtcDateTime is counted in UTC, and one after the offset itself on its
        // own clock, which the type then says (StepInUtc).
        SqlExpression AsAsked(SqlExpression value)
            => member.Name is nameof(DateTime.AddMonths) or nameof(DateTime.AddYears) && member.DeclaringType == typeof(DateTime) && value is SqlUnaryExpression cast && StoredInfinityPart.IsAConvertedDateTime(cast)
                   ? new SqlUnaryExpression(cast.OperatorType, cast.Operand, typeof(DateTime), cast.TypeMapping)
                   : value;

        // A value on the way is held in the domain, so the next step goes on from its edge.
        SqlExpression Held(SqlExpression value) => reading.Arms.Steps == 0 ? value : _part.Within(value, reading.Arms.Type);

        // Where the step is by a part of the value itself, that part is read in the same arm: x.AddDays(1 - x.Day).
        IReadOnlyList<SqlExpression> In(Func<StoredInfinityPart.Reading, SqlExpression?> arm) => _part.InArm(arguments, reading.Value, arm);

        // A string, or another class, has no arms: it is Npgsql's reading of the value as it is stored.
        if (!returnType.IsValueType)
            return reading.Arms.Library ? Ask(reading.Arms.Steps == 0 ? reading.Finite : instance) : null;

        // SpecifyKind of a timestamp(3) with time zone is a clock time that Npgsql declares as a moment (AsHeld). Under the legacy timestamp
        // behaviour its numbers are a moment's, as in 10.8.0: Npgsql reads them on the process's clock (#1055).
        SqlExpression Declared(SqlExpression value) => TimestampAtUtc.Legacy && returnType != typeof(DateTime) && instance.TypeMapping is SessionZoneTimestampMapping { Provider: var moment } ? _part.DeclaredAs(moment, value) : value;

        var asked = Declared(reading.Arms.TooLarge ? reading.Plain : Held(reading.Finite));
        if (Ask(asked, reading.Arms.TooLarge ? null : In(part => part.Finite)) is not { } finite) return null;
        if (TimestampAtUtc.Legacy && member.Name == nameof(DateTimeOffset.DateTime) && reading.Arms.Library && TimestampAtUtc.IsAClockTimeDeclaredAsAMoment(finite, asGiven: true)) return null;

        // The same value under another .NET type, as Instant.InUtc() gives: it stays the node it was. Any other member Npgsql
        // answers with the value itself, DateTimeOffset.UtcDateTime, is packed like every part, so it is read with the provider's
        // mapping and not the library's.
        if (viewed && ReferenceEquals(finite, asked)) return Ask(instance);

        // Npgsql gives a moment itself for SpecifyKind(x, Utc). One that may be a plain value stays it, and an ExecuteUpdate copies a
        // property of a JSON document as it stands there (#1055).
        if ((!reading.Arms.Library || TimestampAtUtc.Legacy) && reading.Arms.Steps == 0 && ReferenceEquals(finite, asked) && member.Name == nameof(DateTime.SpecifyKind)) return instance;

        var plain = Ask(Declared(reading.Plain));
        if (plain is null) return null;

        var atMax = reading.AtMax is { } max ? Ask(Declared(Held(max)), In(part => _part.Arm(part, isMax: true))) : null;
        var atMin = reading.AtMin is { } min ? Ask(Declared(Held(min)), In(part => _part.Arm(part, isMax: false))) : null;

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

        // Under the legacy timestamp behaviour Npgsql gives a date the type of a DateTime there, a timestamp, where nothing types what it is asked
        // of: a DateTime converted to a DateTimeOffset. What is compared with it, or with a step of it, is sent as one, a day of the session's clock (#1055).
        if (TimestampAtUtc.Legacy && StoredInfinityPart.Underlying(returnType) == typeof(DateTime) && StoredInfinityPart.IsAConvertedDateTime(reading.Value)
         && (member.Name == nameof(DateTime.Date) || instance.TypeMapping is SessionZoneTimestampMapping { StoreType: "timestamp without time zone" })
         && typeMappingSource.FindMapping(StoredInfinityPart.Underlying(returnType), "timestamp without time zone") is { } ofADateTime)
            declared = ofADateTime;

        // (DateTimeOffset)(bound ?? x.UtcDateTime) is mapped as the bound, a timestamp, and its last and first value are moments: .DateTime
        // of one is the other kind than of the other (#1055).
        SqlExpression? AsFinite(SqlExpression? arm) => arm is null ? null : TimestampAtUtc.AsKindOf(mapping, arm, sqlExpressionFactory);

        SqlExpression? Mapped(SqlExpression? value) => value is null ? null : sqlExpressionFactory.ApplyTypeMapping(value, mapping);

        return _part.Pack(
            result with
            {
                Plain = Mapped(plain)!, Finite = Mapped(finite)!, AtMax = Mapped(AsFinite(atMax)), AtMin = Mapped(AsFinite(atMin)),
                Arguments = [.. result.Arguments.Select(a => sqlExpressionFactory.ApplyDefaultTypeMapping(a))]
            },
            // Of a timestamp(3) with time zone Npgsql declares the clock time as a moment, and compares it with one and writes it into its column.
            // It still does: what is around the part sees that type, and TimestampAtUtc what the part holds (#1055).
            declared is null ? Kept(instance, reading, returnType, mapping) : new SessionZoneTimestampMapping(typeMappingSource.FindMapping(StoredInfinityPart.Underlying(returnType), declared.StoreType) ?? declared, ofAClockTime: true));
    }

    private static bool IsOfAConvertedDateTime(SqlExpression value)
    {
        while (value is SqlBinaryExpression { OperatorType: System.Linq.Expressions.ExpressionType.Add or System.Linq.Expressions.ExpressionType.Subtract, Left: var from }) value = from;
        return StoredInfinityPart.IsAConvertedDateTime(value);
    }

    /// <summary>
    /// The mapping a part is packed with: the value's own where the part is a value of the same type, as a step of a bound
    /// is (#1091). Npgsql refuses its own <c>timestamp</c> mapping beside a <c>timestamptz</c> in every binary expression
    /// (<c>NotSupportedException</c>), but not the library's, so a step typed as Npgsql gives it,
    /// <c>r.Wall.LowerBound()!.Value.AddDays(1) == r.CreatedAt</c>, was refused where the bound itself is compared, and where
    /// 10.7.0 answered. <see cref="TimestampAtUtc"/> then brings the pair to one type in UTC. Only the two timestamp types
    /// are refused so; every other part keeps the provider's mapping.
    /// </summary>
    private RelationalTypeMapping Kept(SqlExpression instance, StoredInfinityPart.Reading reading, Type returnType, RelationalTypeMapping mapping)
        => reading.Arms.Library && reading.Value.TypeMapping is { } own && ConvertedElement.IsOwn(own)
        && (StoredInfinityPart.Underlying(reading.Value.Type) == returnType || returnType == typeof(DateTime) && own.ClrType == returnType && StoredInfinityPart.Underlying(reading.Value.Type) == typeof(DateTimeOffset)) && own.ClrType == mapping.ClrType
        && string.Equals(own.StoreType, mapping.StoreType, StringComparison.OrdinalIgnoreCase)
        && own.StoreType.StartsWith("timestamp", StringComparison.OrdinalIgnoreCase)
               ? own
             // A step of a value of both kinds, or of UtcDateTime, is beside either kind too: Npgsql would refuse it where it answered for the value (#1055).
             : !TimestampAtUtc.Legacy && mapping is not SessionZoneTimestampMapping && (mapping.Converter is null || mapping.ClrType == typeof(DateTime) && mapping.Converter.ProviderClrType == typeof(DateTime)) && mapping.StoreType.StartsWith("timestamp", StringComparison.OrdinalIgnoreCase)
            && (instance.TypeMapping is SessionZoneTimestampMapping || IsReadAsTheMoment(reading.Value) || TimestampAtUtc.ReadsBothKinds(reading.Value)
             || StoredInfinityPart.IsAConvertedDateTime(reading.Value)
             // One picked from a bound and a column with a converter has that column's mapping.
             || mapping.Converter is not null && reading.Arms.Library)
               ? new SessionZoneTimestampMapping(mapping.Converter is not null ? mapping : typeMappingSource.FindMapping(StoredInfinityPart.Underlying(returnType), mapping.StoreType) ?? mapping)
               : mapping;

    /// <summary>
    /// Whether <paramref name="value"/> is a <c>DateTime</c> EF Core reads of a <see cref="DateTimeOffset"/>: <c>x.V</c>, the <c>UtcDateTime</c> of a bound in a derived table,
    /// which Npgsql types as the moment (#1055).
    /// </summary>
    internal static bool IsReadAsTheMoment(SqlExpression value)
        => value is SqlUnaryExpression { OperatorType: System.Linq.Expressions.ExpressionType.Convert, Operand.Type: var from } && StoredInfinityPart.Underlying(value.Type) == typeof(DateTime) && StoredInfinityPart.Underlying(from) == typeof(DateTimeOffset);

    /// <summary>The start of a chain: <paramref name="instance"/> as a temporal value of this library, or one that may be; <see langword="null"/> for any other.</summary>
    private StoredInfinityPart.Reading? Begin(SqlExpression instance)
    {
        var type = StoredInfinityPart.Underlying(instance.Type);
        // x.V.ToString(), V a DateTime of a derived table: EF Core reads the column through a conversion with no type, and gives it the provider's for a DateTime later. Typed as a bound
        // is, its text had no offset beside a timestamptz column's (#1055).
        var stored = instance.TypeMapping?.StoreType
                  ?? (!TimestampAtUtc.Legacy && type == typeof(DateTime) && instance is SqlUnaryExpression { OperatorType: System.Linq.Expressions.ExpressionType.Convert } ? typeMappingSource.FindMapping(typeof(DateTime))?.StoreType : null);
        if ((StoredInfinity.For(type, stored) ?? StoredInfinity.For(type)) is not { } extremes) return null;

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
