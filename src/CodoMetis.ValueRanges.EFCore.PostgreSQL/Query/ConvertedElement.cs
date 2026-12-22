using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Refuses an element operand whose value converter stores another value than the one memory compares (#1012): SQL
/// sees what the column holds, so <c>Price.Contains(r.Amount)</c> over money kept in cents tested 125 against
/// <c>[1,2)</c>, without an error.
/// </summary>
/// <remarks>
/// <para>
/// EF Core does not say whether a converter keeps the value, so it is decided in two steps. EF Core's own converters
/// between numbers, and to and from text, keep it (<see cref="BuiltIn"/>). One that stores the type the range or set
/// itself stores, the element type or the primitive a wrapper wraps, and gives back each sample value it reads
/// (<see cref="Keeps"/>) does too. That accepts <c>v =&gt; v.ToUniversalTime()</c> and a wrapper's <c>v =&gt; v.Value</c>,
/// without which no wrapper column could be compared with a set of its own type. This is the rule of 11.0.0, unchanged.
/// </para>
/// <para>
/// What that rule refuses is asked a second time (#1073): a converter that stores another type is kept where PostgreSQL
/// reads each sample it writes as the converter does, in every session (<see cref="KeepsStored"/>). Only the value is the
/// same then, not what SQL computes from it: 9 is above 10 as text, and an hour is read in the session's zone. So such a
/// column is asked about as it is, or through what hands it on (<c>??</c>, a condition, <c>max</c>), and refused under
/// anything that computes with it (<see cref="Place"/>).
/// </para>
/// <para>
/// Every part of an operand that carries the value is asked (<see cref="Carriers"/>).
/// </para>
/// <para>
/// Samples show that a converter changes values, never that it does not: one that changes only a value outside them
/// passes, and one of a plain element's own type that reads none of them is refused.
/// </para>
/// </remarks>
internal static class ConvertedElement
{
    /// <summary>The stored values a converter is asked to read, by their type. A satellite adds its own types.</summary>
    private static readonly ConcurrentDictionary<Type, object[]> Samples = new()
    {
        [typeof(short)]          = [(short)1, (short)2, (short)10, (short)250, (short)-3],
        [typeof(int)]            = [1, 2, 10, 250, 100_000, -3],
        [typeof(long)]           = [1L, 2L, 10L, 250L, 100_000L, -3L],
        [typeof(decimal)]        = [1m, 2.5m, 10m, 250m, 100_000m, -3m],
        [typeof(double)]         = [1d, 2.5d, 10d, 250d, 100_000d, -3d],
        [typeof(float)]          = [1f, 2.5f, 10f, 250f, 100_000f, -3f],
        // Four letters and "QUJD" are Base64, so a converter that decodes reads them as something else.
        [typeof(string)]         = ["a", "Ab", "abcd", "QUJD", "1", "EUR", "en-US", "user@example.com"],
        [typeof(Guid)]           = [new Guid("0f8fad5b-d9cb-469f-a165-70867728950e"), new Guid("7c9e6679-7425-40de-944b-e07fc1f90ae7")],
        [typeof(DateOnly)]       = [new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 1), new DateOnly(2024, 2, 29)],
        // A step of Split; no element is one.
        [typeof(TimeSpan)]       = [TimeSpan.FromHours(1), TimeSpan.FromSeconds(90)],
        [typeof(TimeOnly)]       = [new TimeOnly(1, 2, 3), new TimeOnly(13, 30)],
        [typeof(DateTime)]       = [new DateTime(2026, 1, 1, 1, 2, 3), new DateTime(2026, 7, 1, 13, 30, 0)],
        [typeof(DateTimeOffset)] = [new DateTimeOffset(2026, 1, 1, 1, 2, 3, TimeSpan.Zero), new DateTimeOffset(2026, 7, 1, 13, 30, 0, TimeSpan.Zero)]
    };

    /// <summary>
    /// The values a converter that stores another type is asked to write and read: numbers of several lengths, since an id
    /// may take one length only; spaces, for one that trims; a tenth of a microsecond, which PostgreSQL rounds away when it
    /// reads text; and the extremes, which a range or set stores as infinity while Npgsql's infinity conversions are on.
    /// A type that is not here is refused: a <c>double</c> or a <c>float</c>, whose digits PostgreSQL and .NET cut
    /// differently, and NodaTime's, whose extremes the BCL's types do not have.
    /// </summary>
    private static readonly Dictionary<Type, object[]> StoredSamples = new()
    {
        [typeof(short)]          = [(short)1, (short)2, (short)10, (short)250, (short)12_345, (short)-3, short.MaxValue],
        [typeof(int)]            = [1, 2, 10, 250, 12_345, 100_000, 1_234_567, 12_345_678, -3, int.MaxValue],
        [typeof(long)]           = [1L, 2L, 10L, 250L, 12_345L, 100_000L, 1_234_567L, 12_345_678L, -3L, long.MaxValue],
        [typeof(decimal)]        = [1m, 2.5m, 10m, 250m, 100_000m, -3m, 0.1m, 1_234_567m, 1.255m, 0.125m, 12_345_678_901_234.56m],
        [typeof(string)]         = ["a", "Ab", "abcd", "QUJD", "1", "EUR", "en-US", "user@example.com", " ab", "ab "],
        [typeof(Guid)]           = [new Guid("0f8fad5b-d9cb-469f-a165-70867728950e"), new Guid("7c9e6679-7425-40de-944b-e07fc1f90ae7"), new Guid("019b76da-a800-7000-8000-000000000001")],
        [typeof(DateOnly)]       = [new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 1), new DateOnly(2024, 2, 29), DateOnly.MinValue, DateOnly.MaxValue],
        [typeof(TimeOnly)]       = [new TimeOnly(1, 2, 3), new TimeOnly(13, 30), new TimeOnly(13, 30, 5, 250), new TimeOnly(13, 30, 5, 250).Add(TimeSpan.FromTicks(4))],
        [typeof(DateTime)]       = [new DateTime(2026, 1, 1, 1, 2, 3), new DateTime(2026, 7, 1, 13, 30, 0), new DateTime(2026, 7, 1, 13, 30, 5, 250), new DateTime(2026, 7, 1, 13, 30, 5, 250).AddTicks(4), DateTime.MinValue, DateTime.MaxValue],
        [typeof(DateTimeOffset)] = [new DateTimeOffset(2026, 1, 1, 1, 2, 3, TimeSpan.Zero), new DateTimeOffset(2026, 7, 1, 13, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 7, 1, 13, 30, 5, 250, TimeSpan.Zero), new DateTimeOffset(2026, 7, 1, 13, 30, 5, 250, TimeSpan.Zero).AddTicks(4), DateTimeOffset.MinValue, DateTimeOffset.MaxValue]
    };

    private static readonly HashSet<Type> ValueKeeping =
    [
        typeof(CastingConverter<,>),
        typeof(EnumToNumberConverter<,>),
        typeof(NumberToStringConverter<>),
        typeof(GuidToStringConverter),
        typeof(StringToGuidConverter),
        typeof(DateOnlyToStringConverter),
        typeof(TimeOnlyToStringConverter),
        typeof(DateTimeToStringConverter),
        typeof(DateTimeOffsetToStringConverter)
    ];

    /// <summary>Adds sample values of types this package does not reference. Called before any query is translated.</summary>
    public static void RegisterSamples<T>(params T[] values) where T : notnull
    {
        Samples[typeof(T)] = [.. values.Cast<object>()];
    }

    /// <summary>
    /// <paramref name="operand"/>, or an <see cref="InvalidOperationException"/> naming the column whose converter
    /// changes the value. <paramref name="element"/> is the mapping the range or set holds an element with.
    /// </summary>
    public static SqlExpression Require(SqlExpression operand, RelationalTypeMapping? element)
    {
        new Carriers(operand, element).Visit(operand);
        return operand;
    }

    /// <summary>
    /// <see cref="Require"/>, and where a converter that stores another type is kept, the operand cast to the element's own:
    /// PostgreSQL has no <c>daterange @&gt; text</c>. The samples showed that it reads the stored value as the converter does
    /// in every session. A timestamp of the other kind is left to <see cref="TimestampAtUtc"/>, since a cast reads the
    /// session's time zone. An operand 11.0.0 answers keeps its SQL.
    /// </summary>
    /// <remarks>
    /// <paramref name="written"/> is the operand as the query has it, before the translator took the casts off that change no
    /// .NET type: <c>ToLocalTime()</c> is one, and it computes.
    /// </remarks>
    public static SqlExpression Operand(SqlExpression operand, SqlExpression written, RelationalTypeMapping? element, ISqlExpressionFactory sql)
    {
        var carriers = new Carriers(operand, element);
        carriers.Visit(written);
        return element is not null && carriers.StoredAsAnother && operand.TypeMapping is { Converter: not null } held && !IsOwn(held)
            && !held.StoreTypeNameBase.Equals(element.StoreTypeNameBase, StringComparison.OrdinalIgnoreCase)
            && !(IsTimestamp(held.StoreType) && IsTimestamp(element.StoreType))
                   ? sql.Convert(operand, operand.Type, element)
                   : operand;
    }

    /// <summary>
    /// A year <c>make_date</c> takes, as an integer: it takes none that a converter keeps as text or as a wider number. Only a
    /// column is cast: what is computed from one is computed in the stored type, <c>9 / 2</c> as 4.5, and fails in the database
    /// as before.
    /// </summary>
    public static SqlExpression Year(SqlExpression number, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
        => Argument(number, sql, typeMappingSource, always: true);

    /// <summary>
    /// A step <c>generate_series</c> takes. One 11.0.0 answers keeps its SQL, such as an <c>int</c> kept as a <c>decimal</c>: cast
    /// to an integer it is planned another way over a range the query captured, and PostgreSQL 16 raises there. Text is cast,
    /// which <c>generate_series</c> never took, and so is a column only the second question keeps.
    /// </summary>
    public static SqlExpression Step(SqlExpression number, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
        => Argument(number, sql, typeMappingSource, always: false);

    private static SqlExpression Argument(SqlExpression number, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource, bool always)
    {
        var carriers = new Carriers(number, null);
        carriers.Visit(number);
        var checkedNumber = sql.ApplyDefaultTypeMapping(number);
        return checkedNumber is ColumnExpression or JsonScalarExpression
            && checkedNumber.TypeMapping is { Converter: { } converter } held
            && (always || carriers.StoredAsAnother || Underlying(converter.ProviderClrType) == typeof(string))
            && typeMappingSource.FindMapping(Underlying(number.Type)) is { } plain && held.StoreType != plain.StoreType
                   ? sql.Convert(checkedNumber, number.Type, plain)
                   : checkedNumber;
    }

    /// <summary>
    /// Checks every part of an operand that carries its value: EF Core gives a sum, a <c>CASE</c> or a function the mapping
    /// of its first operand and a cast one without a converter, so <c>r.Zero + r.Scaled</c> shows nothing from the outside.
    /// </summary>
    private sealed class Carriers(SqlExpression operand, RelationalTypeMapping? element) : ExpressionVisitor
    {
        private Place _place = new(null, Computed: false, Ordered: false);

        /// <summary>
        /// Whether the range or set holds moments. Npgsql answers <c>UtcDateTime</c> of a moment with the moment itself, so one can
        /// stand beside a set of clock times, which reads it in the session's zone.
        /// </summary>
        private readonly bool _ofMoments = element is not null && Underlying(element.Converter?.ProviderClrType ?? element.ClrType) == typeof(DateTimeOffset);

        /// <summary>Whether a part was kept that the rule of 11.0.0 refuses.</summary>
        public bool StoredAsAnother { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            // A test picks a value and is not one; EF Core compares its converted column by what it stores.
            if (node is SqlExpression sql)
            {
                if (Underlying(sql.Type) == typeof(bool)) return node;
                StoredAsAnother |= Check(sql, Underlying(sql.Type) == Underlying(operand.Type) ? element : null, _place, operand);
            }

            var outer = _place;
            if (node is SqlExpression reader)
                _place = HandsOn(reader)
                             ? _place with { Ordered = _place.Ordered || reader is SqlFunctionExpression { Name: "max" or "min" or "GREATEST" or "LEAST" } }
                             : new Place(reader, _place.Computed || !(_ofMoments && ReadsAsMoment(reader)), Ordered: false);
            var visited = Parts(node);
            _place = outer;
            return visited;
        }

        private static bool HandsOn(SqlExpression node)
            => node is CaseExpression or ScalarSubqueryExpression or SqlFunctionExpression { Name: "COALESCE" or "max" or "min" or "GREATEST" or "LEAST" }
            || node is SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast
               && (cast.Type == typeof(object) || Underlying(cast.Type) == Underlying(cast.Operand.Type) && !ChangesTheClock(cast));

        /// <summary>
        /// <c>ToLocalTime()</c> and <c>ToUniversalTime()</c> are casts of a <c>DateTime</c> to another store type, which read the
        /// session's zone. A cast of another type to the same one only lifts it to a nullable, as a factory's argument.
        /// </summary>
        private static bool ChangesTheClock(SqlUnaryExpression cast)
            => Underlying(cast.Type) == typeof(DateTime) && cast.TypeMapping is { } to && cast.Operand.TypeMapping is { } from && to.StoreType != from.StoreType;

        private Expression? Parts(Expression? node)
            => node switch
            {
                // How many rows there are does not depend on what a column holds, nor does a position in an array that EF
                // Core converts with it, nor what an aggregate orders by.
                SqlFunctionExpression { Name: "count" or "array_position" } or OrderingExpression => node,
                // A function the consumer mapped is SQL of their own, written for what the column stores.
                SqlFunctionExpression { IsBuiltIn: false } => node,
                // Of a subquery the projected value, and the order that picks its row; its filter and joins are EF Core's own.
                ScalarSubqueryExpression { Subquery: var select } => Projected(select, node),
                CaseExpression picked                              => Picked(picked),
                _                                                  => base.Visit(node)
            };

        private Expression Projected(SelectExpression select, Expression node)
        {
            // First() after OrderByDescending picks the row as max does: by what the column stores.
            if (KeepsAnother(() => { foreach (var projection in select.Projection) Visit(projection.Expression); }) && (select.Limit is not null || select.Offset is not null))
                foreach (var ordering in select.Orderings) Ordered(ordering.Expression);

            return node;
        }

        private Expression Picked(CaseExpression picked)
        {
            // A test is EF Core's own, as in a filter, except where it orders the columns it picks from: 9 above 10.
            if (KeepsAnother(() => base.Visit(picked)))
                foreach (var test in picked.WhenClauses.Select(when => when.Test))
                    new Comparisons(Ordered).Visit(test);
            return picked;
        }

        /// <summary>Whether <paramref name="visit"/> meets a part that only the second question keeps.</summary>
        private bool KeepsAnother(Action visit)
        {
            var outer = StoredAsAnother;
            StoredAsAnother = false;
            visit();
            var found = StoredAsAnother;
            StoredAsAnother |= outer;
            return found;
        }

        private void Ordered(Expression value)
        {
            var outer = _place;
            _place = new Place(null, Computed: false, Ordered: true);
            Visit(value);
            _place = outer;
        }
    }

    /// <summary>Hands on both sides of every comparison by order in a test.</summary>
    private sealed class Comparisons(Action<Expression> ordered) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
        {
            if (node is SqlBinaryExpression { OperatorType: ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual } comparison)
            {
                ordered(comparison.Left);
                ordered(comparison.Right);
            }

            return base.Visit(node);
        }
    }

    /// <summary>
    /// Where a part of an operand stands: the SQL that reads it, past what hands a value on as it is, null for the operand
    /// itself; whether anything on the way computes with it; and whether it is ordered, by <c>max</c> or <c>GREATEST</c>.
    /// </summary>
    private readonly record struct Place(SqlExpression? Reader, bool Computed, bool Ordered);

    /// <summary>A <c>DateTime</c> held as <c>timestamptz</c> and read as the <c>DateTimeOffset</c> it is, which computes nothing.</summary>
    private static bool ReadsAsMoment(SqlExpression node)
        => node is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var moment } cast
        && Underlying(cast.Type) == typeof(DateTimeOffset) && Underlying(moment.Type) == typeof(DateTime)
        && moment.TypeMapping is { } held && IsZoned(held.StoreType);

    /// <summary>Refuses a part that changes the value; whether it is kept by the second question alone.</summary>
    private static bool Check(SqlExpression operand, RelationalTypeMapping? element, Place place, SqlExpression whole)
    {
        if (operand.TypeMapping is not { Converter: { } converter } mapping || IsOwn(mapping) || BuiltIn(converter)) return false;

        // Behind a cast or a function a part has a type of its own: a wrapper's, or a range's whose bound is read, says
        // nothing here that the samples could be compared with.
        var model = Underlying(converter.ModelClrType);
        if (element is null && !(model.IsEnum && IsNumber(Underlying(converter.ProviderClrType))) && !Samples.ContainsKey(model)) return false;
        if (Keeps(converter, element)) return false;

        // EF Core writes a constant or a parameter beside a converted part through the part's converter: r.Whole ?? 1.5m gives 1.
        var moment = !place.Computed && place.Reader is { } reader && ReadsAsMoment(reader) && model == typeof(DateTime);
        if (!KeepsStored(mapping, converter, element, moment) || operand is SqlConstantExpression or SqlParameterExpression && !ReturnsBeside(operand, converter, model))
            Refuse(operand, converter, whole, computed: false);

        // The value is the same, what SQL computes from it is not, whatever computes it; as text 9 is above 10.
        if (place.Computed || place.Ordered && (Compared(converter, element) == typeof(string) || Underlying(converter.ProviderClrType) == typeof(string)))
            Refuse(operand, converter, whole, computed: true);
        return true;
    }

    private static void Refuse(SqlExpression operand, ValueConverter converter, SqlExpression whole, bool computed)
    {
        var column = $"{Name(operand is SqlConstantExpression or SqlParameterExpression ? whole : operand, converter)} is stored through a value converter from {converter.ModelClrType.Name} to {converter.ProviderClrType.Name}";
        throw new InvalidOperationException(
            computed
          ? column + ", and the query computes with it: a part, a sum, its text or an order. The database would compute with what the column stores, "
          + "where memory computes with what the converter reads, and answer differently without an error. Ask about the column itself, read the rows "
          + "and ask the question in memory, or store the column without that converter (#1073)."
          : column + " that "
          + "changes the value, or that cannot be shown to keep it. The database would compare what the column stores, where memory compares "
          + "what the converter reads, and answer differently without an error. Read the rows and ask the question in memory, or store the "
          + "column without that converter (#1012).");
    }

    /// <summary>The type PostgreSQL compares a value as: what the range or set stores, a wrapper's primitive.</summary>
    private static Type Compared(ValueConverter converter, RelationalTypeMapping? element)
        => Underlying(element?.Converter?.ProviderClrType ?? element?.ClrType ?? converter.ModelClrType);

    /// <summary>Whether a constant, or every value a parameter may hold, is the same once the converter has written and read it.</summary>
    private static bool ReturnsBeside(SqlExpression value, ValueConverter converter, Type model)
    {
        return value is SqlConstantExpression { Value: var constant }
                   ? constant is null || Returns(constant)
                   : StoredSamples.TryGetValue(model, out var values) && values.All(Returns);

        bool Returns(object sample)
        {
            try { return converter.ConvertFromProvider(converter.ConvertToProvider(sample)) is { } read && read.Equals(sample); }
            catch (Exception) { return value is SqlParameterExpression; } // One it does not take cannot be the parameter.
        }
    }

    /// <summary>Whether the library itself made <paramref name="mapping"/>: its converter writes what a range or set stores.</summary>
    internal static bool IsOwn(RelationalTypeMapping mapping)
        => mapping.GetType().Assembly.GetName().Name?.StartsWith("CodoMetis.ValueRanges.", StringComparison.Ordinal) == true
        && !FiniteFloatSql.IsComposed(mapping.Converter);

    /// <summary>One of EF Core's own converters that keep the value, or one derived from it, as to set other mapping hints.</summary>
    private static bool BuiltIn(ValueConverter converter)
    {
        for (var type = converter.GetType(); type is not null; type = type.BaseType)
        {
            var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
            if (ValueKeeping.Contains(definition)) return true;

            // PostgreSQL prints a whole number and a numeric as .NET does, and a float not always.
            if (definition == typeof(StringToNumberConverter<>))
                return Underlying(converter.ProviderClrType) is var number && number != typeof(double) && number != typeof(float);
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="converter"/> stores the type an element is stored as and reads each sample as itself, seen
    /// through the library's own converter where the element is not its own primitive (a wrapper, a <c>YearMonth</c>).
    /// </summary>
    private static bool Keeps(ValueConverter converter, RelationalTypeMapping? element)
    {
        var own    = element?.Converter;
        var stored = Underlying(converter.ProviderClrType);
        var model  = Underlying(converter.ModelClrType);

        // HasConversion<uint>() is two of EF Core's casts in one converter that names neither, and an enum is read as its
        // number: both are compared as numbers, over samples that fit the smallest type. An enum's are its own values,
        // since a converter may take no other.
        if (own is null && IsNumber(stored) && model.IsEnum)
            return Enum.GetValuesAsUnderlyingType(model).Cast<object>().Take(16).All(number => ReadsNumber(converter, stored, number));
        if (IsNumber(stored) && IsNumber(model) && FiniteFloatSql.IsComposed(converter))
            return SmallNumbers.All(number => ReadsNumber(converter, stored, number));

        if (stored != Underlying(own?.ProviderClrType ?? element?.ClrType ?? converter.ModelClrType)) return false;

        if (!Samples.TryGetValue(stored, out var samples)) return true;

        var read = false;
        foreach (var sample in samples)
        {
            object? back;
            try
            {
                // A value the library itself does not keep, such as a day that is not the first of its month, says nothing.
                if (own is not null && !sample.Equals(own.ConvertToProvider(own.ConvertFromProvider(sample)))) continue;
                var loaded = converter.ConvertFromProvider(sample);
                back = own is null ? loaded : own.ConvertToProvider(loaded);
            }
            catch (Exception)
            {
                continue; // The converter, or the type it makes, does not take this value.
            }

            if (!sample.Equals(back)) return false;
            read = true;
        }

        // A wrapper may reject every sample. A plain element has nothing to reject: a converter that reads none decodes.
        return read || model != stored;
    }

    /// <summary>
    /// Whether each sample that <paramref name="converter"/> writes is read by PostgreSQL as the converter reads it, seen
    /// through the library's own converter where the element is not its own primitive (a wrapper).
    /// </summary>
    /// <remarks>
    /// A <c>DateTime</c> held as <c>timestamptz</c> that the query reads as a <c>DateTimeOffset</c> (<paramref name="instant"/>)
    /// is compared as the moment it is: <c>v =&gt; v.ToLocalTime()</c> gives another clock time of the same one.
    /// </remarks>
    private static bool KeepsStored(RelationalTypeMapping mapping, ValueConverter converter, RelationalTypeMapping? element, bool instant)
    {
        var own = element?.Converter;
        if (!StoredSamples.TryGetValue(Compared(converter, element), out var samples)) return false;

        // Written first: what a column holds went through the converter, so one that lower-cases both ways keeps the value.
        var read = false;
        foreach (var sample in samples)
        {
            object? value, written;
            try
            {
                var loaded = own is null ? sample : own.ConvertFromProvider(sample);
                value   = Bound(own is null ? sample : own.ConvertToProvider(loaded));
                written = Bound(converter.ConvertToProvider(loaded));
            }
            catch (Exception)
            {
                continue; // The converter, or the type it makes, does not take this value.
            }

            if (value is null || written is null) continue;
            if (Reads(written) is not { } same) continue;
            if (!same) return false;
            read = true;
        }

        // One that takes no sample, or reads none it writes, is not known to keep the value.
        return read;

        // Whether PostgreSQL reads the stored value as the converter does; null where the converter does not take it.
        bool? Reads(object value)
        {
            object? back;
            // A moment's extreme is infinity, which no clock time of another zone is: it says nothing here.
            if (instant && Extreme(value) is not null) return null;
            if (value is DateTime clock && IsZoned(mapping.StoreType)) value = DateTime.SpecifyKind(clock, DateTimeKind.Utc); // As Npgsql reads it.
            try
            {
                back = converter.ConvertFromProvider(value);

                // Text keeps a tenth of a microsecond that PostgreSQL rounds away, and memory compares it.
                if (value is string && Extreme(back) is null && Ticks(back) % 10 != 0) return false;
                if (own is not null) back = own.ConvertToProvider(back);
            }
            catch (Exception)
            {
                return null;
            }

            if (instant && value is DateTime utc && back is DateTime local) return new DateTimeOffset(utc) == new DateTimeOffset(local);
            return back is not null && Same(value, back, mapping.StoreType);
        }
    }

    /// <summary>
    /// Whether PostgreSQL reads <paramref name="stored"/>, from a column of <paramref name="storeType"/>, as
    /// <paramref name="element"/>, in every session. A pair of types it reads by the session's <c>DateStyle</c> or
    /// <c>TimeZone</c>, or not at all, is never the same.
    /// </summary>
    private static bool Same(object stored, object element, string storeType)
    {
        // Npgsql writes a date or a moment at an extreme as infinity, which no finite value or text is.
        if (StoreTemporal.InfinityConversions && (Extreme(stored) ?? Extreme(element)) is not null) return Extreme(stored) == Extreme(element);

        return (stored, element) switch
        {
            // char(n) is padded, and loses the padding where it is compared as text.
            (string text, string value) when storeType.StartsWith("char", StringComparison.OrdinalIgnoreCase)
                                          && !storeType.StartsWith("character varying", StringComparison.OrdinalIgnoreCase)
                => text.TrimEnd(' ') == value,
            _ when stored.GetType() == element.GetType()
                => stored.Equals(element),
            _ when IsExact(stored) && IsExact(element)
                => Convert.ToDecimal(stored, CultureInfo.InvariantCulture) == Convert.ToDecimal(element, CultureInfo.InvariantCulture),
            (string text, _) when IsExact(element)
                => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                && number == Convert.ToDecimal(element, CultureInfo.InvariantCulture),
            (string text, Guid id)               => Guid.TryParse(text, out var parsed) && parsed == id,
            (string text, DateOnly day)          => Exact(text, DateFormats) is { } read && read.DateTime == day.ToDateTime(default),
            // PostgreSQL reads text to the microsecond, rounding a seventh digit away.
            (string text, TimeOnly time)         => TimeOnly.TryParseExact(text, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var read) && Microseconds(read.Ticks) == time.Ticks,
            (string text, DateTime moment)       => Exact(text, [.. DateFormats, .. MomentFormats]) is { } read && Microseconds(read.DateTime.Ticks) == moment.Ticks,
            (string text, DateTimeOffset moment) => Exact(text, ZonedFormats) is { } read && Microseconds(read.UtcTicks) == moment.UtcTicks,
            // A set compares the two as timestamps in places, so the day is the same at midnight only.
            (DateTime moment, DateOnly day)      => !IsZoned(storeType) && (storeType.Equals("date", StringComparison.OrdinalIgnoreCase) ? moment.Date : moment) == day.ToDateTime(default),
            (TimeSpan span, TimeOnly time)       => span == time.ToTimeSpan(),
            (DateTime moment, DateTimeOffset at) => IsZoned(storeType) && new DateTimeOffset(moment.Ticks, TimeSpan.Zero) == at,
            _                                    => false
        };
    }

    /// <summary>A number both sides hold exactly. A <c>double</c> is not: PostgreSQL casts one to 15 digits.</summary>
    private static bool IsExact(object value) => Type.GetTypeCode(value.GetType()) is >= TypeCode.SByte and <= TypeCode.UInt64 or TypeCode.Decimal;

    /// <summary>A time as Npgsql binds it, cut to the microsecond; text and any other value as they are.</summary>
    private static object? Bound(object? value)
        => value switch
        {
            DateTime moment       => StoreTemporal.Truncate(moment),
            DateTimeOffset moment => StoreTemporal.InfinityConversions && (moment == DateTimeOffset.MinValue || moment == DateTimeOffset.MaxValue) ? moment : new DateTimeOffset(StoreTemporal.TruncateTicks(moment.UtcTicks) + moment.Offset.Ticks, moment.Offset),
            TimeOnly time         => StoreTemporal.Truncate(time),
            TimeSpan span         => TimeSpan.FromTicks(span.Ticks / 10 * 10),
            _                     => value
        };

    private static long Ticks(object? value)
        => value switch
        {
            DateTime moment       => moment.Ticks,
            DateTimeOffset moment => moment.UtcTicks,
            TimeOnly time         => time.Ticks,
            _                     => 0
        };

    /// <summary>-1 or 1 for a date or a moment at its type's lower or upper extreme, or text PostgreSQL reads as one; null for any other value.</summary>
    private static int? Extreme(object? value)
        => value switch
        {
            DateOnly day when day == DateOnly.MinValue                     => -1,
            DateOnly day when day == DateOnly.MaxValue                     => 1,
            DateTime moment when moment == DateTime.MinValue               => -1,
            DateTime moment when moment == DateTime.MaxValue               => 1,
            DateTimeOffset moment when moment == DateTimeOffset.MinValue   => -1,
            DateTimeOffset moment when moment == DateTimeOffset.MaxValue   => 1,
            "-infinity"                                                    => -1,
            "infinity"                                                     => 1,
            _                                                              => null
        };

    /// <summary>Ticks rounded to whole microseconds, half to even, as PostgreSQL reads a time from text.</summary>
    private static long Microseconds(long ticks)
    {
        var whole = Math.DivRem(ticks, 10, out var rest);
        return (rest > 5 || rest == 5 && whole % 2 != 0 ? whole + 1 : whole) * 10;
    }

    private static bool IsTimestamp(string storeType) => storeType.StartsWith("timestamp", StringComparison.OrdinalIgnoreCase);

    private static bool IsZoned(string storeType)
        => storeType.StartsWith("timestamptz", StringComparison.OrdinalIgnoreCase)
        || storeType.StartsWith("timestamp", StringComparison.OrdinalIgnoreCase) && storeType.Contains("with time zone", StringComparison.OrdinalIgnoreCase);

    // ISO 8601, which PostgreSQL reads alike under every DateStyle; a moment of timestamptz needs its offset.
    private static readonly string[] DateFormats   = ["yyyy-MM-dd", "yyyyMMdd"];
    private static readonly string[] TimeFormats   = ["HH:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF"];
    private static readonly string[] MomentFormats = ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss.FFFFFFF"];
    private static readonly string[] ZonedFormats  = [.. MomentFormats.SelectMany(format => new[] { format + "zzz", format + "zz", format + "'Z'" })];

    private static DateTimeOffset? Exact(string text, string[] formats)
        => DateTimeOffset.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var read) ? read : null;

    private static readonly int[] SmallNumbers = [1, 2, 10, 100];

    private static bool ReadsNumber(ValueConverter converter, Type stored, object number)
    {
        try
        {
            var loaded = converter.ConvertFromProvider(Convert.ChangeType(number, stored, CultureInfo.InvariantCulture));
            return loaded is not null && Convert.ToDecimal(loaded, CultureInfo.InvariantCulture) == Convert.ToDecimal(number, CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsNumber(Type type) => !type.IsEnum && Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal;

    private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static string Name(SqlExpression operand, ValueConverter converter)
    {
        var finder = new StoredNameFinder(converter);
        finder.Visit(operand);
        return finder.Found is { } name ? $"The column '{name}'" : "An operand";
    }

    /// <summary>The first column, or property of a JSON document, an operand reads through <paramref name="converter"/>.</summary>
    private sealed class StoredNameFinder(ValueConverter converter) : ExpressionVisitor
    {
        public string? Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            if (Found is not null) return node;
            Found = node switch
            {
                SqlExpression { TypeMapping.Converter: var other } when other != converter => null,
                ColumnExpression column                                                   => column.Name,
                JsonScalarExpression { Path: [.., { PropertyName: { } name }] }           => name,
                _                                                                         => null
            };
            return Found is null ? base.Visit(node) : node;
        }
    }
}
