using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;
using Npgsql.EntityFrameworkCore.PostgreSQL.Storage.Internal.Mapping;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// PgBinaryExpression is Npgsql-internal (EF1001): it is the node Npgsql builds for && and @>, which the test of a
// range that starts after the last day needs (#852), and nothing public builds them. NpgsqlMultirangeTypeMapping is
// too: it is what tells a multirange from an array of ranges, which the same list of ranges is written as (#975).
#pragma warning disable EF1001

/// <summary>
/// Refuses an <c>ExecuteUpdate</c> that writes a date range PostgreSQL would store unreadable, as
/// <see cref="ValueRangesSaveChangesInterceptor"/> refuses it at <c>SaveChanges</c> (#627, #710).
/// </summary>
/// <remarks>
/// <para>
/// With <c>Npgsql.DisableDateTimeInfinityConversions</c> set, <c>[x, 9999-12-31]</c> is stored as
/// <c>[x, 10000-01-01)</c>, which no date type holds. <c>ExecuteUpdate</c> never passes through the change
/// tracker, so without this the row was written without an error and never loaded again.
/// </para>
/// <para>
/// <b>Before the statement runs</b>, every range constant and range parameter in a setter's value that is written
/// as it is gets checked, a value of the consumer's own type that a converter stores as a date range included, as the
/// converter writes it (#910), wherever it stands: the setter's whole value, a result of a <c>CASE</c>, an operand of a
/// union or a merge (<c>r.Days.Union(range)</c>), the left operand of a difference, a subquery's projection, and the
/// value a setter of a property inside a JSON column hands to <c>to_jsonb</c> (#731). The setter is visited as a whole
/// (#828): it was a list of the node kinds such a value may sit under, and a kind that was not on it was let through
/// unread. Left out is what can't reach the value written (#877): a predicate, a <c>CASE</c> condition or a
/// subquery's <c>WHERE</c>, whose result is a boolean; anything under a number or a date made of it, such as the
/// <c>Count</c> of a union; both operands of an intersection, which holds no day its other operand lacks; and what a
/// difference takes away. <c>r.Days.Except(range)</c> and <c>r.Day.Intersect(range)</c> with a last-day range are
/// written and load. A value computed from such an operand that does end past the last day is still refused, by the
/// test when the statement runs. For a parameter that is checked the value is read, so the statement is not cached and
/// each execution checks its own value.
/// </para>
/// <para>
/// <b>When the statement runs</b>, the value written into a date range or range set column is tested once more,
/// <c>CASE WHEN upper(v) &gt; '9999-12-31' OR (v &amp;&amp; '(9999-12-31,)' AND NOT v @&gt; '9999-12-31') THEN
/// (message || v)::daterange ELSE v END</c>: a range built in SQL from other columns holds no constant to read, and
/// PostgreSQL has canonicalized it by then, so an inclusive last day shows as an upper bound past it. A range that
/// starts after the last day, <c>[10000-01-01,)</c>, has no upper bound, so <c>upper</c> is NULL and only the second
/// test sees it (#852); <c>lower</c> would not do for a range set, whose lower bound is that of its first range, as
/// in <c>{[a,b),[10000-01-01,)}</c>. The cast fails (<c>22P02</c>) and carries the message. The same test
/// goes around the range a setter of a property inside a JSON column hands to <c>to_jsonb</c>, which would render
/// <c>10000-01-01</c> into the document.
/// </para>
/// <para>
/// <c>to_jsonb</c> renders the range as the server canonicalized it, so the document holds <c>10000-01-01</c> as
/// the column would; <c>SaveChanges</c> writes the library's own literal into a document and is not refused there.
/// </para>
/// <para>
/// <b>With the conversions on</b> (#939) the last day of a value sent is <c>infinity</c>, so nothing is read before
/// the statement runs. A date the statement computes is not sent: <c>r.Last + 1</c> is the real 9999-12-31, and an
/// inclusive end on it is stored as <c>10000-01-01)</c> as with the conversions off. So the test when the statement
/// runs is there in both modes. With them on it is <c>v &amp;&amp; '[9999-12-31,infinity)' AND NOT v @&gt;
/// '[9999-12-31,infinity)'</c>: a range that holds a date from the last day on without holding all of them up to
/// <c>infinity</c> has a bound past the last day. It passes what Npgsql writes, <c>[x,infinity]</c>,
/// <c>[x,infinity)</c>, <c>[infinity,)</c> and <c>[infinity,infinity]</c>, and an open end, and refuses
/// <c>[x,10000-01-01)</c> also in a range set whose last range is <c>[infinity,infinity]</c>, where <c>upper</c> is
/// <c>infinity</c>.
/// </para>
/// </remarks>
internal static class LastDateUpdateRefusal
{
    /// <summary>
    /// <paramref name="expression"/> after refusing a setter that holds an unreadable range, with every value it
    /// writes into a date range or range set column raising where it would end past the last day.
    /// </summary>
    public static Expression Check(Expression expression, ParametersCacheDecorator parameters)
    {
        if (!LastDateRefusal.AnyTestedInSql || expression is not UpdateExpression update)
            return expression;

        // A value sent is read only with the conversions off: with them on its last day is sent as infinity (#939).
        if (LastDateRefusal.Any)
        {
            var written = new Written(parameters);
            foreach (var setter in update.ColumnValueSetters)
                written.Visit(setter.Value);
        }

        var tables  = FiniteFloatSql.TablesOf(update);
        var setters = update.ColumnValueSetters
                            .Select(setter => setter.Value is { } value && (SqlExpression)new Serialized(setter.Column, tables).Visit(value) is var visited
                                                  ? setter with { Value = JsonDocumentCopy.Whole(setter.Column, visited, (document, overwritten) => Documented(setter.Column, [], document, overwritten)) ?? Tested(visited) }
                                                  : setter)
                            .ToList();
        return setters.SequenceEqual(update.ColumnValueSetters) ? update : update.Update(update.SelectExpression, setters);
    }

    /// <summary>
    /// Checks every range constant and range parameter a setter's value holds where it is written as it is: outside a
    /// predicate, outside a number or a date, outside an intersection and outside what a difference takes away.
    /// </summary>
    private sealed class Written(ParametersCacheDecorator parameters) : ExpressionVisitor
    {
        // Under a node that doesn't hand the value on (#877). What is computed from it there is tested when the
        // statement runs, and refused there if it ends past the last day.
        private bool _consumed;

        public override Expression? Visit(Expression? node)
            => node switch
            {
                SqlExpression { Type: var type } when (Nullable.GetUnderlyingType(type) ?? type) == typeof(bool) => node,
                // A range of the library is a class: a value-typed node is a number or a date made of one, such as Count,
                // unless its mapping writes a date range, as a struct of the consumer's own converted to one, or Npgsql's
                // NpgsqlRange<DateOnly>, does (#910).
                SqlExpression { Type.IsValueType: true } value when !_consumed && !ReadsEarly(value) => Consumed(node),
                _ => base.Visit(node)
            };

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                // Only a value the column holds as the range's own store type: a converter to text writes the library's
                // text, which PostgreSQL never moves past the last day, and the row loads (#896), as Tested decides.
                case SqlConstantExpression { Value: { } constant } held:
                    if (!_consumed && HeldAsARange(held))
                        LastDateRefusal.Check(Converted(held, constant));
                    return node;

                case SqlParameterExpression parameter when !_consumed && (RangeTypeRegistry.TryGetByClrType(parameter.Type, out _, out _) || ReadsEarly(parameter)) && HeldAsARange(parameter):
                    // By the name the value is recorded under: EF Core renames a parameter it binds under two mappings,
                    // as one value set into a text and a daterange column, and the second name has no value (#896).
                    LastDateRefusal.Check(Converted(parameter, parameters.GetAndDisableCaching().GetValueOrDefault(parameter.InvariantName)));
                    return node;

                // An intersection holds no day its other operand lacks, and a difference none of what it takes away.
                case PgBinaryExpression { OperatorType: PgExpressionType.RangeIntersect } intersection:
                    Consumed(intersection.Left);
                    Consumed(intersection.Right);
                    return node;

                case PgBinaryExpression { OperatorType: PgExpressionType.RangeExcept } difference:
                    Visit(difference.Left);
                    Consumed(difference.Right);
                    return node;

                default:
                    return base.VisitExtension(node);
            }
        }

        private static bool HeldAsARange(SqlExpression value)
            => !RangeTypeRegistry.TryGetByClrType(value.Type, out var definition, out var isSet)
            || FiniteFloatSql.HeldAs(value, isSet ? definition.MultirangeStoreType : definition.RangeStoreType);

        /// <summary>
        /// What <paramref name="value"/> is read as: a value of a type of the consumer's own that its mapping's converter
        /// stores as a date range or range set is read as the converter writes it, as <c>SaveChanges</c> reads it (#910).
        /// A range or range set of the library is read as it is, and a type converted to one as that range, so the
        /// refusal quotes the library's own literal, <c>[2026-01-01,9999-12-31]</c>, not Npgsql's range the library's
        /// mapping hands on. A converter that throws is left to throw where EF Core runs it, as there.
        /// </summary>
        private static object? Converted(SqlExpression held, object? value)
        {
            if (value is null
             || RangeTypeRegistry.TryGetByClrType(Nullable.GetUnderlyingType(held.Type) ?? held.Type, out _, out _)
             || held.TypeMapping is not { Converter: { } converter } mapping
             || !LastDateRefusal.Reads(converter.ProviderClrType))
                return value;
            try
            {
                var provider = converter.ConvertToProvider(value);

                // EF Core composes the consumer's converter with the library mapping's own: read the provider value back
                // through the library's half, to the range the consumer's converter wrote.
                return FiniteFloatSql.StoredType(mapping) is { } stored
                    && FiniteFloatSql.PassesThrough(converter, stored)
                    && RangeTypeRegistry.TryGetByClrType(stored, out var definition, out var isSet)
                    && (isSet ? definition.RangeSetTypeMapping : definition.RangeTypeMapping).Converter is { } library
                        ? library.ConvertFromProvider(provider)
                        : provider;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private Expression Consumed(Expression node)
        {
            var outer = _consumed;
            _consumed = true;
            base.Visit(node);
            _consumed = outer;
            return node;
        }
    }

    /// <summary>Tests the range a setter serializes into a JSON document, <c>to_jsonb(range)</c>, as one written to a column.</summary>
    private sealed class Serialized(ColumnExpression target, IReadOnlyDictionary<string, List<TableExpressionBase>> tables) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node switch
            {
                SqlFunctionExpression { Name: "to_jsonb" or "to_json", Arguments: [var range] } function when Tested(range) is var tested && !ReferenceEquals(tested, range)
                    => function.Update(function.Instance, [tested]),
                JsonScalarExpression element when Copied(element, tables) is { } tested => tested,
                _ => Part(node, base.VisitExtension(node))
            };

        /// <summary>
        /// A complex property or collection a <c>jsonb_set</c> writes, tested where it holds a date range (#920). The
        /// setter's target decides the paths, whatever document the chain starts from. The test is asked only where the
        /// part reaches the row, which the base as EF Core built it decides (#992).
        /// </summary>
        private Expression Part(Expression original, Expression node)
            => node is SqlFunctionExpression { Arguments: [_, _, var value, ..] } function
            && JsonDocumentCopy.Into(function) is var (_, path)
            && original is SqlFunctionExpression built && JsonDocumentCopy.Into(built) is var (into, _)
            && Documented(target, path, value, into: into) is { } tested
                ? function.Update(function.Instance, [.. function.Arguments.Select((argument, index) => index == 2 ? tested : argument)])
                : node;
    }

    /// <summary>
    /// A JSON document, or a complex property or collection inside one, that a setter copies whole (#920): every date
    /// range and range set of a refused element type it holds is looked at by its JSON path with the text test of
    /// <see cref="Copied"/>, a five-digit year and for a month type an exclusive <c>infinity)</c>, which only
    /// PostgreSQL's <c>to_jsonb</c> writes and which no such type loads. The value is written as it is when it passes.
    /// The message names the property's type and quotes the element, as that copy's does.
    /// </summary>
    private static SqlExpression? Documented(
        ColumnExpression target, IReadOnlyList<string> keys, SqlExpression value, IReadOnlyList<IReadOnlyList<string>>? overwritten = null, SqlExpression? into = null)
        => JsonDocumentCopy.Refused(
            target, keys, value,
            (type, _) => Pattern(type) is { } pattern ? (_, text) => JsonDocumentCopy.Matches(text, pattern) : null,
            Refusal,
            message => new SqlUnaryExpression(ExpressionType.Convert, message, typeof(DateRange), new StringTypeMapping("daterange", null)),
            "vrd",
            overwritten,
            into);

    /// <summary>The text test for a date range or range set type of a refused element type; <see langword="null"/> for any other type.</summary>
    private static string? Pattern(Type type)
        => RangeTypeRegistry.TryGetByClrType(type, out var definition, out _)
        && definition.ElementStoreType == "date"
        && LastDateRefusal.TestedInSql(definition.ElementClrType)
            ? definition.CoarseUpperBound is null ? "[0-9]{5}" : "[0-9]{5}|infinity[)]"
            : null;

    /// <summary>
    /// A date range or range set a setter copies from a JSON document into another, <c>o."Doc" -&gt; 'Range'</c>: EF Core
    /// writes the element as it is, so no range reached <see cref="Tested"/>, and one past the last day was copied into
    /// a row that no longer loads (#880). The element is written as it is when it passes.
    /// </summary>
    /// <remarks>
    /// The text is looked at before it is cast, as the guide's repair statements do (#876). A cast changes it: an
    /// inclusive <c>9999-12-31]</c> the library wrote reads as <c>10000-01-01)</c>, <c>infinity</c> as past the last
    /// day, and <c>LocalDate.MinIsoValue</c>'s <c>9999-01-01 BC</c> does not read at all, so every such document,
    /// which loads, was refused. Only PostgreSQL's <c>to_jsonb</c> writes a five-digit year into a document, and for a
    /// month type an exclusive <c>infinity)</c>; only text that holds one is cast and tested as a column.
    /// </remarks>
    private static SqlExpression? Copied(JsonScalarExpression element, IReadOnlyDictionary<string, List<TableExpressionBase>> tables)
    {
        // A property whose value converter writes text of its own holds no date range there, so it is copied as it is,
        // as a whole-document copy leaves it (#1005).
        if (element.TypeMapping?.StoreType is not ("jsonb" or "json")
         || !RangeTypeRegistry.TryGetByClrType(element.Type, out var definition, out var isSet)
         || JsonDocumentCopy.HeldAsText(element, tables))
            return null;

        var mapping = isSet ? definition.RangeSetTypeMapping : definition.RangeTypeMapping;
        var text    = new JsonScalarExpression(element.Json, element.Path, typeof(string), new StringTypeMapping("text", System.Data.DbType.String), element.IsNullable);
        var range   = new SqlUnaryExpression(ExpressionType.Convert, text, element.Type, mapping);
        if (Tested(range) is not CaseExpression { WhenClauses: [var clause] }) return null;

        var pattern = definition.CoarseUpperBound is null ? "[0-9]{5}" : "[0-9]{5}|infinity[)]";
        var holdsOne = new SqlFunctionExpression(
            "regexp_like", [text, new SqlFragmentExpression($"'{pattern}'", typeof(string), null)],
            nullable: true, argumentsPropagateNullability: [true, false], typeof(bool), null);
        var pastTheLastDay = new CaseExpression([new CaseWhenClause(holdsOne, clause.Test)], new SqlFragmentExpression("FALSE", typeof(bool), null));

        var raise = new SqlFunctionExpression(
            "to_jsonb", [clause.Result], nullable: true, argumentsPropagateNullability: [true], element.Type, element.TypeMapping);
        return new CaseExpression([new CaseWhenClause(pastTheLastDay, raise)], element);
    }

    /// <summary>
    /// <paramref name="value"/>, raising where it is a date range or range set of a refused element type that ends
    /// past the last day or reaches past it without holding it. A bare constant or parameter was read already and is
    /// left as it is, and so is a value held as another store type than the range's own, such as a property with a
    /// value converter to text (#850). A type of the consumer's own that a converter stores as a date range is one
    /// (#867).
    /// </summary>
    private static SqlExpression Tested(SqlExpression value)
    {
        // What the column holds decides, not its type's name (#919): a value whose mapping writes Npgsql's range of a
        // refused date type, NpgsqlRange<DateOnly>, or a list of them for a multirange, is a date range in the column,
        // be the column daterange, a domain over it or a type nobody listed. The library's mappings write that, and so
        // do a consumer's converters to its type or to Npgsql's (#867, #891); one that writes text holds the library's
        // literal, which loads (#896). A bare constant or parameter the early check read is left as it is.
        if (Unwrapped(value) is SqlConstantExpression or SqlParameterExpression && ReadsEarly(value)
         || HeldDateElement(value) is not { } element
         || !LastDateRefusal.TestedInSql(element))
            return value;

        var pastTheLastDay = StoreTemporal.InfinityConversions ? PastTheLastDayBeforeInfinity(value) : PastTheLastDay(value);
        var message = new SqlFunctionExpression(
            "concat",
            [new SqlFragmentExpression($"'{Spelled(value.Type)} {Refusal}'"), value],
            nullable: false, argumentsPropagateNullability: [false, false], typeof(string), null);

        return new CaseExpression(
            [new CaseWhenClause(pastTheLastDay, new SqlUnaryExpression(ExpressionType.Convert, message, value.Type, value.TypeMapping))],
            value);
    }

    /// <summary>The text the statement fails with, before the value it would have stored.</summary>
    private static string Refusal
        => StoreTemporal.InfinityConversions
            ? "cannot reach past the last day (a date computed in SQL is not sent as infinity); ExecuteUpdate would store "
            : "cannot reach past the last day with Npgsql.DisableDateTimeInfinityConversions set; ExecuteUpdate would store ";

    /// <summary>
    /// With the conversions on (#939): <c>v &amp;&amp; '[9999-12-31,infinity)' AND v @&gt; '[9999-12-31,infinity)' = FALSE</c>.
    /// The finite days from the last day on are held by a readable value either not at all, as by <c>[x,9999-12-31)</c>
    /// and by <c>[infinity,)</c>, or all of them, as by <c>[x,infinity)</c>, <c>[x,infinity]</c> and <c>[x,)</c>. A value
    /// that holds some of them has a finite bound past the last day: <c>[x,10000-01-01)</c>, <c>[10000-01-01,)</c>, and
    /// in a range set <c>{[x,10000-01-01),[infinity,infinity]}</c>, whose <c>upper</c> is <c>infinity</c>.
    /// </summary>
    private static SqlExpression PastTheLastDayBeforeInfinity(SqlExpression value)
    {
        var finiteTail = new SqlFragmentExpression("'[9999-12-31,infinity)'::daterange");
        return new SqlBinaryExpression(
            ExpressionType.AndAlso,
            new PgBinaryExpression(PgExpressionType.Overlaps, value, finiteTail, typeof(bool), null),
            // = FALSE rather than NOT: Npgsql writes a NOT from its operand's type mapping, which this has none of.
            new SqlBinaryExpression(
                ExpressionType.Equal,
                new PgBinaryExpression(PgExpressionType.Contains, value, finiteTail, typeof(bool), null),
                new SqlFragmentExpression("FALSE"),
                typeof(bool),
                null),
            typeof(bool),
            null);
    }

    /// <summary>
    /// With the conversions off: <c>upper(v) &gt; '9999-12-31' OR (v &amp;&amp; '(9999-12-31,)' AND NOT v @&gt; '9999-12-31')</c>.
    /// </summary>
    private static SqlExpression PastTheLastDay(SqlExpression value)
    {
        // Built without the SQL expression factory: no node here needs a mapping the value does not carry. upper()
        // of a range set is the upper bound of its last range, and NULL for an open end and for the empty range, so
        // a value that starts after the last day, [10000-01-01,), passes it: it is the one that overlaps what lies
        // past the last day without holding the last day (#852). An open end that holds it, [x,), is readable.
        var lastDay = new SqlFragmentExpression("'9999-12-31'::date");
        return new SqlBinaryExpression(
            ExpressionType.OrElse,
            new SqlBinaryExpression(
                ExpressionType.GreaterThan,
                new SqlFunctionExpression("upper", [value], nullable: true, argumentsPropagateNullability: [true], typeof(DateOnly), null),
                lastDay,
                typeof(bool),
                null),
            new SqlBinaryExpression(
                ExpressionType.AndAlso,
                new PgBinaryExpression(PgExpressionType.Overlaps, value, new SqlFragmentExpression("'(9999-12-31,)'::daterange"), typeof(bool), null),
                // = FALSE rather than NOT: Npgsql writes a NOT from its operand's type mapping, which this has none of.
                new SqlBinaryExpression(
                    ExpressionType.Equal,
                    new PgBinaryExpression(PgExpressionType.Contains, value, lastDay, typeof(bool), null),
                    new SqlFragmentExpression("FALSE"),
                    typeof(bool),
                    null),
                typeof(bool),
                null),
            typeof(bool),
            null);
    }

    /// <summary>
    /// <paramref name="type"/> as C# writes it: on this line a range set is the generic <c>RangeSet&lt;TRange, T&gt;</c>,
    /// whose <see cref="System.Reflection.MemberInfo.Name"/> is <c>RangeSet`2</c>.
    /// </summary>
    internal static string Spelled(Type type)
        => type.IsGenericType
            ? string.Concat(type.Name.AsSpan(0, type.Name.IndexOf('`')), "<", string.Join(", ", type.GetGenericArguments().Select(Spelled)), ">")
            : type.Name;

    /// <summary>
    /// Whether the early check reads <paramref name="value"/>, a constant or parameter, before the statement runs, as
    /// <c>SaveChanges</c> reads a property (#872, #910): a range type of the library held as its own store type, a value
    /// whose mapping's converter writes a range or range set of the library or Npgsql's range of a refused date type, or,
    /// without a converter, Npgsql's range itself or a list of it. <c>Written</c> descends into a value-typed node only
    /// where this holds, and <c>Tested</c> leaves out of the test in SQL only what it read, so the two never disagree.
    /// </summary>
    private static bool ReadsEarly(SqlExpression value)
        => RangeTypeRegistry.TryGetByClrType(value.Type, out var definition, out var isSet)
            ? FiniteFloatSql.HeldAs(value, isSet ? definition.MultirangeStoreType : definition.RangeStoreType)
            : value.TypeMapping?.Converter is { } converter
                ? LastDateRefusal.Reads(converter.ProviderClrType)
                : LastDateRefusal.Reads(value.Type);

    /// <summary>
    /// The element type of the range or multirange <paramref name="value"/>'s mapping writes into the column, or
    /// <see langword="null"/> where it writes something else, such as text or an array of ranges. A value without a
    /// mapping is taken for its own type.
    /// </summary>
    /// <remarks>
    /// A list of Npgsql's ranges is a multirange only where its mapping is one: Npgsql's multirange mapping, or the
    /// library's range set mappings, which write a list of them and say so with <c>IMultirangeStoreMapping</c>. An
    /// array mapping writes the same list into a <c>daterange[]</c> column, which <c>upper</c>, <c>&amp;&amp;</c> and
    /// <c>@&gt;</c> do not take, so every <c>ExecuteUpdate</c> into one failed with <c>42883</c> (#975). An array of
    /// ranges is left untested, as it was before #919.
    /// </remarks>
    private static Type? HeldDateElement(SqlExpression value)
    {
        var held = value.TypeMapping is { } mapping ? mapping.Converter?.ProviderClrType ?? mapping.ClrType : value.Type;
        held = Nullable.GetUnderlyingType(held) ?? held;

        if (RangeTypeRegistry.TryGetByClrType(held, out var definition, out _)) return definition.ElementClrType;
        if (NpgsqlRangeElement(held) is { } single) return single;
        if (value.TypeMapping is not (NpgsqlMultirangeTypeMapping or IMultirangeStoreMapping)) return null;

        var listed = held.IsArray ? held.GetElementType()
                   : held.GetInterfaces().Append(held).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
        return listed is null ? null : NpgsqlRangeElement(listed);

        static Type? NpgsqlRangeElement(Type type)
            => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(NpgsqlTypes.NpgsqlRange<>) ? type.GetGenericArguments()[0] : null;
    }

    private static SqlExpression Unwrapped(SqlExpression value)
    {
        while (value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var operand })
            value = operand;
        return value;
    }
}
