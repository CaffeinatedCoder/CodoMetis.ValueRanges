using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;
using Npgsql.EntityFrameworkCore.PostgreSQL.Storage.Internal.Mapping;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// PgBinaryExpression is Npgsql-internal (EF1001): it is the node Npgsql builds for the * and - of ranges, whose operands
// are not written as they are (#877). So are PgUnnestExpression and the SelectExpression constructor that takes its
// tables, the subquery that tests an array range by range (#976).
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
/// <b>When the statement runs</b>, the value written into a date range, range set or array column is tested once more,
/// <c>CASE WHEN &lt;v does not load&gt; THEN (message || v)::daterange ELSE v END</c> (<see cref="Unloadable"/>, the one
/// place that says which ranges load): a range built in SQL from other columns holds no constant to read, and
/// PostgreSQL has canonicalized it by then, so an inclusive last day shows as a bound past it (#710, #852), and a start
/// computed before 0001-01-01 as a date no <see cref="DateOnly"/> holds (#1019). The cast fails (<c>22P02</c>) and
/// carries the message. The same test goes around the range a setter of a property inside a JSON column hands to
/// <c>to_jsonb</c>, which would render <c>10000-01-01</c> or <c>0001-12-31 BC</c> into the document.
/// </para>
/// <para>
/// <c>to_jsonb</c> renders the range as the server canonicalized it, so the document holds <c>10000-01-01</c> as
/// the column would; <c>SaveChanges</c> writes the library's own literal into a document and is not refused there.
/// </para>
/// <para>
/// <b>With the conversions on</b> (#939) the last day of a value sent is <c>infinity</c>, so nothing is read before
/// the statement runs, but for an <c>NpgsqlRange&lt;DateTime&gt;</c>, whose last day is sent as a date (#976). A date
/// the statement computes is not sent: <c>r.Last + 1</c> is the real 9999-12-31, and an inclusive end on it is stored
/// as <c>10000-01-01)</c> as with the conversions off. So the test when the statement runs is there in both modes.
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

        // A value sent is read only where its last day is not sent as infinity (#939, LastDateRefusal.Covers).
        var written = new Written(parameters);
        foreach (var setter in update.ColumnValueSetters)
            written.Visit(setter.Value);

        var tables  = FiniteFloatSql.TablesOf(update);
        var setters = update.ColumnValueSetters
                            .Select(setter => setter.Value is { } value && (SqlExpression)new Serialized(setter.Column, tables).Visit(value) is var visited
                                                  ? setter with { Value = JsonDocumentCopy.Whole(setter.Column, visited, (document, overwritten) => Documented(setter.Column, [], document, overwritten)) ?? Tested(visited, inDocument: false) }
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
                SqlExpression { Type.IsValueType: true } value when !_consumed && Held(value) is null => Consumed(node),
                _ => base.Visit(node)
            };

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                // Decided by what the mapping writes: a converter to text writes the library's text, which PostgreSQL never
                // moves past the last day, and the row loads (#896). A consumer's type is read as its converter writes it
                // (#910), as SaveChanges reads it.
                case SqlConstantExpression { Value: { } constant } held:
                    if (!_consumed) LastDateRefusal.Check(constant, held.TypeMapping);
                    return node;

                case SqlParameterExpression parameter when !_consumed && Held(parameter) is { } held && LastDateRefusal.Covers(held.Element):
                    // By the name the value is recorded under: EF Core renames a parameter it binds under two mappings,
                    // as one value set into a text and a daterange column, and the second name has no value (#896).
                    LastDateRefusal.Check(parameters.GetAndDisableCaching().GetValueOrDefault(parameter.InvariantName), parameter.TypeMapping);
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
                SqlFunctionExpression { Name: "to_jsonb" or "to_json", Arguments: [var range] } function when Tested(range, inDocument: true) is var tested && !ReferenceEquals(tested, range)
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
            into,
            // An array's elements too, but not those of one passed, or serialized here: these were tested as ranges (#976).
            elements: value is not (SqlParameterExpression or SqlConstantExpression or SqlFunctionExpression { Name: "to_jsonb" or "to_json" }));

    /// <summary>The text test for a date range or range set type of a refused element type; <see langword="null"/> for any other type.</summary>
    private static string? Pattern(Type type)
        => RangeTypeRegistry.TryGetByClrType(type, out var definition, out _)
        && definition.ElementStoreType == "date"
        && LastDateRefusal.TestedInSql(definition.ElementClrType)
            ? LiteralPattern(definition)
            : null;

    /// <summary>
    /// What only PostgreSQL's <c>to_jsonb</c> writes into a document and the type does not load: a year of five digits; a
    /// date before 0001-01-01, which it prints with its era, for a type that starts there (#1019); and for a month type
    /// an exclusive <c>infinity)</c>.
    /// </summary>
    private static string LiteralPattern(IRangeTypeDefinition definition)
        => "[0-9]{5}"
         + (LastDateRefusal.StartsInYearOne(definition.ElementClrType) ? "| BC" : "")
         + (definition.CoarseUpperBound is null ? "" : "|infinity[)]");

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
        if (Tested(range, inDocument: true) is not CaseExpression { WhenClauses: [var clause] }) return null;

        var holdsOne = new SqlFunctionExpression(
            "regexp_like", [text, new SqlFragmentExpression($"'{LiteralPattern(definition)}'", typeof(string), null)],
            nullable: true, argumentsPropagateNullability: [true, false], typeof(bool), null);
        var pastTheLastDay = new CaseExpression([new CaseWhenClause(holdsOne, clause.Test)], new SqlFragmentExpression("FALSE", typeof(bool), null));

        var raise = new SqlFunctionExpression(
            "to_jsonb", [clause.Result], nullable: true, argumentsPropagateNullability: [true], element.Type, element.TypeMapping);
        return new CaseExpression([new CaseWhenClause(pastTheLastDay, raise)], element);
    }

    /// <summary>
    /// <paramref name="value"/>, raising where it writes a date range its type does not load again
    /// (<see cref="Unloadable"/>). A bare constant or parameter is left as it is: what a value passed can store
    /// unreadable was refused before the statement runs (<see cref="LastDateRefusal.Check"/>).
    /// </summary>
    private static SqlExpression Tested(SqlExpression value, bool inDocument)
    {
        // What the column holds decides, not its type's name (#919): a value whose mapping writes Npgsql's range of a
        // date type, or a list of them, is a date range in the column, be the column daterange, a domain over it or a
        // type nobody listed. The library's mappings write that, and so do a consumer's converters to its type or to
        // Npgsql's (#867, #891); one that writes text holds the library's literal, which loads (#896).
        if (Held(value) is not { } held
         || Unwrapped(value) is SqlConstantExpression or SqlParameterExpression && Held(Unwrapped(value)) is not null)
            return value;

        var message = new SqlFunctionExpression(
            "concat",
            [new SqlFragmentExpression($"'{Spelled(value.Type)} {Refusal}'"), value],
            nullable: false, argumentsPropagateNullability: [false, false], typeof(string), null);

        var unloadable = Unloadable(value, held, inDocument, OfMonths(value));
        if (held.Shape is DateRangeShape.Array or DateRangeShape.MultirangeArray)
        {
            // Raised inside the condition, CASE WHEN CASE WHEN <test> THEN <raise> IS NULL ELSE FALSE END THEN NULL ELSE v END,
            // so that the value alone gives the statement its type. A DateRange[] without a column type is mapped to
            // daterange[], but Npgsql binds one as a multirange, so the column it saves into is a datemultirange: a raise
            // cast to the mapping's type does not match that column (42804). unnest takes either.
            var store = held.Shape == DateRangeShape.Array ? "daterange[]" : "datemultirange[]";
            var raise = new SqlUnaryExpression(ExpressionType.Convert, message, typeof(string), new StringTypeMapping(store, null));
            var raised = new CaseExpression(
                [new CaseWhenClause(unloadable, new SqlUnaryExpression(ExpressionType.Equal, raise, typeof(bool), s_bool))],
                new SqlFragmentExpression("FALSE", typeof(bool), s_bool));
            return new CaseExpression([new CaseWhenClause(raised, new SqlFragmentExpression("NULL", value.Type, value.TypeMapping))], value);
        }

        return new CaseExpression(
            [new CaseWhenClause(unloadable, new SqlUnaryExpression(ExpressionType.Convert, message, value.Type, value.TypeMapping))],
            value);
    }

    /// <summary>The text the statement fails with, before the value it would have stored.</summary>
    private static string Refusal
        => "cannot reach past the last day or before the first"
         + (StoreTemporal.InfinityConversions ? " (a date computed in SQL is not sent as infinity)" : " with Npgsql.DisableDateTimeInfinityConversions set")
         + "; ExecuteUpdate would store ";

    /// <summary>
    /// <paramref name="type"/> as C# writes it: on this line a range set is the generic <c>RangeSet&lt;TRange, T&gt;</c>,
    /// whose <see cref="System.Reflection.MemberInfo.Name"/> is <c>RangeSet`2</c>.
    /// </summary>
    internal static string Spelled(Type type)
        => type.IsArray ? Spelled(type.GetElementType()!) + "[]"
         : type.IsGenericType
            ? string.Concat(type.Name.AsSpan(0, type.Name.IndexOf('`')), "<", string.Join(", ", type.GetGenericArguments().Select(Spelled)), ">")
            : type.Name;

    /// <summary>
    /// The rule "this date range loads", once for both of its ends and every shape a column holds: a multirange as it is,
    /// a range as the multirange of it, and an array of either element by element, <c>EXISTS (SELECT 1 FROM unnest(v) AS vre(x)
    /// WHERE …)</c>, since ranges merged into one multirange would hide one behind another (#976).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every bound has to be absent or a date the type holds. What lies outside those dates is two tails, the dates before
    /// the first and those after the last, and a range whose bounds are all readable holds each tail whole or not at all:
    /// <c>datemultirange(v) * '{&lt;before&gt;,&lt;after&gt;}'</c> is none, one or both of them, and anything else has a
    /// bound inside a tail. This sees a bound in the middle of a range set, where <c>lower</c> and <c>upper</c> are its
    /// outer bounds only (#852), and <c>v</c> stands in the test once.
    /// </para>
    /// <para>
    /// <b>The tails.</b> The last day belongs to the one after it, since <c>[x,9999-12-31)</c> is readable and an
    /// inclusive end is stored as the day after. With the conversions on, Npgsql reads <c>-infinity</c> and <c>infinity</c>
    /// as the extremes, so the tails end before them and <c>[x,infinity]</c>, <c>[x,infinity)</c> and
    /// <c>[infinity,)</c> pass (#939). With them off it reads neither, and the tails are open. A JSON document is read by
    /// the library, which knows both words whatever the switch says. A month type reads an inclusive <c>infinity]</c>
    /// only, as the end of 9999-12, so its tail holds <c>infinity</c>. A type that reaches below PostgreSQL's first date,
    /// 4714-11-24 BC, has no date before its first one, only <c>-infinity</c> where that is not read (#1019).
    /// </para>
    /// </remarks>
    private static SqlExpression Unloadable(SqlExpression value, HeldDateRanges held, bool inDocument, bool ofMonths)
    {
        if (held.Shape is DateRangeShape.Array or DateRangeShape.MultirangeArray) return AnyElement(value, held, inDocument, ofMonths);

        var infinities = inDocument || StoreTemporal.InfinityConversions;
        var before = LastDateRefusal.StartsInYearOne(held.Element) ? (infinities ? "(-infinity,0001-01-01)" : "(,0001-01-01)")
                   : infinities                                   ? null
                                                                  : "(,4714-11-24 BC)";
        var after = !infinities ? "[9999-12-31,)"
                  : ofMonths    ? "[9999-12-31,infinity]"
                                : "[9999-12-31,infinity)";

        var ranges = held.Shape == DateRangeShape.Multirange
                         ? value
                         : new SqlFunctionExpression("datemultirange", [value], nullable: true, argumentsPropagateNullability: [true], typeof(string), null);
        string[] readable = before is null ? ["{}", $"{{{after}}}"] : ["{}", $"{{{before}}}", $"{{{after}}}", $"{{{before},{after}}}"];
        return new SqlBinaryExpression(
            ExpressionType.Equal,
            new InExpression(
                new SqlFunctionExpression(
                    "multirange_intersect", [ranges, Literal(readable[^1])], nullable: true, argumentsPropagateNullability: [true, false], typeof(string), null),
                [.. readable.Select(Literal)],
                s_bool),
            // = FALSE rather than NOT: Npgsql writes a NOT from its operand's type mapping.
            new SqlFragmentExpression("FALSE"),
            typeof(bool),
            null);

        static SqlExpression Literal(string multirange) => new SqlFragmentExpression($"'{multirange}'::datemultirange");
    }

    private static readonly BoolTypeMapping s_bool = new("boolean");

    private static readonly IntTypeMapping s_int = new("integer");

    /// <summary>
    /// Whether <paramref name="value"/> is a range or range set of months or any list of them, as itself or as what a
    /// consumer's converter stores its own type as.
    /// </summary>
    private static bool OfMonths(SqlExpression value)
    {
        return Months(value.Type) || JsonDocumentCopy.Composed(value.TypeMapping) is { } stored && Months(stored);

        static bool Months(Type type)
            => RangeTypeRegistry.TryGetByClrType(type, out var definition, out _) ? definition.CoarseUpperBound is not null
             : HeldDateRanges.Item(type) is { } item && item != type && Months(item);
    }

    /// <summary><c>EXISTS (SELECT 1 FROM unnest(value) AS vre(x) WHERE &lt;x does not load&gt;)</c>.</summary>
    /// <remarks>Built past EF Core's alias pass, whose aliases are a letter and a number; a subquery's alias is its own scope.</remarks>
    private static SqlExpression AnyElement(SqlExpression value, HeldDateRanges held, bool inDocument, bool ofMonths)
    {
        var element = new ColumnExpression("x", "vre", typeof(string), null, nullable: true);
        return new ExistsExpression(
            new SelectExpression(
                alias: null,
                tables: [new PgUnnestExpression("vre", value, element.Name, withOrdinality: false)],
                predicate: Unloadable(element, held with { Shape = held.Shape == DateRangeShape.MultirangeArray ? DateRangeShape.Multirange : DateRangeShape.Range }, inDocument, ofMonths),
                groupBy: [],
                having: null,
                projections: [new ProjectionExpression(new SqlConstantExpression(1, typeof(int), s_int), "")],
                distinct: false,
                orderings: [],
                offset: null,
                limit: null,
                sqlAliasManager: new SqlAliasManager()),
            s_bool);
    }

    /// <summary>The date ranges <paramref name="value"/>'s mapping writes, or its own type where it has no mapping.</summary>
    private static HeldDateRanges? Held(SqlExpression value) => HeldDateRanges.Of(value.TypeMapping, value.Type);

    private static SqlExpression Unwrapped(SqlExpression value)
    {
        while (value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var operand })
            value = operand;
        return value;
    }
}
