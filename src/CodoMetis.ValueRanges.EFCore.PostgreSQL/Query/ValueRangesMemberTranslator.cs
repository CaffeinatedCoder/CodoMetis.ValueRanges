using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Translates <c>Length</c> on <see cref="Int32Range"/> and <see cref="Int64Range"/>, the number of
/// integers the range holds (#405), on <see cref="TimeRange"/> and <see cref="DecimalRange"/>, the span
/// between the bounds (#669), on the timestamp ranges, the time elapsed between the bounds (#684), and on the date
/// ranges, the days they cover (#689), on the month range, the months it covers (#691), and on the float ranges, the
/// IEEE difference of the bounds (#693), to SQL that answers what memory answers, and <c>Count</c> on a range set, the
/// number of ranges it holds (#484, <see cref="MultirangeCount"/>).
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL stores an integer range as <c>[lower, upper)</c>, so <c>upper(x) - lower(x)</c> is the count
/// (<c>[1,10]</c> is stored as <c>[1,11)</c> and measures 10). The empty range has no bounds and measures 0.
/// An unbounded side gives NULL because <c>upper</c> or <c>lower</c> does, which is memory's
/// <see langword="null"/>, and so does a NULL range (rule (c)).
/// </para>
/// <para>
/// The subtraction is widened first: in <c>bigint</c> for <c>int4range</c>, whose full domain holds
/// 4,294,967,295 integers, and in <c>numeric</c> for <c>int8range</c>, whose count can pass
/// <see cref="long.MaxValue"/>. Memory returns <see langword="null"/> there rather than a wrapped value, so
/// the SQL does too, never an <c>int8</c> overflow error. Measured on PostgreSQL 16 with columns,
/// parameters and inlined constants: the planner drops the arm whose condition folds to false, so a
/// constant too large to count raises nothing either.
/// </para>
/// <para>
/// A <c>timerange</c> and a <c>numrange</c> are continuous, so <c>upper(x) - lower(x)</c> is the span whatever
/// the bounds' inclusiveness, with the same three rules for the empty range, an unbounded side and a NULL
/// range. Neither has an infinity bound. <see cref="TimeLength"/> and <see cref="DecimalLength"/> say what
/// each needs beyond the subtraction.
/// </para>
/// <para>
/// On <see cref="DateTimeRange"/>, <see cref="DateTimeOffsetRange"/> and a satellite's timestamp type
/// (<c>InstantRange</c>) <c>Length</c> is the elapsed time, NULL where a bound stands for an infinity
/// (<see cref="TimestampLength"/>, #684); the definition says so (<see cref="IRangeTypeDefinition.ElapsedLength"/>).
/// <see cref="DateRange"/> and a satellite's date type (<c>LocalDateRange</c>) go the same way, measured in days
/// (#689), and a satellite's month type (<c>YearMonthRange</c>), stored as a month-aligned <c>daterange</c>, in months
/// (#691, <see cref="ElapsedLength.InMonths"/>).
/// </para>
/// <para>
/// A <c>float8range</c> and a <c>float4range</c> are continuous too, and their subtraction is IEEE's, as in memory;
/// only where it overflows does PostgreSQL raise where memory answers an infinity (<see cref="FloatLength{T}"/>).
/// </para>
/// <para>
/// <c>Length</c> on <c>LocalDateTimeRange</c> runs in memory (<c>docs/efcore.md#what-runs-where</c>, #661). The
/// members are matched by identity, and the range is mapped from the type that declares the member, so a
/// <c>Length</c> on another type is never taken for one of these (#295).
/// </para>
/// </remarks>
internal sealed class ValueRangesMemberTranslator(
    ISqlExpressionFactory        sqlExpressionFactory,
    IRelationalTypeMappingSource typeMappingSource
) : IMemberTranslator
{
    /// <summary>The <c>Length</c> members that run as SQL, each with the range type that declares it.</summary>
    private static readonly (PropertyInfo Member, Type RangeType)[] Lengths =
    [
        (typeof(Int32Range).GetProperty(nameof(Int32Range.Length))!, typeof(Int32Range)),
        (typeof(Int64Range).GetProperty(nameof(Int64Range.Length))!, typeof(Int64Range)),
        (typeof(TimeRange).GetProperty(nameof(TimeRange.Length))!, typeof(TimeRange)),
        (typeof(DecimalRange).GetProperty(nameof(DecimalRange.Length))!, typeof(DecimalRange)),
        (typeof(Float64Range).GetProperty(nameof(Float64Range.Length))!, typeof(Float64Range)),
        (typeof(Float32Range).GetProperty(nameof(Float32Range.Length))!, typeof(Float32Range))
    ];

    /// <summary>
    /// The mapping of a float range's length and of every constant and value it meets (#693): a typed literal with
    /// the text <c>float8out</c> prints (Npgsql writes <c>0.1</c>, which PostgreSQL reads as a <c>numeric</c> and
    /// compares with a <c>real</c> in <c>float8</c>, so <c>'0.1'::real = 0.1</c> is false), <c>'Infinity'</c> for the
    /// infinity memory answers on overflow, and <c>NaN</c> refused (<see cref="FiniteFloat.RequireNumber{T}(T)"/>).
    /// </summary>
    private static readonly RelationalTypeMapping Float64Length =
        new RangeElementTypeMapping<Float64Range, double>("double precision", FiniteFloat.RequireNumber, Infinity);

    /// <inheritdoc cref="Float64Length" />
    private static readonly RelationalTypeMapping Float32Length =
        new RangeElementTypeMapping<Float32Range, float>("real", FiniteFloat.RequireNumber, Infinity);

    private static string? Infinity<T>(T value) where T : IFloatingPointIeee754<T>
        => T.IsPositiveInfinity(value) ? "Infinity" : T.IsNegativeInfinity(value) ? "-Infinity" : null;

    /// <summary>
    /// The mapping of a <c>double</c> compared with a <see cref="Float32Range"/> length through a widening conversion
    /// (<see cref="FloatLengthWidening"/>, #734): written as a <c>double precision</c>, and its <c>NaN</c> refused
    /// naming <see cref="Float32Range"/>.
    /// </summary>
    private static readonly RelationalTypeMapping Float32LengthAsDouble =
        new RangeElementTypeMapping<Float64Range, double>("double precision", value => FiniteFloat.RequireNumber(value, nameof(Float32Range)), Infinity);

    /// <summary>The same for a <c>float</c> compared with a <see cref="Float64Range"/> length.</summary>
    private static readonly RelationalTypeMapping Float64LengthAsFloat =
        new RangeElementTypeMapping<Float32Range, float>("real", value => FiniteFloat.RequireNumber(value, nameof(Float64Range)), Infinity);

    /// <summary>
    /// Whether <paramref name="mapping"/> is a float range length's, which refuses <c>NaN</c>: a value compared with one through a
    /// widening conversion is given the refusing mapping too (<see cref="FloatLengthWidening"/>, #734).
    /// </summary>
    internal static bool IsFloatLength(RelationalTypeMapping? mapping)
        => ReferenceEquals(mapping, Float64Length) || ReferenceEquals(mapping, Float32Length);

    /// <summary>Whether <paramref name="mapping"/> is one of the four that refuse <c>NaN</c> for a float length.</summary>
    internal static bool IsRefusingFloat(RelationalTypeMapping? mapping)
        => IsFloatLength(mapping) || ReferenceEquals(mapping, Float32LengthAsDouble) || ReferenceEquals(mapping, Float64LengthAsFloat);

    /// <summary>The name of the range type whose length has <paramref name="length"/> as its mapping.</summary>
    internal static string FloatLengthRange(RelationalTypeMapping length)
        => ReferenceEquals(length, Float32Length) ? nameof(Float32Range) : nameof(Float64Range);

    /// <summary>
    /// The refusing mapping for a value of <paramref name="type"/>, <c>double</c> or <c>float</c>, nullable or not, met by
    /// the length whose mapping is <paramref name="length"/>: its <c>NaN</c> is refused naming that length's range type.
    /// </summary>
    internal static RelationalTypeMapping? FloatLengthMapping(RelationalTypeMapping length, Type type)
        => (ReferenceEquals(length, Float32Length), Nullable.GetUnderlyingType(type) ?? type) switch
        {
            (false, var t) when t == typeof(double) => Float64Length,
            (false, var t) when t == typeof(float)  => Float64LengthAsFloat,
            (true, var t) when t == typeof(double)  => Float32LengthAsDouble,
            (true, var t) when t == typeof(float)   => Float32Length,
            _                                       => null
        };

    /// <inheritdoc />
    public SqlExpression? Translate(
        SqlExpression?                             instance,
        MemberInfo                                 member,
        Type                                       returnType,
        IDiagnosticsLogger<DbLoggerCategory.Query> logger
    )
    {
        if (instance is null) return null;

        // A Total* member of a span computed from a length: as memory computes it (#967).
        if (member is PropertyInfo { DeclaringType: { } spanType }
         && SpanLength.Reached(instance) is { } span && span.Totals.ClrType == spanType
         && span.Totals.Find(member.Name) is { } total)
            return SpanLength.Total(instance, total, returnType, sqlExpressionFactory, typeMappingSource);

        // Your own TotalSeconds of any other span: Npgsql's tree, marked, so a division of it is not read as another
        // Total* member where the length is found later, through a column (SpanLength.Seconds, #967 review).
        if (member is PropertyInfo { Name: nameof(TimeSpan.TotalSeconds), DeclaringType: { } secondsType } && SpanLength.TotalsOf(secondsType) is not null)
            return SpanLength.Seconds(instance, returnType, sqlExpressionFactory, typeMappingSource);

        if (member is PropertyInfo { Name: nameof(IReadOnlyCollection<>.Count) }
         && CountedSet(instance, member.DeclaringType) is { } setDefinition)
            return RangeSetCount(instance, setDefinition);

        if (ElapsedLengthOf(member) is { } elapsed) return TimestampLength(instance, elapsed.Definition, elapsed.Length);

        var rangeType = Lengths.FirstOrDefault(length => member.HasSameMetadataDefinitionAs(length.Member)).RangeType;
        if (rangeType is null || !RangeTypeRegistry.TryGetByClrType(rangeType, out var definition, out _)) return null;

        var range   = sqlExpressionFactory.ApplyTypeMapping(Unwrap(instance), definition.RangeTypeMapping);
        var isEmpty = sqlExpressionFactory.Function(
            "isempty",
            [range],
            nullable: true,
            argumentsPropagateNullability: [true],
            typeof(bool));

        if (rangeType == typeof(TimeRange)) return TimeLength(isEmpty, Bound("lower"), Bound("upper"));
        if (rangeType == typeof(DecimalRange)) return DecimalLength(isEmpty, Bound("lower"), Bound("upper"));
        if (rangeType == typeof(Float64Range))
            return FloatLength<double>(isEmpty, Bound("lower"), Bound("upper"), Float64Length);
        if (rangeType == typeof(Float32Range))
            return FloatLength<float>(isEmpty, Bound("lower"), Bound("upper"), Float32Length);

        var bigint = typeMappingSource.FindMapping(typeof(long))!;
        var zero   = sqlExpressionFactory.Constant(0L, typeof(long?), bigint);

        if (rangeType == typeof(Int32Range))
        {
            // CASE WHEN isempty(x) THEN 0 ELSE upper(x)::bigint - lower(x)::bigint END
            return sqlExpressionFactory.Case(
                [new CaseWhenClause(isEmpty, zero)],
                sqlExpressionFactory.Subtract(Widened("upper", typeof(long?), bigint), Widened("lower", typeof(long?), bigint), bigint));
        }

        // CASE WHEN isempty(x) THEN 0
        //      WHEN upper(x)::numeric - lower(x)::numeric <= 9223372036854775807 THEN (upper(x)::numeric - lower(x)::numeric)::bigint
        // END
        var numeric = typeMappingSource.FindMapping(typeof(decimal))!;
        var count   = sqlExpressionFactory.Subtract(Widened("upper", typeof(decimal?), numeric), Widened("lower", typeof(decimal?), numeric), numeric);

        return sqlExpressionFactory.Case(
            [
                new CaseWhenClause(isEmpty, zero),
                new CaseWhenClause(
                    sqlExpressionFactory.LessThanOrEqual(count, sqlExpressionFactory.Constant((decimal)long.MaxValue, numeric)),
                    sqlExpressionFactory.Convert(count, typeof(long?), bigint))
            ],
            elseResult: null);

        // lower(x) or upper(x). The function is NULL for an empty or unbounded side of a non-null range, so
        // its argument is not declared as propagating nullability (as for LowerBound/UpperBound).
        SqlExpression Bound(string name)
            => sqlExpressionFactory.Function(
                name,
                [range],
                nullable: true,
                argumentsPropagateNullability: [false],
                typeof(Nullable<>).MakeGenericType(definition.ElementClrType),
                typeMappingSource.FindMapping(definition.ElementClrType));

        SqlExpression Widened(string name, Type type, RelationalTypeMapping mapping)
            => sqlExpressionFactory.Convert(Bound(name), type, mapping);
    }

    /// <summary>
    /// <c>CASE WHEN isempty(x) THEN INTERVAL '00:00:00' ELSE upper(x) - lower(x) END</c>: <c>time - time</c> is
    /// an <c>interval</c>, which is read as a <see cref="TimeSpan"/>.
    /// </summary>
    /// <remarks>
    /// Nothing beyond the subtraction: <c>time</c> has no infinity, a stored bound is a whole microsecond, and
    /// Npgsql reads the interval's microseconds as ticks without rounding (measured on PostgreSQL 16 and 18,
    /// #661). The upper bound is never below the lower one, so the interval is never negative and never holds
    /// days or months. The binary node is built directly, typed as the interval it is: the two operands are
    /// <c>time</c> and must keep that mapping, where inferring one mapping for both sides and the result would
    /// give them the interval's.
    /// </remarks>
    private SqlExpression TimeLength(SqlExpression isEmpty, SqlExpression lower, SqlExpression upper)
    {
        // Marked as a length, so its totals are exact and a scaling is refused (SpanLength, #967).
        var interval = SpanLength.Marked(typeMappingSource.FindMapping(typeof(TimeSpan))!, SpanTotals.TimeSpan, nameof(TimeRange));

        return sqlExpressionFactory.Case(
            [new CaseWhenClause(isEmpty, sqlExpressionFactory.Constant(TimeSpan.Zero, typeof(TimeSpan?), interval))],
            new SqlBinaryExpression(ExpressionType.Subtract, upper, lower, typeof(TimeSpan?), interval));
    }

    /// <summary>
    /// The definition of the timestamp range type that declares <paramref name="member"/>, when it is that type's
    /// <c>Length</c> and the type measures it as elapsed time (<see cref="IRangeTypeDefinition.ElapsedLength"/>).
    /// </summary>
    /// <remarks>
    /// Matched by identity against the <c>Length</c> the registered type declares, so a satellite's type (the
    /// NodaTime <c>InstantRange</c>) is recognized without this package knowing it, and a <c>Length</c> on any
    /// other type is never taken for one of these (#295).
    /// </remarks>
    private static (IRangeTypeDefinition Definition, ElapsedLength Length)? ElapsedLengthOf(MemberInfo member)
        => member is PropertyInfo { Name: "Length", DeclaringType: { } declaring }
        && RangeTypeRegistry.TryGetByClrType(declaring, out var definition, out var isSet) && !isSet
        && definition.ElapsedLength is { } length
        && declaring.GetProperty("Length") is { } declared && member.HasSameMetadataDefinitionAs(declared)
               ? (definition, length)
               : null;

    /// <summary>
    /// The time elapsed between the bounds of a <c>tsrange</c> or <c>tstzrange</c>, NULL where a bound loads as the
    /// value standing for an infinity (#684):
    /// </summary>
    /// <remarks>
    /// <code>
    /// CASE WHEN isempty(x) THEN INTERVAL '00:00:00'
    ///      WHEN lower(x) &gt;= TIMESTAMP '0001-01-01T00:00:00.000001' AND isfinite(upper(x)) THEN upper(x) - lower(x)
    /// END
    /// </code>
    /// <para>
    /// The second condition is <c>isfinite(lower(x))</c> on an <c>InstantRange</c>
    /// (<see cref="ElapsedLength.FirstMeasured"/>). On a <c>daterange</c> (#689) the condition is
    /// <c>lower(x) &gt;= DATE '0001-01-03' AND upper(x) &lt;= DATE '9999-12-30'</c>, with <c>isfinite(lower(x))</c> on a
    /// <c>LocalDateRange</c> (<see cref="ElapsedLength.LastMeasured"/>), and <c>date - date</c> is an <c>integer</c>,
    /// which over the canonical <c>[)</c> form counts both ends of the closed range memory holds; there PostgreSQL 16
    /// and 18 both raise <c>cannot subtract infinite dates</c> at an <c>infinity</c> bound. Memory answers <see langword="null"/> at a bound that stands for
    /// an infinity (#662), and the SQL has to as well, on every server: at an <c>infinity</c> bound PostgreSQL 16
    /// raises <c>cannot subtract infinite timestamps</c>, and 18 answers an infinite <c>interval</c> that Npgsql
    /// cannot read as a <see cref="TimeSpan"/> or a <c>Duration</c> (measured, #661). <c>lower_inf</c> and
    /// <c>upper_inf</c> are false there, so the guard tests the bounds themselves. An absent bound makes a condition
    /// NULL and a NULL range makes every one NULL, so both measure NULL (rule (c)), and the empty range measures
    /// zero, where <c>upper(x) - lower(x)</c> is NULL.
    /// </para>
    /// <para>
    /// <c>timestamp - timestamp</c> and <c>timestamptz - timestamptz</c> give days and a time under 24 hours, and
    /// never months; Npgsql reads a day as 24 hours, which is what subtracting two wall-clock times or two instants
    /// gives in memory. A <c>timestamptz</c> difference is the elapsed time across a daylight-saving change in any
    /// session time zone. The result is typed as the definition's <see cref="ElapsedLength.ResultClrType"/>, so EF
    /// reads a <c>Duration</c> by type where the NodaTime plugin would read an untyped interval as a <c>Period</c>.
    /// </para>
    /// </remarks>
    private SqlExpression TimestampLength(SqlExpression instance, IRangeTypeDefinition definition, ElapsedLength length)
    {
        var range    = sqlExpressionFactory.ApplyTypeMapping(Unwrap(instance), definition.RangeTypeMapping);
        var element  = definition.ElementTypeMapping ?? typeMappingSource.FindMapping(definition.ElementClrType, definition.ElementStoreType)!;
        var interval = typeMappingSource.FindMapping(length.ResultClrType)!;
        if (length.Totals is { } totals) interval = SpanLength.Marked(interval, totals, definition.RangeClrType.Name);
        var result   = typeof(Nullable<>).MakeGenericType(length.ResultClrType);
        var elementType = typeof(Nullable<>).MakeGenericType(definition.ElementClrType);

        var lower = Bound("lower");
        var upper = Bound("upper");

        var lowerMeasured = length.FirstMeasured is { } first
                                ? sqlExpressionFactory.GreaterThanOrEqual(lower, sqlExpressionFactory.Constant(first, elementType, element))
                                : IsFinite(lower);
        var upperMeasured = length.LastMeasured is { } last
                                ? sqlExpressionFactory.LessThanOrEqual(upper, sqlExpressionFactory.Constant(last, elementType, element))
                                : IsFinite(upper);

        var measured = sqlExpressionFactory.AndAlso(lowerMeasured, upperMeasured);
        var elapsed  = length.InMonths
                           ? Months(ref measured)
                           : new SqlBinaryExpression(ExpressionType.Subtract, upper, lower, result, interval);

        return sqlExpressionFactory.Case(
            [
                new CaseWhenClause(
                    sqlExpressionFactory.Function("isempty", [range], nullable: true, argumentsPropagateNullability: [true], typeof(bool)),
                    sqlExpressionFactory.Constant(Activator.CreateInstance(length.ResultClrType), result, interval)),
                new CaseWhenClause(measured, elapsed)
            ],
            elseResult: null);

        // The months of a month-aligned daterange (#691), measured only where both bounds are first days of a month:
        //   … AND date_part('day', lower(x)) = 1 AND date_part('day', upper(x)) = 1
        //   THEN CAST(date_part('year', age(u, l)) * 12 + date_part('month', age(u, l)) AS integer)
        // with u and l the bounds cast to timestamp. age() counts calendar months across 1 BC, where the years
        // date_part reads from the dates themselves skip year 0; the cast keeps it from resolving to the timestamptz
        // overload, which would read the dates in the session's time zone.
        SqlExpression Months(ref SqlExpression condition)
        {
            var timestamp = typeMappingSource.FindMapping("timestamp without time zone")!;
            var age = sqlExpressionFactory.Function(
                "age",
                [sqlExpressionFactory.Convert(upper, timestamp.ClrType, timestamp), sqlExpressionFactory.Convert(lower, timestamp.ClrType, timestamp)],
                nullable: true,
                argumentsPropagateNullability: [true, true],
                typeof(TimeSpan?));

            condition = sqlExpressionFactory.AndAlso(
                condition,
                sqlExpressionFactory.AndAlso(FirstOfMonth(lower), FirstOfMonth(upper)));

            return sqlExpressionFactory.Convert(
                sqlExpressionFactory.Add(
                    sqlExpressionFactory.Multiply(DatePart("year", age), sqlExpressionFactory.Constant(12.0)),
                    DatePart("month", age)),
                result,
                interval);

            SqlExpression FirstOfMonth(SqlExpression bound)
                => sqlExpressionFactory.Equal(DatePart("day", bound), sqlExpressionFactory.Constant(1.0));
        }

        SqlExpression DatePart(string field, SqlExpression value)
            => sqlExpressionFactory.Function(
                "date_part",
                [sqlExpressionFactory.Constant(field), value],
                nullable: true,
                argumentsPropagateNullability: [false, true],
                typeof(double?));

        // As in Translate: NULL for an empty or unbounded side of a non-null range.
        SqlExpression Bound(string name)
            => sqlExpressionFactory.Function(
                name, [range], nullable: true, argumentsPropagateNullability: [false], elementType, element);

        SqlExpression IsFinite(SqlExpression bound)
            => sqlExpressionFactory.Function(
                "isfinite", [bound], nullable: true, argumentsPropagateNullability: [true], typeof(bool));
    }

    /// <summary>
    /// The span of a <c>numrange</c> as <see cref="decimal"/> subtraction gives it: <c>upper(x) - lower(x)</c>
    /// rounded half to even to the digits a <see cref="decimal"/> holds, and NULL where that subtraction
    /// overflows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>numeric</c> subtracts exactly, and a <see cref="decimal"/> holds 96 bits of digits with at most 28
    /// after the point. The span of <c>[0.1, 79228162514264337593543950335]</c> is
    /// <c>79228162514264337593543950334.9</c> in <c>numeric</c>, which Npgsql refuses to read
    /// (<see cref="OverflowException"/>, measured on PostgreSQL 16 and 18, #661), and which memory answers as
    /// <c>79228162514264337593543950335</c>. So the SQL rounds as <see cref="decimal"/> does: at the scale of
    /// the exact difference where its digits fit, otherwise at the largest scale at which they do, half to
    /// even. Compared with .NET's subtraction over twenty million pairs biased to the extremes (#669).
    /// </para>
    /// <para>
    /// With <c>d</c> the exact difference and <c>n</c> the number of digits before its point:
    /// </para>
    /// <code>
    /// CASE WHEN isempty(x) THEN 0::numeric
    ///      WHEN d - 0.5 &gt;= 79228162514264337593543950335 THEN NULL             -- the subtraction overflows
    ///      WHEN scale(d) + n &lt;= 28 THEN d                                       -- exact: at most 28 digits
    ///      WHEN d * power(10.0, 29 - n) - 0.5 &lt; 79228162514264337593543950335   -- 29 digits fit 96 bits
    ///          THEN &lt;d rounded to 29 - n fraction digits&gt;
    ///      ELSE &lt;d rounded to 28 - n fraction digits&gt;
    /// END
    /// </code>
    /// <para>
    /// EF Core folds the last arm's <c>CASE</c> into the outer one when it prints the SQL. The second arm leaves
    /// <c>n</c> at 29 or less, so neither scale is negative. Each arm's result has the
    /// scale memory's has (<c>5.00 - 1.0</c> is <c>4.00</c> in both), and the empty range measures <c>0</c>
    /// with no fraction digit, as <c>0m</c> does. A missing bound makes <c>d</c> NULL, no condition holds, and
    /// the last arm rounds NULL to NULL. The half is subtracted on the left of each comparison because
    /// <see cref="decimal.MaxValue"/> plus a half is not a <see cref="decimal"/> a constant could hold.
    /// </para>
    /// <para>
    /// Memory follows the same rule within half a unit of <see cref="decimal.MaxValue"/> too, since #670.
    /// </para>
    /// </remarks>
    private SqlExpression DecimalLength(SqlExpression isEmpty, SqlExpression lower, SqlExpression upper)
    {
        var numeric = typeMappingSource.FindMapping(typeof(decimal))!;
        var integer = typeMappingSource.FindMapping(typeof(int))!;
        var text    = typeMappingSource.FindMapping(typeof(string))!;

        var difference = sqlExpressionFactory.Subtract(upper, lower, numeric);
        var half       = Number(0.5m);
        var max        = Number(decimal.MaxValue);
        var digits     = sqlExpressionFactory.Function(
            "length",
            [sqlExpressionFactory.Convert(Numeric("trunc", difference), typeof(string), text)],
            nullable: true,
            argumentsPropagateNullability: [true],
            typeof(int?),
            integer);
        var scale = sqlExpressionFactory.Function(
            "scale", [difference], nullable: true, argumentsPropagateNullability: [true], typeof(int?), integer);

        return sqlExpressionFactory.Case(
            [
                new CaseWhenClause(isEmpty, sqlExpressionFactory.Convert(sqlExpressionFactory.Constant(0, integer), typeof(decimal?), numeric)),
                new CaseWhenClause(
                    sqlExpressionFactory.GreaterThanOrEqual(sqlExpressionFactory.Subtract(difference, half, numeric), max),
                    sqlExpressionFactory.Constant(null, typeof(decimal?), numeric)),
                new CaseWhenClause(
                    sqlExpressionFactory.LessThanOrEqual(sqlExpressionFactory.Add(scale, digits, integer), Integer(28)),
                    difference),
                new CaseWhenClause(
                    sqlExpressionFactory.LessThan(sqlExpressionFactory.Subtract(Shifted(FractionDigits(29)), half, numeric), max),
                    HalfEven(FractionDigits(29)))
            ],
            HalfEven(FractionDigits(28)));

        SqlExpression Number(decimal value) => sqlExpressionFactory.Constant(value, typeof(decimal?), numeric);

        SqlExpression Integer(int value) => sqlExpressionFactory.Constant(value, typeof(int?), integer);

        SqlExpression Numeric(string name, params SqlExpression[] arguments)
            => sqlExpressionFactory.Function(
                name,
                arguments,
                nullable: true,
                argumentsPropagateNullability: arguments.Select(_ => true),
                typeof(decimal?),
                numeric);

        // The fraction digits left when the difference is written with that many digits in all.
        SqlExpression FractionDigits(int total) => sqlExpressionFactory.Subtract(Integer(total), digits, integer);

        // d * power(10.0, k): the difference with k fraction digits moved before the point.
        SqlExpression Shifted(SqlExpression fractionDigits)
            => sqlExpressionFactory.Multiply(difference, Numeric("power", Number(10m), fractionDigits), numeric);

        // CASE WHEN (d * power(10.0, k) + 0.5) % 2.0 = 1.0 THEN trunc(d, k) ELSE round(d, k) END. PostgreSQL's
        // round goes away from zero at a half. The condition holds when d is exactly halfway and rounding it
        // up gives an odd last digit, which is the one case where half to even goes down.
        SqlExpression HalfEven(SqlExpression fractionDigits)
            => sqlExpressionFactory.Case(
                [
                    new CaseWhenClause(
                        sqlExpressionFactory.Equal(
                            sqlExpressionFactory.Modulo(sqlExpressionFactory.Add(Shifted(fractionDigits), half, numeric), Number(2m), numeric),
                            Number(1m)),
                        Numeric("trunc", difference, fractionDigits))
                ],
                Numeric("round", difference, fractionDigits));
    }

    /// <summary>
    /// The span of a <c>float8range</c> or <c>float4range</c> as IEEE subtraction gives it in memory:
    /// <c>upper(x) - lower(x)</c>, and <c>Infinity</c> where that difference overflows, which PostgreSQL raises
    /// as an error (#693).
    /// </summary>
    /// <remarks>
    /// <para>
    /// PostgreSQL subtracts <c>float8</c> and <c>float4</c> as IEEE doubles and singles, rounded to nearest even,
    /// as .NET does: the answers agreed bit for bit with memory's over a hundred thousand pairs on 16 and 18,
    /// <c>-0</c> bounds, subnormal results and <c>float4</c> differences that are not a <see cref="float"/>
    /// included. Only where the rounded difference is infinite does PostgreSQL raise
    /// <c>22003: value out of range: overflow</c>, where memory answers <see cref="double.PositiveInfinity"/>
    /// (<c>[double.MinValue, double.MaxValue]</c>). So the SQL answers <c>Infinity</c> there first:
    /// </para>
    /// <code>
    /// CASE WHEN isempty(x) THEN 0
    ///      WHEN greatest(upper(x), 1) * 0.5 - least(lower(x), -1) * 0.5 &gt;= 2^1023
    ///       AND greatest(upper(x), 1) * 0.5 - least(lower(x), -1) * 0.5 &lt;= 1.7976931348623157e+308 THEN 'Infinity'
    ///      ELSE upper(x) - lower(x)
    /// END
    /// </code>
    /// <para>
    /// with <c>2^127</c> and <see cref="float.MaxValue"/> for a <c>float4range</c>, every constant typed as the
    /// element. The difference overflows when the exact one is at least <see cref="double.MaxValue"/> plus half its
    /// last unit, a tie that rounds up; half of it is <c>2^1023</c> less a quarter unit, and the half-difference
    /// rounds to <c>2^1023</c> or more exactly when the whole one rounds to infinity. Halving a bound at least 1 in
    /// size is exact, and the sum of two halves cannot overflow. A bound below 1 in size is not halved, because
    /// <c>5e-324 * 0.5</c> raises <c>underflow</c>; a pair that close to zero cannot overflow anyway, and
    /// <c>greatest</c> and <c>least</c> replace it with 1 and -1, which keeps the half-difference below the
    /// threshold. They ignore NULL too, so an absent bound leaves the condition false and the last arm NULL,
    /// as memory's <see langword="null"/> for an unbounded range; a NULL range is NULL (rule (c)), and the empty
    /// range measures 0, where <c>upper(x) - lower(x)</c> is NULL.
    /// </para>
    /// <para>
    /// The upper end of the test leaves a row another tool wrote with a <c>NaN</c> or an infinity bound, which no
    /// query can load, to PostgreSQL's own subtraction, which does not raise for one: <c>NaN</c> sorts above every
    /// number there, so it would pass the lower end alone. A constant range is folded when the query is planned,
    /// and the arm that would raise is dropped then (measured on 16 and 18).
    /// </para>
    /// <para>
    /// The length, its constants and a value it is compared with take <see cref="Float64Length"/> or
    /// <see cref="Float32Length"/>: typed literals, so a <c>float4range</c> is measured and compared in <c>real</c>,
    /// an infinity binds, and <c>NaN</c> is refused.
    /// </para>
    /// </remarks>
    private SqlExpression FloatLength<T>(
        SqlExpression         isEmpty,
        SqlExpression         lower,
        SqlExpression         upper,
        RelationalTypeMapping length
    ) where T : struct, IFloatingPointIeee754<T>, IMinMaxValue<T>
    {
        var type      = typeof(T?);
        var half      = T.One / (T.One + T.One);
        // 2^1023 or 2^127: the power of two just above half the largest value.
        var threshold = T.BitIncrement(T.MaxValue * half);
        var halves    = sqlExpressionFactory.Subtract(
            sqlExpressionFactory.Multiply(Extreme("greatest", upper, T.One), Number(half), length),
            sqlExpressionFactory.Multiply(Extreme("least", lower, -T.One), Number(half), length),
            length);

        return sqlExpressionFactory.Case(
            [
                new CaseWhenClause(isEmpty, Number(T.Zero)),
                new CaseWhenClause(
                    sqlExpressionFactory.AndAlso(
                        sqlExpressionFactory.GreaterThanOrEqual(halves, Number(threshold)),
                        sqlExpressionFactory.LessThanOrEqual(halves, Number(T.MaxValue))),
                    Number(T.PositiveInfinity))
            ],
            sqlExpressionFactory.Subtract(upper, lower, length));

        // Typed as the length, so a float4range is measured in real. FloatLengthWidening types the constants of a
        // comparison too, the two in the overflow guard among them: the guard is wrong only without both (#815).
        SqlExpression Number(T value) => sqlExpressionFactory.Constant(value, type, length);

        // greatest(bound, 1) or least(bound, -1): NULL only where the bound is, which it ignores.
        SqlExpression Extreme(string name, SqlExpression bound, T value)
            => sqlExpressionFactory.Function(
                name,
                [bound, Number(value)],
                nullable: true,
                argumentsPropagateNullability: [false, false],
                type,
                length);
    }

    /// <summary>
    /// The range set a <c>Count</c> is read from, by the type that declares the property: a set type, or
    /// <see cref="IReadOnlyCollection{T}"/> over a range type, with the instance saying which set.
    /// </summary>
    /// <remarks>
    /// A query that names the set type reads <c>DateRangeSet.Count</c>. One written in code generic over
    /// the set reads the property where the set gets it from, <c>IReadOnlyCollection&lt;DateRange&gt;.Count</c>,
    /// and until the instance was consulted that failed translation (#275). Any other collection of
    /// ranges is not a range set and is left to EF Core.
    /// </remarks>
    private static IRangeTypeDefinition? CountedSet(SqlExpression instance, Type? declaringType)
    {
        if (RangeTypeRegistry.TryGetBySetMember(declaringType, out var definition)) return definition;

        return declaringType is { IsGenericType: true }
            && declaringType.GetGenericTypeDefinition() == typeof(IReadOnlyCollection<>)
            && RangeTypeRegistry.TryGetByClrType(Unwrap(instance).Type, out definition, out var isSet) && isSet
            && declaringType.GetGenericArguments()[0] == definition.RangeClrType
                   ? definition
                   : null;
    }

    /// <summary>
    /// <c>CASE WHEN x IS NULL THEN NULL ELSE &lt;count&gt; END</c>, the count a placeholder that
    /// <see cref="MultirangeCount"/> builds once aliases are final.
    /// </summary>
    /// <remarks>
    /// <c>count(*)</c> over <c>unnest(NULL)</c> is <c>0</c>, while a <c>Count</c> over a NULL column is NULL, as
    /// a value set's <c>cardinality(NULL)</c> is and as EF Core's own members are over NULL. So the placeholder
    /// is reached only with a non-NULL multirange and is declared as never NULL and as propagating nothing,
    /// the shape of <c>NullOverNullOperand</c> (#360). EF Core folds the test away for a required column, a
    /// non-null parameter and a constant.
    /// </remarks>
    private SqlExpression RangeSetCount(SqlExpression instance, IRangeTypeDefinition definition)
    {
        var multirange = sqlExpressionFactory.ApplyTypeMapping(Unwrap(instance), definition.RangeSetTypeMapping);
        var integer    = typeMappingSource.FindMapping(typeof(int))!;

        return sqlExpressionFactory.Case(
            [new CaseWhenClause(sqlExpressionFactory.IsNull(multirange), sqlExpressionFactory.Constant(null, typeof(int?), integer))],
            sqlExpressionFactory.Function(
                MultirangeCount.Placeholder,
                [multirange],
                nullable: false,
                argumentsPropagateNullability: [false],
                typeof(int),
                integer));
    }

    /// <summary>Strips CLR-only reference conversions, so the range mapping reaches the column.</summary>
    private static SqlExpression Unwrap(SqlExpression expression)
    {
        while (expression is SqlUnaryExpression { OperatorType: ExpressionType.Convert } unary
               && unary.Type.IsAssignableFrom(unary.Operand.Type))
        {
            expression = unary.Operand;
        }

        return expression;
    }
}
