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
/// the extremes Npgsql stores as <c>-infinity</c> / <c>infinity</c> (#940) and away from them.
/// </summary>
/// <remarks>
/// <para>
/// <b>At a stored infinity.</b> While its infinity conversions are on, Npgsql writes <see cref="DateOnly.MaxValue"/> and
/// the other temporal extremes (<see cref="StoredInfinity"/>) as <c>infinity</c>, and the server reads nothing from it:
/// its month, day and weekday are NULL, its year is <c>Infinity</c>, which fails a cast to <c>integer</c> (<c>22003</c>),
/// <c>DayNumber</c> fails (<c>22008</c>), and <c>infinity - 1 day</c> is <c>infinity</c>. Yet the stored infinity stands
/// for a known value, whose parts memory answers: 9999-12-31 is in December. So a part becomes
/// <c>CASE WHEN isfinite(value) THEN part(value) WHEN value = 'infinity' THEN atMax WHEN value = '-infinity' THEN atMin ELSE part(value) END</c>,
/// whose first arm is the SQL the part had before and whose last serves a NULL value. An arm is memory's answer at that
/// extreme as a constant, at the store's resolution, where every argument of the part is a constant; otherwise the part of
/// the finite value the infinity stands for, which the server computes (<c>DATE '9999-12-31' + @n</c>). No arm is written
/// where memory's answer is the extreme on the same side, which the infinity already reads as
/// (<c>DateTimeOffset.MaxValue.DateTime</c>), or where the store type does not reach the value (NodaTime's first values).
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
/// <b>The bound's mapping.</b> A bound of a <c>tsrange</c> or <c>tstzrange</c>, a value set's element and <c>Clamp</c>
/// carry the library's element mapping, so an operand compared with them binds as the library stores it. Npgsql's part
/// translators know only its own temporal mappings, and failed on it (<c>UnreachableException</c>,
/// <c>InvalidCastException</c>) at every value. They are handed <see cref="ProviderPlaceholder"/> over the value, typed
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
    /// (<paramref name="Plain"/>; <paramref name="Finite"/> again where the value is known to be this library's), the part of
    /// a finite value held in the domain at each step, the part at each extreme, as SQL and as memory's own answer, and the
    /// arguments of its steps.
    /// </summary>
    public sealed record Reading(
        SqlExpression Value, SqlExpression Plain, SqlExpression Finite, SqlExpression? AtMax, SqlExpression? AtMin, Arms Arms, IReadOnlyList<SqlExpression> Arguments);

    /// <summary>
    /// What a reading holds that is no SQL. <paramref name="Max"/> and <paramref name="Min"/> are memory's answers so far, at
    /// full resolution, while <paramref name="Constant"/>: a later part goes on from them. <see langword="null"/> is none.
    /// <paramref name="Type"/> is what the part is in memory, which its SQL need not say: Npgsql types a <c>DayOfWeek</c> as
    /// the <see cref="int"/> it stores. <paramref name="Temporal"/> is whether the SQL is that type and has extremes of its own.
    /// </summary>
    public sealed record Arms(bool Library, bool Constant, object? Max, object? Min, int Steps, Type Type, bool Temporal);

    // ---- in the tree ---------------------------------------------------------------------------------------------

    /// <summary>
    /// <paramref name="reading"/> as one expression EF Core can move, compare and test for NULL, of the type Npgsql gave the
    /// part: two join keys of different types are never equal to it.
    /// </summary>
    public SqlFunctionExpression Pack(Reading reading, RelationalTypeMapping mapping)
    {
        List<SqlExpression> arguments =
        [
            reading.Value, reading.Plain, reading.Finite,
            new SqlConstantExpression(reading.Arms with { }, typeof(Arms), ArmsMapping.Instance),
            reading.AtMax ?? None, reading.AtMin ?? None, .. reading.Arguments
        ];
        if (Size.Of(arguments) > LargestPart)
            throw new InvalidOperationException(
                "A date or time is computed from parts of itself, step within step, so deep that its SQL would have millions of characters "
              + "('x.AddDays(1 - x.Day)' reads x several times, and each further step of the kind reads all of that again). Select the bound itself and compute the rest "
              + "in memory, or do it in one step (#1011).");

        // This library's part is NULL where the value or an argument of a step is. Npgsql's, which a value that may be plain
        // can turn out to be, says for itself: its date_part is NULL at a stored infinity too, where the value is not.
        var withItsValue = reading.Arms.Library || NullWithItsValue(reading.Plain, reading.Value);
        return new SqlFunctionExpression(
            TemporalOrigin.Placeholder, arguments, nullable: true, argumentsPropagateNullability: arguments.Select((_, i) => withItsValue && i is 0 or > 5).ToArray(),
            reading.Finite.Type, mapping);
    }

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
            // Says more often NULL than it may be: one test for NULL more, and no answer less.
            _ => false
        };

    /// <summary>
    /// The most nodes a part may have, each counted as often as the SQL writes it. The last day of a calendar page, read
    /// directly from a bound, has 139,693; a step within a step four deep has 339,594 at the least.
    /// </summary>
    private const long LargestPart = 200_000;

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
    private static readonly Dictionary<Type, Func<object, object>> StoreValues = new()
    {
        [typeof(TimeSpan)]       = value => new TimeSpan(((TimeSpan)value).Ticks / 10 * 10),
        [typeof(TimeOnly)]       = value => StoreTemporal.Truncate((TimeOnly)value),
        [typeof(DateTime)]       = value => StoreTemporal.Truncate((DateTime)value),
        [typeof(DateTimeOffset)] = value => StoreTemporal.Truncate((DateTimeOffset)value),
    };

    private static readonly Lock StoreValuesLock = new();

    /// <summary>Registers the store's resolution for an answer of <typeparamref name="T"/>.</summary>
    internal static void RegisterStoreValue<T>(Func<T, T> store)
    {
        lock (StoreValuesLock) StoreValues[typeof(T)] = value => store((T)value)!;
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
                MethodInfo method     => method.Invoke(value, BindingFlags.DoNotWrapExceptions, null, arguments, null),
                _                     => null
            };
        }
        catch (Exception exception)
        {
            return exception is ArgumentException && member is MethodInfo step && step.ReturnType == value.GetType()
                && arguments is [{ } by, ..] && Sign(by) is var sign and not 0 && StoredInfinity.For(value.GetType()) is { } extremes
                       ? sign > 0 ? extremes.Max.Value : extremes.Min.Value
                       : null;
        }
    }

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
        => StoredInfinity.For(answer.GetType()) is { Infinity: true } extremes && Equals((isMax ? extremes.Max : extremes.Min).Value, answer);

    private static object AtTheStoresResolution(object answer)
    {
        lock (StoreValuesLock) return StoreValues.TryGetValue(answer.GetType(), out var store) ? store(answer) : answer;
    }

    // ---- in the finished statement -------------------------------------------------------------------------------

    /// <summary>The <c>CASE</c> over the extremes a part of a value of this library is.</summary>
    public SqlExpression Answer(Reading reading)
    {
        var (value, arms, type) = (reading.Value, reading.Arms, reading.Arms.Type);
        var of       = Underlying(value.Type);
        var answered = Stored(reading.Finite, fromMax: false, fromMin: false);

        // EF Core drops a cast between two names of one store type on the way here, and with it the type.
        SqlExpression Stored(SqlExpression part, bool fromMax, bool fromMin) => arms.Temporal ? AsStored(part, type, fromMax, fromMin) : part;

        SqlExpression? At(bool isMax)
        {
            if (!arms.Constant)
                return (isMax ? reading.AtMax : reading.AtMin) is { } computed ? Stored(computed, fromMax: isMax, fromMin: !isMax) : null;

            return (isMax ? arms.Max : arms.Min) is { } answer && AtTheStoresResolution(answer) is var stored && !ReadAsTheInfinity(stored, isMax)
                       ? sqlExpressionFactory.Constant(stored, type)
                       : null;
        }

        var atMax = At(isMax: true);
        var atMin = At(isMax: false);
        if (atMax is null && atMin is null) return answered;

        var extremes = StoredInfinity.For(of)!;
        var clauses = new List<CaseWhenClause>
        {
            new(sqlExpressionFactory.Function("isfinite", [value], nullable: true, argumentsPropagateNullability: [true], typeof(bool)), answered)
        };
        if (atMax is not null) clauses.Add(new CaseWhenClause(sqlExpressionFactory.Equal(value, sqlExpressionFactory.Constant(extremes.Max.Value, of)), atMax));
        if (atMin is not null) clauses.Add(new CaseWhenClause(sqlExpressionFactory.Equal(value, sqlExpressionFactory.Constant(extremes.Min.Value, of)), atMin));
        return sqlExpressionFactory.Case(clauses, answered);
    }

    /// <summary>The extremes of <paramref name="value"/>'s CLR type in its store type, where <paramref name="value"/> is typed as that CLR type.</summary>
    private static StoredInfinity.Extremes? ExtremesOf(SqlExpression value, Type type)
        => value.Type != type ? null
         : value.TypeMapping is { StoreType: var storeType } ? StoredInfinity.For(type, storeType)
         : StoredInfinity.For(type);

    /// <summary>
    /// <paramref name="value"/>'s mapping, or for a value Npgsql has not typed yet (<c>DateOnly.AddMonths</c> is a
    /// conversion whose mapping it infers later), the provider's mapping for the store type <paramref name="extremes"/> names.
    /// </summary>
    public RelationalTypeMapping? MappingOf(SqlExpression value, Type type, StoredInfinity.Extremes extremes)
        => value.Type == type && value.TypeMapping is { } own ? own : typeMappingSource.FindMapping(type, extremes.StoreType);

    /// <summary>
    /// <c>CASE WHEN v &gt; max THEN max WHEN v &lt; min THEN min ELSE v END</c> over the finite stand-ins: a step past the
    /// domain held at its edge, from which the next step goes on, as memory's documented answer does.
    /// </summary>
    public SqlExpression Within(SqlExpression value, Type type)
    {
        if (ExtremesOf(value, type) is not { } extremes || MappingOf(value, type, extremes) is not { } mapping)
            return value;

        value = Typed(sqlExpressionFactory.ApplyTypeMapping(value, mapping));
        var clauses = new List<CaseWhenClause>();
        if (extremes.Max.Text is { } max)
            clauses.Add(new CaseWhenClause(sqlExpressionFactory.GreaterThan(value, Finite(max, type, mapping)), Finite(max, type, mapping)));
        if (extremes.Min.Text is { } min)
            clauses.Add(new CaseWhenClause(sqlExpressionFactory.LessThan(value, Finite(min, type, mapping)), Finite(min, type, mapping)));
        return clauses.Count == 0 ? value : sqlExpressionFactory.Case(clauses, value);
    }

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

        value = Typed(sqlExpressionFactory.ApplyTypeMapping(value, mapping));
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

    /// <summary>
    /// <paramref name="value"/> with a cast to <c>date</c> kept in its SQL. <c>date + interval</c> is a <c>timestamp</c> in
    /// PostgreSQL, but Npgsql types the sum it writes for <c>DateOnly.AddMonths</c> with the date's own mapping inside its
    /// <c>CAST(… AS date)</c>; once the cast is typed <c>date</c> too, the SQL generator takes it for a no-op and drops it,
    /// and a final <c>Select</c> reads a <c>timestamp</c> as a <see cref="DateOnly"/> (<c>InvalidCastException</c>). The sum
    /// is retyped as the <c>timestamp</c> it is.
    /// </summary>
    public SqlExpression Typed(SqlExpression value)
        => value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: SqlBinaryExpression { OperatorType: ExpressionType.Add or ExpressionType.Subtract } sum } cast
        && cast.TypeMapping?.StoreType == "date"
        && !IsWholeNumber(sum.Left.Type) && !IsWholeNumber(sum.Right.Type) // date + integer is a date already
        && typeMappingSource.FindMapping(typeof(DateTime), "timestamp without time zone") is { } timestamp
               ? cast.Update(new SqlBinaryExpression(sum.OperatorType, sum.Left, sum.Right, typeof(DateTime), timestamp))
               : value;

    private static bool IsWholeNumber(Type type) => (Nullable.GetUnderlyingType(type) ?? type) is var t && (t == typeof(int) || t == typeof(long) || t == typeof(short));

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
                   ? Finite(text, type, mapping)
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

    /// <summary>
    /// The value behind <see cref="ForTheProvider"/>, whose store type is the provider's already: a function
    /// (<c>lower(x)</c>, an element) or a column retyped, any other expression as it is. The SQL text is the value's own.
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
        => value.TypeMapping is { StoreType: "date" or "timestamp without time zone" or "timestamp with time zone" } mapping
        && typeMappingSource.FindMapping(type, mapping.StoreType) is { } provider
        && (provider.GetType() != mapping.GetType() || value.Type != type)
               ? provider
               : null;

    internal static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;
}
