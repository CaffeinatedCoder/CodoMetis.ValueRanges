using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// A part of a temporal value a query reads out of a type of this library, <c>r.Stay.UpperBound()!.Value.Month</c>, on its
/// way from <see cref="StoredInfinityPartTranslator"/> to the finished statement, which makes it answer as memory does at
/// the extremes Npgsql stores as <c>-infinity</c> / <c>infinity</c> (#1054, #940 on <c>main</c>) and away from them.
/// </summary>
/// <remarks>
/// <para>
/// <b>At a stored infinity.</b> While its infinity conversions are on, Npgsql writes <see cref="DateOnly.MaxValue"/> and
/// the other temporal extremes (<see cref="StoredInfinity"/>) as <c>infinity</c>, and the server reads nothing from it:
/// its month, day and weekday are NULL, its year is <c>Infinity</c>, which fails a cast to <c>integer</c> (<c>22003</c>),
/// <c>DayNumber</c> fails (<c>22008</c>), and <c>infinity - 1 day</c> is <c>infinity</c>. Yet the stored infinity stands
/// for a known value, whose parts memory answers: 9999-12-31 is in December. So a part becomes
/// <c>CASE WHEN isfinite(value) THEN part(value) WHEN value = 'infinity' THEN atMax WHEN value = '-infinity' THEN atMin END</c>,
/// whose first arm is the SQL the part had before, and which is NULL for a NULL value. An arm is memory's answer at that
/// extreme as a constant, at the store's resolution, where every argument of the part is a constant; otherwise the part of
/// the finite value the infinity stands for, which the server computes (<c>DATE '9999-12-31' + @n</c>). No <c>CASE</c> is
/// written where the infinities already read as memory's answers (<c>DateTimeOffset.MaxValue.DateTime</c>), and no arm where
/// the store type does not reach the value (NodaTime's first values): its part is then the <c>ELSE</c>.
/// </para>
/// <para>
/// <b>A step past the domain.</b> Where memory throws because a step leaves the type's domain
/// (<c>DateOnly.MaxValue.AddDays(1)</c>), the documented answer is the extreme, from which a later step goes on: the
/// constant arm computes it so (<see cref="Step"/>), and in SQL each temporal value a chain computes on the way is held
/// within the stand-ins (<see cref="Within"/>), with the conversions on and off alike.
/// </para>
/// <para>
/// <b>Landing on an extreme.</b> A part that computes a temporal value from a finite one can land on an extreme:
/// <c>0001-01-02.AddDays(-1)</c> is the finite <c>0001-01-01</c> on the server, which compares unequal to
/// <see cref="DateOnly.MinValue"/>, sent as <c>-infinity</c>. Its result is read through <see cref="AsStored"/>, which
/// makes a finite value at or past an extreme the infinity that extreme is stored as: past its stand-in always, on it
/// where the stand-in is the extreme exactly (9999-12-31) or the value was computed from that extreme, so that
/// <c>DateTime.MaxValue.AddHours(@n)</c> with <c>n = 0</c> is the extreme again, while a row's own
/// <c>9999-12-31 23:59:59.999999</c> stays a finite value.
/// </para>
/// <para>
/// <b>The bound's mapping.</b> A bound of a range with temporal elements, of its range set, and <c>Clamp</c>
/// carry the library's element mapping, so an operand compared with them binds as the library stores it. Npgsql's part
/// translators know only its own temporal mappings, and failed on it (<c>UnreachableException</c>,
/// <c>InvalidCastException</c>) at every value (#949). They are handed <see cref="ProviderPlaceholder"/> over the value, typed
/// with the provider's mapping.
/// </para>
/// <para>
/// <b>Why placeholders.</b> EF Core moves a query into a subquery after its parts are translated, and finds the values
/// the subquery projects by comparing expressions. So the value stays in the tree as the node it was translated to, and what
/// this class writes around it is built in the finished statement (<see cref="TemporalOrigin.Resolve"/>). Retyped during
/// translation it was no longer found, and <c>Distinct()</c> over a bound gained the range's column and its duplicates.
/// </para>
/// <para>
/// With <c>Npgsql.DisableDateTimeInfinityConversions</c> set no extreme is an infinity: no arm is written, and no result is
/// read as one.
/// </para>
/// </remarks>
internal sealed class StoredInfinityPart(ISqlExpressionFactory sqlExpressionFactory, IRelationalTypeMappingSource typeMappingSource)
{
    /// <summary>A value typed with the provider's mapping, until <see cref="TemporalOrigin.Resolve"/> writes it.</summary>
    public const string ProviderPlaceholder = "valueranges_provider_value_without_sql_guard";

    /// <summary>
    /// What a part is made of: the value it is read from, the part as Npgsql writes it of a plain value
    /// (<paramref name="Plain"/>), the part of a finite value held in the domain at each step, the part at each extreme, as SQL
    /// and as memory's own answer, and the arguments of its steps.
    /// </summary>
    public sealed record Reading(
        SqlExpression Value, SqlExpression Plain, SqlExpression Finite, SqlExpression? AtMax, SqlExpression? AtMin, Arms Arms, IReadOnlyList<SqlExpression> Arguments);

    /// <summary>
    /// What a reading holds that is no SQL. <paramref name="Max"/> and <paramref name="Min"/> are memory's answers so far, at
    /// full resolution, while <paramref name="Constant"/>: a later part goes on from them. <see langword="null"/> is none.
    /// <paramref name="Type"/> is what the part is in memory, which its SQL need not say: Npgsql types a <c>DayOfWeek</c> as
    /// the <see cref="int"/> it stores. <paramref name="Temporal"/> is whether the SQL is that type and has extremes of its own.
    /// <paramref name="TooLarge"/> is whether the part, and every later one of its chain, is left as Npgsql writes it (<see cref="LargestPart"/>).
    /// </summary>
    public sealed record Arms(bool Library, bool Constant, object? Max, object? Min, int Steps, Type Type, bool Temporal, bool TooLarge = false);

    // ---- in the tree ---------------------------------------------------------------------------------------------

    /// <summary>
    /// <paramref name="reading"/> as one expression EF Core can move, compare and test for NULL, of the type Npgsql gave the
    /// part: two join keys of different types are never equal to it. Where its SQL would be too large (<see cref="LargestPart"/>)
    /// it is the part as Npgsql writes it of a plain value, as 10.7.0 wrote every one: right at every value but an extreme.
    /// </summary>
    public SqlFunctionExpression Pack(Reading reading, RelationalTypeMapping mapping)
    {
        var arguments = Arguments(reading);
        if (!reading.Arms.TooLarge && Size.Of(arguments) > LargestPart)
        {
            var plain = (SqlExpression)new AsPlain().Visit(reading.Plain);
            arguments = Arguments(reading with { Plain = plain, Finite = plain, AtMax = null, AtMin = null, Arms = reading.Arms with { TooLarge = true } });
        }

        // This library's part is NULL where the value or an argument of a step is. Npgsql's, which a value that may be plain
        // can turn out to be, says for itself. EF Core asks a CASE, NodaTime's DayOfWeek, whether it is NULL, where it asks the
        // argument of a function, and neither over a column that is not nullable.
        var withItsValue = reading.Arms.Library || NullWithItsValue(reading.Plain, reading.Value);
        var isNullable   = withItsValue || reading.Value is not ColumnExpression { IsNullable: false } || reading.Arguments.Count > 0;
        return new SqlFunctionExpression(
            TemporalOrigin.Placeholder, arguments, isNullable, argumentsPropagateNullability: arguments.Select((_, i) => withItsValue && i is 0 or > 5).ToArray(),
            reading.Finite.Type, mapping);
    }

    private static List<SqlExpression> Arguments(Reading reading) =>
    [
        reading.Value, reading.Plain, reading.Finite,
        new SqlConstantExpression(reading.Arms with { }, typeof(Arms), ArmsMapping.Instance),
        reading.AtMax ?? None, reading.AtMin ?? None, .. reading.Arguments
    ];

    /// <summary>Whether EF Core takes <paramref name="part"/> for NULL only where <paramref name="value"/> or an argument of a step is.</summary>
    private static bool NullWithItsValue(SqlExpression part, SqlExpression value)
        => part.Equals(value) || part switch
        {
            ColumnExpression or SqlConstantExpression or SqlParameterExpression or SqlFragmentExpression => true,
            SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var operand }             => NullWithItsValue(operand, value),
            AtTimeZoneExpression { Operand: var operand }                                                 => NullWithItsValue(operand, value),
            SqlBinaryExpression { Left: var left, Right: var right }                                      => NullWithItsValue(left, value) && NullWithItsValue(right, value),
            SqlFunctionExpression { Arguments: { } arguments, ArgumentsPropagateNullability: { } propagates } function
                => !function.IsNullable || propagates.All(p => p) && arguments.All(a => NullWithItsValue(a, value)),
            // An operator of Npgsql's own over an argument alone, from 10.0.4 on the text of a step's interval (@n || ' hours'), is
            // NULL where its operands are. One that reads the value says more often NULL than it may be: one test for NULL more,
            // and no answer less.
            _ => new Operands(value).OnlyArguments(part)
        };

    /// <summary>Whether a node this library does not know reads no part of the value, and only operands that are NULL with an argument.</summary>
    private sealed class Operands(SqlExpression value) : ExpressionVisitor
    {
        private bool _known = true, _any;

        public bool OnlyArguments(SqlExpression node)
        {
            base.VisitExtension(node);
            return _known && _any;
        }

        public override Expression? Visit(Expression? node)
        {
            if (node is not SqlExpression operand) return node;
            _any = true;
            _known = _known && !operand.Equals(value) && NullWithItsValue(operand, value) && !new ValueSearch(value).Finds(operand);
            return node;
        }
    }

    /// <summary>Whether an expression reads the value.</summary>
    private sealed class ValueSearch(SqlExpression value) : ExpressionVisitor
    {
        private bool _found;

        public bool Finds(Expression expression)
        {
            Visit(expression);
            return _found;
        }

        public override Expression? Visit(Expression? node)
        {
            _found |= node is SqlExpression sql && sql.Equals(value);
            return _found ? node : base.Visit(node);
        }
    }

    /// <summary>
    /// The most nodes a part may have, each counted as often as the SQL writes it. A step computed from the value itself,
    /// <c>x.AddDays(1 - x.Day)</c>, reads it several times, and a step within a step all of that again. The last day of a
    /// calendar page, the largest part a query is likely to ask, stays below it, and so do three steps within one another.
    /// Above it the part is the SQL 10.7.0 wrote, right at every value but an extreme: refused, or written in full, a query
    /// that answered there would fail or take seconds.
    /// </summary>
    private const long LargestPart = 20_000;

    /// <summary>How large a tree is when it is written out: a node met again counts again, and is walked once.</summary>
    private sealed class Size : ExpressionVisitor
    {
        private readonly Dictionary<Expression, long> _known = new(ReferenceEqualityComparer.Instance);
        private long _sum;

        public static long Of(IEnumerable<SqlExpression> expressions)
        {
            var size = new Size();
            foreach (var expression in expressions) size.Visit(expression);
            return size._sum;
        }

        public override Expression? Visit(Expression? node)
        {
            if (node is null) return null;
            if (!_known.TryGetValue(node, out var own))
            {
                var before = _sum;
                _sum = 1;
                // A query that is still being translated is not walked, only what it projects.
                if (node is ScalarSubqueryExpression { Subquery.Projection: var projections })
                    foreach (var projection in projections) Visit(projection.Expression);
                else if (node is not TableExpressionBase)
                    try { base.Visit(node); }
                    // What InZone() gives until a member of it is read, a node of Npgsql's NodaTime plugin, takes no visitor.
                    catch (InvalidOperationException) { _sum = 1; }
                _known[node] = own = _sum;
                _sum = before;
            }

            _sum = Math.Min(_sum + own, long.MaxValue / 2);
            return node;
        }
    }

    /// <summary>Writes every part in a tree, and in the arguments of its steps, as Npgsql writes it of a plain value.</summary>
    private sealed class AsPlain : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            if (node is SqlExpression part && Unpack(part) is { } reading) return Visit(reading.Plain);
            // A query that is still being translated keeps its parts.
            if (node is ScalarSubqueryExpression or TableExpressionBase) return node;
            try { return base.VisitExtension(node); }
            catch (InvalidOperationException) { return node; } // as in Size
        }
    }

    /// <summary>
    /// <paramref name="arguments"/> of a step from <paramref name="value"/> with every part of that same value replaced by what
    /// <paramref name="arm"/> gives for it: the step stands in an arm of a <c>CASE</c> that has tested the value already. So a
    /// formula of many parts of one value is three times as large as Npgsql's, and not three times for each part within a part.
    /// </summary>
    public IReadOnlyList<SqlExpression> InArm(IReadOnlyList<SqlExpression> arguments, SqlExpression value, Func<Reading, SqlExpression?> arm)
        => arguments.Count == 0 ? arguments : [.. arguments.Select(argument => (SqlExpression)new Inliner(value, arm).Visit(argument))];

    /// <summary>The part at one extreme, as memory's constant or as the SQL of the stand-in; <see langword="null"/> where there is neither.</summary>
    public SqlExpression? Arm(Reading reading, bool isMax)
        => !reading.Arms.Constant ? isMax ? reading.AtMax : reading.AtMin
         : (isMax ? reading.Arms.Max : reading.Arms.Min) is { } answer && AtTheStoresResolution(answer) is { } stored
               ? Literal(InItsStoresKind(stored, reading.Finite.TypeMapping), reading.Arms.Type, reading.Finite.TypeMapping)
               : null;

    /// <summary>
    /// A constant of memory's answer, with a mapping of its own type in the store type of <paramref name="mapping"/>. Npgsql finds
    /// the mapping of <c>AT TIME ZONE</c> by its store type alone, which the NodaTime plugin answers with its own: the
    /// <see cref="DateTime"/> of <c>DateTimeOffset.DateTime</c> carries a <c>LocalDateTime</c>'s, which cannot write it.
    /// </summary>
    /// <summary>
    /// A <see cref="DateTime"/> answer of the kind its store type is written in: Npgsql writes a <c>timestamp</c> literal of no
    /// UTC value and a <c>timestamptz</c> one of nothing else, while memory's answer keeps the kind of its step
    /// (<c>ToDateTime(time, DateTimeKind.Utc)</c>). The store keeps no kind, so the value is the same (#1081).
    /// </summary>
    private static object InItsStoresKind(object answer, RelationalTypeMapping? mapping)
        => answer is DateTime time && StoredInfinity.WithoutPrecision(mapping?.StoreType) is { } storeType
               ? storeType is "timestamp with time zone" or "timestamptz"
                     ? time.Kind == DateTimeKind.Utc ? time : DateTime.SpecifyKind(time, DateTimeKind.Utc)
                     : time.Kind == DateTimeKind.Utc ? DateTime.SpecifyKind(time, DateTimeKind.Unspecified) : time
               : answer;

    private SqlExpression Literal(object answer, Type type, RelationalTypeMapping? mapping)
        // (DateTimeOffset)(bound ?? x.UtcDateTime) is mapped as the bound, a clock time, which writes no DateTimeOffset: the clock time in UTC is written (#1055).
        => answer is DateTimeOffset moment && mapping?.ClrType == typeof(DateTime) && typeMappingSource.FindMapping(typeof(DateTimeOffset), mapping.StoreType) is null
               ? sqlExpressionFactory.Constant(InItsStoresKind(moment.UtcDateTime, mapping), typeof(DateTime), mapping)
         : sqlExpressionFactory.Constant(answer, type,
            mapping is null || mapping.ClrType == answer.GetType() ? mapping : typeMappingSource.FindMapping(answer.GetType(), mapping.StoreType) ?? mapping);

    private sealed class Inliner(SqlExpression value, Func<Reading, SqlExpression?> arm) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            // A temporal part has extremes of its own, and one that may be NULL beside the value tests for that itself.
            if (node is SqlExpression part && Unpack(part) is { Arms: { TooLarge: false, Temporal: false } } reading)
                return reading.Value.Equals(value) && NullableArguments(reading).Count == 0 && arm(reading) is { } inArm ? inArm : node;
            if (node is ScalarSubqueryExpression or TableExpressionBase || !IsFinished(node)) return node;
            return base.VisitExtension(node);
        }
    }

    /// <summary>
    /// Whether <paramref name="expression"/> is SQL that can be visited and written. The NodaTime plugin hands on nodes that
    /// are neither (<c>InZone(zone)</c>), and recognizes them by their type, so nothing may be written around one.
    /// </summary>
    public static bool IsFinished(Expression expression)
    {
        try { new Walker().Visit(expression); return true; }
        // "VisitChildren must be overridden", or the plugin's own for a node that must not stay.
        catch (Exception exception) when (exception is InvalidOperationException or System.Diagnostics.UnreachableException) { return false; }
    }

    private sealed class Walker : ExpressionVisitor
    {
        // A query that is still being translated is not walked.
        protected override Expression VisitExtension(Expression node) => node is ScalarSubqueryExpression or TableExpressionBase ? node : base.VisitExtension(node);
    }

    private static readonly SqlConstantExpression None = new(null, typeof(Arms), ArmsMapping.Instance);

    /// <summary>The reading <paramref name="expression"/> was packed from; <see langword="null"/> for any other expression.</summary>
    public static Reading? Unpack(SqlExpression expression)
        => expression is SqlFunctionExpression { Name: TemporalOrigin.Placeholder, Arguments: [var value, var plain, var finite, SqlConstantExpression { Value: Arms arms }, var atMax, var atMin, ..] arguments }
               ? new Reading(value, plain, finite, Arm(atMax), Arm(atMin), arms, [.. arguments.Skip(6)])
               : null;

    private static SqlExpression? Arm(SqlExpression argument) => argument is SqlConstantExpression { TypeMapping: ArmsMapping } ? null : argument;

    /// <summary>Types the argument that is no SQL, and prints it where EF Core logs the tree.</summary>
    private sealed class ArmsMapping : RelationalTypeMapping
    {
        public static readonly ArmsMapping Instance = new(new RelationalTypeMappingParameters(new CoreTypeMappingParameters(typeof(Arms)), "text"));

        private ArmsMapping(RelationalTypeMappingParameters parameters) : base(parameters)
        {
        }

        protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new ArmsMapping(parameters);

        protected override string GenerateNonNullSqlLiteral(object value) => "'arms'";
    }

    // ---- in memory -----------------------------------------------------------------------------------------------

    /// <summary>The store's resolution for an answer, beyond the BCL's: the NodaTime satellite adds its types.</summary>
    private static readonly Dictionary<Type, Func<object, object?>> StoreValues = new()
    {
        [typeof(TimeSpan)]       = value => new TimeSpan(((TimeSpan)value).Ticks / 10 * 10),
        [typeof(TimeOnly)]       = value => StoreTemporal.Truncate((TimeOnly)value),
        [typeof(DateTime)]       = value => StoreTemporal.Truncate((DateTime)value),
        [typeof(DateTimeOffset)] = value => StoreTemporal.Truncate((DateTimeOffset)value),
    };

    private static readonly Lock StoreValuesLock = new();

    /// <summary>
    /// Registers the store's value for an answer of <typeparamref name="T"/>: at the store's resolution, or
    /// <see langword="null"/> where <paramref name="reaches"/> says the store type does not hold it and Npgsql does not write it
    /// as an infinity. Such an answer is no constant PostgreSQL can read (<c>'-9998-01-01T09:00:00'</c>).
    /// </summary>
    internal static void RegisterStoreValue<T>(Func<T, T> store, Func<T, bool>? reaches = null) where T : struct
    {
        lock (StoreValuesLock)
            StoreValues[typeof(T)] = value
                => reaches is null || reaches((T)value) || StoredInfinity.For(typeof(T)) is { Infinity: true } extremes && (value.Equals(extremes.Min.Value) || value.Equals(extremes.Max.Value))
                       ? store((T)value)
                       : null;
    }

    private static readonly Dictionary<(Type, Type), Func<object, object>> Views = [];

    /// <summary>Registers that a value of <typeparamref name="T"/> is in SQL what its <typeparamref name="TView"/> is, as an <c>Instant</c> is its <c>ZonedDateTime</c> in UTC.</summary>
    internal static void RegisterView<T, TView>(Func<T, TView> view) where T : struct where TView : struct
    {
        lock (StoreValuesLock)
        {
            Views[(typeof(T), typeof(TView))] = value => view((T)value);
            // The view of an extreme Npgsql stores as an infinity is stored as that infinity too: Instant.MaxValue.InUtc() (#1081).
            if (StoredInfinity.For(typeof(T)) is { Infinity: true } extremes)
                ViewExtremes[typeof(TView)] = (view((T)extremes.Min.Value), view((T)extremes.Max.Value));
        }
    }

    private static readonly Dictionary<Type, (object Min, object Max)> ViewExtremes = [];

    /// <summary><paramref name="reading"/> as a value of <paramref name="type"/>, whose member is read; <see langword="null"/> where it is none.</summary>
    public static Reading? As(Reading reading, Type? type)
    {
        if (type?.IsAssignableFrom(reading.Arms.Type) == true) return reading;

        // A member of DateTime read from a DateTimeOffset's SQL is one of its UtcDateTime, for which Npgsql gives the value itself: EF
        // Core reads UtcDateTime of a condition over an owned JSON property arm by arm, and the condition has the arms' type (#1055).
        // One mapped as a bound, lower(x) ?? UtcDateTime, is a DateTime under that type and is left to Npgsql.
        if (type == typeof(DateTime) && reading.Arms.Type == typeof(DateTimeOffset)
         && reading.Value.TypeMapping is { } mapped && (mapped is SessionZoneTimestampMapping || !ConvertedElement.IsOwn(mapped)))
            return reading with { Arms = reading.Arms with { Type = type, Temporal = false, Max = (reading.Arms.Max as DateTimeOffset?)?.UtcDateTime, Min = (reading.Arms.Min as DateTimeOffset?)?.UtcDateTime } };

        Func<object, object>? view;
        lock (StoreValuesLock)
            if (type is null || !Views.TryGetValue((reading.Arms.Type, type), out view)) return null;
        return reading with { Arms = reading.Arms with { Type = type, Temporal = false, Max = reading.Arms.Max is { } max ? view(max) : null, Min = reading.Arms.Min is { } min ? view(min) : null } };
    }

    /// <summary>
    /// Memory's answer for one part of <paramref name="value"/>, or the extreme in its direction where a step would leave the
    /// type's domain, as the database answers it: <c>DateOnly.MaxValue.AddDays(1)</c> is <see cref="DateOnly.MaxValue"/>, and
    /// <c>.AddDays(1).AddDays(-1)</c> of it 9999-12-30. <see langword="null"/> where memory throws for another reason.
    /// </summary>
    public static object? Step(object value, MemberInfo member, object?[] arguments)
    {
        try
        {
            return member switch
            {
                PropertyInfo property => property.GetValue(value),
                MethodInfo { IsStatic: true } method => method.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [value, .. arguments], null),
                MethodInfo method     => method.Invoke(value, BindingFlags.DoNotWrapExceptions, null, arguments, null),
                _                     => null
            };
        }
        catch (Exception exception)
        {
            return exception is ArgumentException && member is MethodInfo step && step.ReturnType == value.GetType()
                && arguments is [{ } by, ..] && Sign(by) is var sign and not 0 && StoredInfinity.For(value.GetType()) is { } extremes
                       ? Kind(sign > 0 ? extremes.Max.Value : extremes.Min.Value, value)
                       : null;
        }
    }

    /// <summary>An extreme of the kind of the value a step was taken from: a UTC <see cref="DateTime"/> stays one.</summary>
    private static object Kind(object extreme, object value)
        => extreme is DateTime time && value is DateTime from ? DateTime.SpecifyKind(time, from.Kind) : extreme;

    private static int Sign(object by) => by switch
    {
        int n      => Math.Sign(n),
        long n     => Math.Sign(n),
        double n   => Math.Sign(n),
        TimeSpan n => Math.Sign(n.Ticks),
        _          => 0
    };

    /// <summary>
    /// Whether <paramref name="answer"/> is the extreme on the side of the infinity the part is read from, which the server's
    /// infinity reads as. A step that lands on the opposite one (<c>MaxValue.AddDays(-3652058)</c>) is no such answer (#1011).
    /// </summary>
    private static bool ReadAsTheInfinity(object answer, bool isMax)
    {
        if (StoredInfinity.For(answer.GetType()) is { Infinity: true } extremes) return Equals((isMax ? extremes.Max : extremes.Min).Value, answer);
        lock (StoreValuesLock) return ViewExtremes.TryGetValue(answer.GetType(), out var view) && Equals(isMax ? view.Max : view.Min, answer);
    }

    private static object? AtTheStoresResolution(object answer)
    {
        lock (StoreValuesLock) return StoreValues.TryGetValue(answer.GetType(), out var store) ? store(answer) : answer;
    }

    // ---- in the finished statement -------------------------------------------------------------------------------

    /// <summary>
    /// The <c>CASE</c> over the extremes a part of a value of this library is. <paramref name="nullable"/> are the values the
    /// arguments of its steps are NULL with (<see cref="NullableArguments"/>).
    /// </summary>
    public SqlExpression Answer(Reading reading, IEnumerable<SqlExpression> nullable)
    {
        var (value, arms, type) = (reading.Value, reading.Arms, reading.Arms.Type);
        // (DateTimeOffset)(bound ?? x.UtcDateTime) is one the bound's mapping reads as a DateTime (#1055).
        // GREATEST(x.At, bound) of a DateTimeOffset that a converter stores as a DateTime is one its mapping reads as a DateTimeOffset.
        var of       = Underlying(value.Type) is var typed && (typed == typeof(DateTimeOffset) || typed == typeof(DateTime)) && value.TypeMapping?.ClrType is { } mapped
                    && (mapped == typeof(DateTime) || mapped == typeof(DateTimeOffset)) ? mapped : typed;
        var answered = Stored(reading.Finite, fromMax: false, fromMin: false);

        SqlExpression Stored(SqlExpression part, bool fromMax, bool fromMin) => arms.Temporal ? AsStored(part, type, fromMax, fromMin) : part;

        // The arm, and whether the server's infinity reads as another value than it.
        (SqlExpression? Arm, bool Differs) At(bool isMax)
        {
            if (!arms.Constant)
                return (isMax ? reading.AtMax : reading.AtMin) is { } computed ? (Stored(computed, fromMax: isMax, fromMin: !isMax), true) : (null, false);

            return (isMax ? arms.Max : arms.Min) is { } answer && AtTheStoresResolution(answer) is { } stored
                       ? (Literal(InItsStoresKind(stored, reading.Finite.TypeMapping), type, reading.Finite.TypeMapping is { } own && own.ClrType != stored.GetType() ? own : null), !ReadAsTheInfinity(stored, isMax))
                       : (null, false);
        }

        var (atMax, atMin) = (At(isMax: true), At(isMax: false));
        var differs = atMax.Differs || atMin.Differs;
        // With an arm for each infinity only NULL is left, whose every part is NULL.
        var otherwise = differs && atMax.Arm is not null && atMin.Arm is not null ? null : answered;

        var clauses = new List<CaseWhenClause>();
        // A value held in the domain (Within) is NULL for no argument, and the part is for each.
        if (arms.Steps > 1 && nullable.Concat(otherwise is null ? [] : [value]).Select(v => (SqlExpression)sqlExpressionFactory.IsNull(v)).ToList() is { Count: > 0 } tests)
            clauses.Add(new CaseWhenClause(tests.Aggregate(sqlExpressionFactory.OrElse), sqlExpressionFactory.Constant(null, type, reading.Finite.TypeMapping)));
        if (differs)
        {
            var extremes = StoredInfinity.For(of, value.TypeMapping?.StoreType) ?? StoredInfinity.For(of)!;
            clauses.Add(new CaseWhenClause(sqlExpressionFactory.Function("isfinite", [value], nullable: true, argumentsPropagateNullability: [true], typeof(bool)), answered));
            if (atMax.Arm is { } max) clauses.Add(new CaseWhenClause(sqlExpressionFactory.Equal(value, sqlExpressionFactory.Constant(extremes.Max.Value, of)), max));
            if (atMin.Arm is { } min) clauses.Add(new CaseWhenClause(sqlExpressionFactory.Equal(value, sqlExpressionFactory.Constant(extremes.Min.Value, of)), min));
        }

        return clauses.Count == 0 ? answered : sqlExpressionFactory.Case(clauses, otherwise);
    }

    /// <summary>
    /// The values the arguments of a reading's steps are NULL with, apart from the value it is read from. A part of a value of
    /// this library is NULL only where the value or an argument of its own is, so a step by a part of the value itself,
    /// <c>x.AddDays(1 - x.Day)</c>, needs no test.
    /// </summary>
    public static IReadOnlyList<SqlExpression> NullableArguments(Reading reading)
    {
        var found = new List<SqlExpression>();
        foreach (var argument in reading.Arguments) Add(argument);
        return found;

        void Add(SqlExpression argument)
        {
            switch (argument)
            {
                // A parameter that is NULL is a constant by now.
                case SqlParameterExpression or SqlConstantExpression { Value: not null } or ColumnExpression { IsNullable: false }: return;
                case SqlUnaryExpression { OperatorType: ExpressionType.Convert or ExpressionType.Negate, Operand: var operand }: Add(operand); return;
                case SqlBinaryExpression { OperatorType: ExpressionType.Add or ExpressionType.Subtract or ExpressionType.Multiply, Left: var left, Right: var right }: Add(left); Add(right); return;
                case SqlFunctionExpression when Unpack(argument) is { Arms: { Library: true, TooLarge: false } } part:
                    if (!part.Value.Equals(reading.Value)) Add(part.Value);
                    foreach (var own in part.Arguments) Add(own);
                    return;
                default:
                    if (!found.Contains(argument)) found.Add(argument);
                    return;
            }
        }
    }

    /// <summary>The extremes of <paramref name="value"/>'s CLR type in its store type, where <paramref name="value"/> is typed as that CLR type.</summary>
    private static StoredInfinity.Extremes? ExtremesOf(SqlExpression value, Type type)
        => value.Type != type ? null
         : value.TypeMapping is { StoreType: var storeType } ? StoredInfinity.For(type, storeType)
         : StoredInfinity.For(type);

    /// <summary>
    /// <paramref name="value"/>'s mapping, or for a value Npgsql has not typed yet (<c>DateOnly.AddMonths</c> is a
    /// conversion whose mapping it infers later), or one of another CLR type (AT TIME ZONE, whose mapping Npgsql finds by its
    /// store type alone), the provider's mapping for the store type <paramref name="extremes"/> names.
    /// </summary>
    public RelationalTypeMapping? MappingOf(SqlExpression value, Type type, StoredInfinity.Extremes extremes)
        => value.Type == type && value.TypeMapping is { } own && own.ClrType == type ? own : typeMappingSource.FindMapping(type, extremes.StoreType);

    /// <summary>
    /// <c>LEAST(GREATEST(v, min), max)</c> over the finite stand-ins: a step past the domain held at its edge, from which the
    /// next step goes on, as memory's documented answer does. It names the value once, where a <c>CASE</c> reads it three times
    /// for each step of a chain. It is no NULL for a NULL value, which <see cref="Answer"/> tests.
    /// </summary>
    public SqlExpression Within(SqlExpression value, Type type)
    {
        if (ExtremesOf(value, type) is not { } extremes || MappingOf(value, type, extremes) is not { } mapping)
            return value;

        value = sqlExpressionFactory.ApplyTypeMapping(value, mapping);
        if (extremes.Min.Text is { } min) value = Of("GREATEST", value, Finite(min, type, mapping), type, mapping);
        if (extremes.Max.Text is { } max) value = Of("LEAST", value, Finite(max, type, mapping), type, mapping);
        return value;
    }

    /// <summary><c>GREATEST</c> or <c>LEAST</c>, which skip a NULL.</summary>
    private static SqlFunctionExpression Of(string name, SqlExpression value, SqlExpression bound, Type type, RelationalTypeMapping mapping)
        => new(name, [value, bound], nullable: true, argumentsPropagateNullability: [false, false], type, mapping);

    /// <summary>
    /// <c>CASE WHEN v &gt;= max THEN 'infinity' WHEN v &lt;= min THEN '-infinity' ELSE v END</c>, where the bound is the
    /// finite stand-in: past it always, on it where the stand-in is the extreme exactly or the value was computed from
    /// that extreme. <c>9999-12-31 23:59:59.999999</c> computed from a finite row stays a finite value. With the infinity
    /// conversions off the extreme is its stand-in, so a value past it is held at it.
    /// </summary>
    private SqlExpression AsStored(SqlExpression value, Type type, bool fromMax, bool fromMin)
    {
        if ((value.TypeMapping is { StoreType: var storeType } ? StoredInfinity.For(type, storeType) : StoredInfinity.For(type)) is not { } extremes || MappingOf(value, type, extremes) is not { } mapping)
            return value;

        value = sqlExpressionFactory.ApplyTypeMapping(value, mapping);
        var clauses = new List<CaseWhenClause>();
        if (extremes.Max.Text is { } max)
            clauses.Add(new CaseWhenClause(
                extremes.Max.Exact || fromMax
                    ? sqlExpressionFactory.GreaterThanOrEqual(value, Finite(max, type, mapping))
                    : sqlExpressionFactory.GreaterThan(value, Finite(max, type, mapping)),
                extremes.Infinity ? sqlExpressionFactory.Constant(extremes.Max.Value, type, mapping) : Finite(max, type, mapping)));
        if (extremes.Min.Text is { } min)
            clauses.Add(new CaseWhenClause(
                extremes.Min.Exact || fromMin
                    ? sqlExpressionFactory.LessThanOrEqual(value, Finite(min, type, mapping))
                    : sqlExpressionFactory.LessThan(value, Finite(min, type, mapping)),
                extremes.Infinity ? sqlExpressionFactory.Constant(extremes.Min.Value, type, mapping) : Finite(min, type, mapping)));
        return clauses.Count == 0 ? value : sqlExpressionFactory.Case(clauses, value);
    }

    /// <summary><c>CAST('text' AS store type)</c>, typed with <paramref name="mapping"/>.</summary>
    private SqlExpression Finite(string text, Type type, RelationalTypeMapping mapping)
        => sqlExpressionFactory.Convert(sqlExpressionFactory.Constant(text, typeMappingSource.FindMapping(typeof(string))), type, mapping);

    /// <summary>The finite value of <paramref name="value"/>'s store type that its type's last or first value stands for; <see langword="null"/> where the store type does not reach it.</summary>
    public SqlExpression? StandIn(SqlExpression value, bool isMax)
    {
        var type = Underlying(value.Type);
        return (StoredInfinity.For(type, value.TypeMapping?.StoreType) ?? StoredInfinity.For(type)) is { } extremes
            && (isMax ? extremes.Max : extremes.Min).Text is { } text
            && typeMappingSource.FindMapping(type, extremes.StoreType) is { } mapping
                   ? isMax
                         ? Finite(text, type, mapping)
                         // The first value is read from the row, GREATEST('-infinity', '0001-01-01'): PostgreSQL computes a step from a
                         // constant while it plans, for every row, and one of 4,700 years down ends before its first date (22008).
                         : Of("GREATEST", ForTheProvider(value), Finite(text, type, mapping), type, mapping)
                   : null;
    }

    /// <summary>
    /// <paramref name="value"/> as Npgsql's part translators expect it: with the provider's mapping, and as its type rather
    /// than a nullable (a <c>DateOnly?</c> fails their test for <c>DateOnly</c>). Itself where it is that already.
    /// </summary>
    public SqlExpression ForTheProvider(SqlExpression value)
        => ProviderMapping(value, Underlying(value.Type)) is { } provider
               ? new SqlFunctionExpression(ProviderPlaceholder, [value], nullable: true, argumentsPropagateNullability: [true], Underlying(value.Type), provider)
               : value;

    /// <summary><paramref name="value"/> declared as <paramref name="mapping"/> for the provider, where that is the other kind of timestamp. Its SQL text is its own.</summary>
    public SqlExpression DeclaredAs(RelationalTypeMapping mapping, SqlExpression value)
        => value.TypeMapping is { } own && !ReferenceEquals(TimestampAtUtc.AsKindOf(mapping, value, sqlExpressionFactory), value) && own.StoreType != mapping.StoreType
               ? new SqlFunctionExpression(ProviderPlaceholder, [value], nullable: true, argumentsPropagateNullability: [true], value.Type, mapping)
               : value;

    /// <summary>
    /// The value behind <see cref="ForTheProvider"/>, whose store type is the provider's already: a function
    /// (<c>lower(x)</c>) or a column retyped, any other expression as it is. The SQL text is the value's own.
    /// </summary>
    public SqlExpression ProviderValue(SqlExpression value, Type type)
    {
        var written = ProviderMapping(value, type) is not { } provider ? value : value switch
        {
            ColumnExpression column => new ColumnExpression(column.Name, column.TableAlias, column.Column, type, provider, column.IsNullable),
            SqlFunctionExpression { Schema: null, Instance: null, IsNiladic: false } function when function.GetType() == typeof(SqlFunctionExpression)
                => new SqlFunctionExpression(function.Name, function.Arguments!, function.IsNullable, function.ArgumentsPropagateNullability!, type, provider),
            _ => value
        };
        if (!ReferenceEquals(written, value) && value.TypeMapping is { } own && ConvertedElement.IsOwn(own)) Retyped.AddOrUpdate(written, own);
        return written;
    }

    /// <summary>
    /// The values <see cref="ProviderValue"/> wrote with the provider's mapping in place of this library's own, by node. With
    /// <c>Npgsql.DisableDateTimeInfinityConversions</c> set a part has no arms that read the value as the library maps it, so the
    /// written value is all that is left of it, and the steps after <see cref="TemporalOrigin.Resolve"/> ask here (#1092).
    /// </summary>
    private static readonly ConditionalWeakTable<SqlExpression, RelationalTypeMapping> Retyped = new();

    /// <summary>Whether <paramref name="value"/> is this library's value, written with the provider's mapping.</summary>
    internal static bool WasOwn(SqlExpression value) => Retyped.TryGetValue(value, out _);

    private RelationalTypeMapping? ProviderMapping(SqlExpression value, Type type)
        // Npgsql asks the parts of what it types a DateTimeOffset, x.At.DateTime, by its own mapping, which no lookup by that type finds (#1055).
        => type == typeof(DateTimeOffset) && value.TypeMapping is SessionZoneTimestampMapping { Provider: { } wrapped } && wrapped.ClrType == typeof(DateTime) ? wrapped
         : value.TypeMapping is { StoreType: "date" or "timestamp without time zone" or "timestamp with time zone" } mapping
        && typeMappingSource.FindMapping(type, mapping.StoreType) is { } provider
        && (provider.GetType() != mapping.GetType() || value.Type != type)
               ? provider
               : null;

    internal static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    /// <summary>Whether <paramref name="value"/> is <c>(DateTimeOffset)x</c> of a <see cref="DateTime"/>.</summary>
    internal static bool IsAConvertedDateTime(SqlExpression value)
        => value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var clock } && Underlying(value.Type) == typeof(DateTimeOffset) && Underlying(clock.Type) == typeof(DateTime);
}
