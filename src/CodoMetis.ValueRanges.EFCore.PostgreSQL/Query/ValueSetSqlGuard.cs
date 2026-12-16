using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Infrastructure;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
// PgBinaryExpression is Npgsql-internal (EF1001): it is the node Npgsql builds for @>, <@ and &&,
// the only operators a server-computed Union may feed, and nothing public identifies them in the
// SQL tree. Building canonical form needs EF Core's immutable SelectExpression constructor and
// Npgsql's PgUnnestExpression and PgNewArrayExpression, also internal: nothing public builds a
// subquery once translation is over. The bridge to a multirange (#487) is a subquery of the same
// kind. Acknowledged here, at the usage, rather than suppressed repo-wide.
#pragma warning disable EF1001

/// <summary>
/// Builds, on the final SQL tree, the canonical form a value set operation needs there (#478, #479) and
/// the multirange <c>ToRangeSet()</c> bridges to (#487), and refuses the value set shapes that translate
/// without error and then answer, or write, something different from what the LINQ said.
/// </summary>
/// <remarks>
/// <para>
/// Runs from <see cref="ValueRangesParameterBasedSqlProcessorFactory"/>, after the provider's own
/// parameter-based processing and immediately before SQL generation, for queries and for
/// <c>ExecuteUpdate</c>/<c>ExecuteDelete</c> alike. Working on the SQL tree rather than the LINQ is
/// what makes it independent of how the query was written: by then a projection, a conditional, a
/// coalesce, a join or <c>EF.Property</c> have all been reduced to the same few nodes.
/// </para>
/// <para>
/// <b>A set operation gets canonical form.</b> <c>Union</c>, <c>Add</c>, <c>Intersect</c> and
/// <c>Except</c> arrive as <see cref="CanonicalUnion"/>, <see cref="CanonicalAdd"/>,
/// <see cref="CanonicalIntersect"/> and <see cref="CanonicalExcept"/>, and <see cref="CanonicalExpander"/>
/// builds each: <c>ARRAY((SELECT DISTINCT ON (vrN.x) vrN.x FROM unnest(…) WITH ORDINALITY AS vrN(x) WHERE
/// vrN.x IS NOT NULL … ORDER BY vrN.x, vrN.ordinality))</c>. <c>ORDER BY x, ordinality</c> keeps the
/// first copy of each value, as <c>ValueSetCore</c> does: <c>DecimalSet</c> keeps whichever of
/// <c>1.0</c> and <c>1.00</c> came first, and the float sets whichever of <c>-0</c> and <c>0</c>. A
/// NULL element another tool stored is dropped, as a set never holds one. Where the consumer ignores
/// order and duplicates, the expander writes the cheaper form instead (see its remarks).
/// </para>
/// <para>
/// <b>Text is sorted by its UTF-8 bytes.</b> PostgreSQL sorts <c>text</c> by the database collation, and
/// a string set by Unicode code point (#479). So for a family whose definition says
/// <see cref="ISetTypeDefinition.SortsByUtf8Bytes"/>, the subquery sorts and deduplicates by
/// <c>convert_to(vrN.x, 'UTF8')</c>: the bytes of UTF-8 are in code point order whatever the server
/// encoding and whatever the collation. <c>COLLATE "C"</c> gives that order on a UTF8 database only: on
/// WIN1252 it sorts <c>€</c> before <c>é</c> (measured on PostgreSQL 16). Until 11.0.0 a string set
/// sorted by UTF-16 code unit, which no collation gives, so a text operation was built unsorted and
/// everything that could see its order was refused here.
/// </para>
/// <para>
/// <b>A string set is not compared under a collation that may not compare bytes</b> (#483, #507). The
/// walker derives the collation PostgreSQL would use for <c>@&gt;</c>, <c>&lt;@</c>, <c>&amp;&amp;</c>,
/// <c>=</c>, <c>array_remove</c> and the operands of a set operation, and refuses one that folds case or
/// accents: memory compares elements exactly, so the query would answer differently.
/// </para>
/// <para>
/// <b>A discrete set bridges to a multirange.</b> <c>ToRangeSet()</c> on <c>Int32Set</c>, <c>Int64Set</c>,
/// <c>DateSet</c>, <c>LocalDateSet</c> and <c>YearMonthSet</c> arrives as <see cref="RangeBridge"/>, and
/// <see cref="CanonicalExpander"/> builds it: <c>COALESCE((SELECT range_agg(&lt;range&gt;(vrN.x, vrN.x, '[]'))
/// FROM unnest(set) AS vrN(x) WHERE vrN.x IS NOT NULL), '{}')</c> (#487). <c>range_agg</c> merges the
/// one-element ranges whatever their order and repeats, so the expander hands it its operand in the multiset
/// form.
/// </para>
/// <para>
/// <b>A discrete range set bridges to a value set.</b> <c>ToInt32Set()</c>, <c>ToInt64Set()</c>,
/// <c>ToDateSet()</c>, <c>ToLocalDateSet()</c> and <c>ToYearMonthSet()</c> arrive as <see cref="ValueBridge"/>,
/// and <see cref="CanonicalExpander"/> builds the array of every value each range holds, from
/// <c>generate_series</c> over each range of <c>unnest(ranges)</c> (#650).
/// </para>
/// <para>
/// <b>A value set inside a JSON column must not be written by <c>to_jsonb</c>.</b> Npgsql
/// translates an <c>ExecuteUpdate</c> setter targeting a scalar inside a JSON document to
/// <c>jsonb_set(doc, path, to_jsonb(value))</c> — <c>jsonb_set_lax</c> from Npgsql 11 on PostgreSQL 16
/// and later when the value may be null. For a value set, <c>value</c> is the PostgreSQL array, so the
/// document receives a JSON array where it holds the set's literal string: the update reports success
/// and the row no longer loads. A <c>null</c> value set, range or range set is written as a typed
/// <c>NULL</c>, which stores JSON null; it is refused only where the property is not nullable, since
/// the row would then no longer load (#327, #72). Detecting it here,
/// by what will be written rather than by how the setter lambda named the property, covers every
/// route to the property — a join, <c>EF.Property</c>, a nested complex type.
/// </para>
/// <para>
/// <b>The guard fails closed.</b> It runs from a decorated service, and a later
/// <c>ReplaceService</c> — or another extension replacing rather than decorating the same service —
/// would drop it without a trace, after which the collation and JSON refusals are gone. So
/// <see cref="ValueSetsMethodCallTranslator"/> emits no SQL for a set operation: it emits a placeholder,
/// a function PostgreSQL does not have, and only <see cref="Check"/> replaces it. Without the guard a
/// query over a server-side set operation fails on the server, naming the placeholder; a decorator
/// <em>around</em> the guard still reaches it and changes nothing.
/// </para>
/// </remarks>
internal static class ValueSetSqlGuard
{
    /// <summary>The placeholder a canonical <c>Union(a, b)</c> carries until <see cref="Check"/> builds it.</summary>
    public const string CanonicalUnion = "valueranges_canonical_union_without_sql_guard";

    /// <summary>The placeholder a canonical <c>Add(a, element)</c> carries until <see cref="Check"/> builds it.</summary>
    public const string CanonicalAdd = "valueranges_canonical_add_without_sql_guard";

    /// <summary>The placeholder a canonical <c>Intersect(a, b)</c> carries until <see cref="Check"/> builds it.</summary>
    public const string CanonicalIntersect = "valueranges_canonical_intersect_without_sql_guard";

    /// <summary>The placeholder a canonical <c>Except(a, b)</c> carries until <see cref="Check"/> builds it.</summary>
    public const string CanonicalExcept = "valueranges_canonical_except_without_sql_guard";

    private static bool IsCanonical(string? name)
        => name is CanonicalUnion or CanonicalAdd or CanonicalIntersect or CanonicalExcept;

    /// <summary>
    /// The placeholder a translated <c>set.ToRangeSet()</c> carries until <see cref="Check"/> builds it as
    /// <c>range_agg</c> over the one-element range of each value (#487). Like the others, it reaches
    /// PostgreSQL only when the guard did not run, as a function that does not exist.
    /// </summary>
    public const string RangeBridge = "valueranges_set_to_range_set_without_sql_guard";

    /// <summary>
    /// The placeholder a translated <c>ranges.ToInt32Set()</c> (and its siblings) carries until <see cref="Check"/>
    /// builds it as the array of every value the ranges hold (#650).
    /// </summary>
    public const string ValueBridge = "valueranges_range_set_to_set_without_sql_guard";

    /// <summary>
    /// Checks a query, update or delete expression and throws when it holds a refused shape; returns it
    /// with every placeholder built.
    /// </summary>
    public static Expression Check(Expression queryExpression, IRelationalTypeMappingSource typeMappingSource)
    {
        new Walker().Root(queryExpression);
        return new JsonNull().Visit(new CanonicalExpander(typeMappingSource).Root(queryExpression));
    }

    /// <summary>
    /// Writes the null of a value set, range or range set into a JSON document as <c>'null'::jsonb</c>, where the
    /// provider hands <c>jsonb_set_lax</c> the typed <c>NULL</c> of #327, <c>to_jsonb(NULL::int4range)</c> (#800).
    /// </summary>
    /// <remarks>
    /// Both store JSON null. But PostgreSQL's <c>jsonb_set_lax</c> fails on a constant <c>NULL</c> value from the
    /// second row of a statement on: <c>UPDATE t SET d = jsonb_set_lax(d, '{a}', NULL::jsonb)</c> over several rows
    /// raises <c>XX000: unknown type of jsonb container</c> or ends the backend with a segmentation fault (measured in
    /// psql on 16.15 and 18.1), and the same statement with <c>'null'::jsonb</c> runs. A NULL computed per row is not
    /// affected. Runs after <see cref="Walker"/>, which refuses the null by the typed <c>NULL</c> where the property
    /// is not nullable.
    /// </remarks>
    private sealed class JsonNull : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            var visited = base.VisitExtension(node);
            if (visited is not SqlFunctionExpression { Name: "jsonb_set_lax", Arguments: { Count: >= 3 } arguments } setter
             || arguments[2] is not SqlFunctionExpression { Name: "to_jsonb", Arguments: [var serialized] } written
             || Constant(serialized) is not { Value: null } nothing
             || !HoldsALiteral(nothing))
                return visited;

            var jsonNull = new SqlFragmentExpression("'null'::jsonb", written.Type, written.TypeMapping);
            return setter.Update(setter.Instance, [.. arguments.Select((argument, i) => i == 2 ? jsonNull : argument)]);
        }

        private static SqlConstantExpression? Constant(SqlExpression expression)
            => expression switch
            {
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } convert => Constant(convert.Operand),
                SqlConstantExpression constant                                      => constant,
                _                                                                   => null
            };
    }

    /// <summary>
    /// Whether <paramref name="expression"/> is a range, range set or value set of the library, as itself or as what the
    /// mapping of a consumer's type stores it as (<see cref="JsonDocumentCopy.WrittenAs(RelationalTypeMapping, Type)"/>).
    /// </summary>
    private static bool HoldsALiteral(SqlExpression expression)
        => IsSet(expression)
        || RangeTypeRegistry.TryGetByClrType(expression.Type, out _, out _)
        || expression.TypeMapping is { } mapping && JsonDocumentCopy.WrittenAs(mapping, expression.Type) is not null;

    private static bool IsSet(SqlExpression expression) => SetTypeRegistry.TryGetByClrType(expression.Type, out _);

    private static SqlExpression? CardinalityComparedWithZero(SqlBinaryExpression comparison)
        => (comparison.Left, comparison.Right) switch
           {
               (SqlFunctionExpression { Name: "cardinality", Arguments: [var operand] }, SqlConstantExpression { Value: 0 }) => operand,
               (SqlConstantExpression { Value: 0 }, SqlFunctionExpression { Name: "cardinality", Arguments: [var operand] }) => operand,
               _                                                                                                          => null
           };

    /// <summary>
    /// The collations PostgreSQL may give a text value, one unless the names don't settle it, and whether a
    /// <c>COLLATE</c> says so (#1017).
    /// </summary>
    private readonly record struct Collations
    {
        /// <param name="Name"><see langword="null"/> for the default or none: both give way to any other and compare bytes.</param>
        /// <param name="InConflict">
        /// Two columns under different collations met in one expression, whose operator fails on the server (<c>42P22</c>)
        /// unless another operand says <c>COLLATE</c>. <paramref name="Name"/> is the one that may not compare bytes.
        /// </param>
        private readonly record struct Candidate(string? Name, bool InConflict = false);

        private Collations(IEnumerable<Candidate> candidates, bool isExplicit) => (_candidates, _explicit) = ([.. candidates.Distinct()], isExplicit);

        private readonly Candidate[] _candidates;
        private readonly bool        _explicit;

        public static readonly Collations Default = Of("default");

        public static Collations Of(string name, bool isExplicit = false) => new([new Candidate(name == "default" ? null : name)], isExplicit);

        public bool IsDefault => _candidates is [(null, false)];

        /// <summary>One of the collations that may not compare bytes, or <see langword="null"/>.</summary>
        public string? NotByBytes => _candidates.Select(candidate => candidate.Name).FirstOrDefault(name => name is not null && !StringSetCollation.ComparesBytes(name));

        /// <summary>These, or the default: a function that returns a row gives its columns their types' own collation.</summary>
        public Collations OrDefault() => new([.. _candidates, default], _explicit);

        /// <summary>
        /// What a column of a row source has that projects this value: the same, no longer explicit, and none where
        /// collations met in conflict. <paramref name="refuseConflict"/> keeps their name where the server fails instead.
        /// </summary>
        public Collations AsColumn(bool refuseConflict = false)
        {
            var settled = _candidates.Where(candidate => !candidate.InConflict).ToList();
            return new Collations(
                !refuseConflict    ? _candidates.Select(candidate => candidate.InConflict ? default : candidate)
                : settled.Count > 0 ? settled
                                    : _candidates.Select(candidate => new Candidate(candidate.Name)),
                isExplicit: false);
        }

        /// <summary>
        /// What PostgreSQL derives from the inputs of one expression, of one column of a <c>VALUES</c> list or of one step
        /// of a set operation: the explicit one, else the one that is not the default, else a conflict.
        /// </summary>
        public static Collations Common(IEnumerable<Collations> inputs)
        {
            var all = inputs.ToList();
            if (all.Where(input => input._explicit).ToList() is { Count: > 0 } collated)
                return new Collations(collated.SelectMany(input => input._candidates), isExplicit: true);

            return new Collations(
                all.Aggregate(
                    new HashSet<Candidate> { default },
                    (before, input) => [.. before.SelectMany(one => input._candidates.SelectMany(other => Common(one, other)))]),
                isExplicit: false);
        }

        private static IEnumerable<Candidate> Common(Candidate one, Candidate other)
        {
            if (one == other || other == default) return [one];
            if (one == default) return [other];

            var conflict = new Candidate(new Collations([one, other], false).NotByBytes, InConflict: true);
            if (one.InConflict || other.InConflict) return [conflict];

            // Two names may be one collation, ci and public.ci, and a domain's is not known. Only a byte-order collation is
            // known to be another one than any other name.
            var (oneUnknown, otherUnknown) = (IsUnknown(one), IsUnknown(other));
            if (!oneUnknown && !otherUnknown && (ComparesBytes(one) || ComparesBytes(other))) return [conflict];
            return [conflict, .. oneUnknown && !otherUnknown ? Array.Empty<Candidate>() : [one], .. otherUnknown && !oneUnknown ? Array.Empty<Candidate>() : [other]];

            static bool IsUnknown(Candidate candidate) => StringSetCollation.OfUnknownTextType(candidate.Name!) is not null;
            static bool ComparesBytes(Candidate candidate) => StringSetCollation.ComparesBytes(candidate.Name!);
        }
    }

    /// <summary>
    /// Walks the whole tree for the two things refused on it: a string set compared under a collation
    /// that may not compare bytes, and a value set written into a JSON column by <c>to_jsonb</c>.
    /// </summary>
    private sealed class Walker
    {
        /// <summary>The collations a text column of a row source may have, by the source's alias and the column's name.</summary>
        private readonly Dictionary<(string Table, string Column), Collations> _collatedColumns = [];

        /// <summary>
        /// The collations every text column of a row source takes from the source's own text inputs, by alias: a
        /// table-valued function's result is collated as its arguments are, as a scalar function's is (#829).
        /// </summary>
        private readonly Dictionary<string, Collations> _collatedSources = [];

        /// <summary>
        /// The property each column of a JSON column definition list reads, <c>jsonb_to_recordset(g."Members") AS
        /// ("Typed" ci_text)</c>, by the list's alias and the column's name, for the message that refuses it.
        /// </summary>
        private readonly Dictionary<(string Table, string Column), string> _jsonProperties = [];

        public void Root(Expression expression)
        {
            switch (expression)
            {
                case SelectExpression select:
                    Select(select);
                    break;

                case UpdateExpression update:
                    Select(update.SelectExpression);
                    foreach (var setter in update.ColumnValueSetters)
                    {
                        JsonSetter(setter.Column, setter.Value, path: null);
                        Visit(setter.Value);
                    }

                    break;

                case DeleteExpression delete:
                    Select(delete.SelectExpression);
                    break;

                // Statement.Known refused any other root before the steps ran (#871).
                default:
                    throw new InvalidOperationException($"The value set guard does not know the statement '{expression.GetType().Name}'. This is a bug in CodoMetis.ValueRanges.");
            }
        }

        private void Select(SelectExpression select)
        {
            foreach (var table in select.Tables) Table(table);
            foreach (var projection in select.Projection) Visit(projection.Expression);

            Visit(select.Predicate);
            foreach (var grouping in select.GroupBy) Visit(grouping);
            Visit(select.Having);
            foreach (var ordering in select.Orderings) Visit(ordering.Expression);
            Visit(select.Offset);
            Visit(select.Limit);
        }

        private void Table(TableExpressionBase table)
        {
            switch (table)
            {
                case SelectExpression subquery:
                    Select(subquery);
                    Register(subquery.Alias, subquery, column => Collation(subquery.Projection[column].Expression).AsColumn());
                    break;

                case SetOperationBase setOperation:
                    Select(setOperation.Source1);
                    Select(setOperation.Source2);
                    Register(setOperation.Alias, setOperation.Source1, column => OfSetOperation(setOperation, column));
                    break;

                case PredicateJoinExpressionBase join:
                    Table(join.Table);
                    Visit(join.JoinPredicate);
                    break;

                case JoinExpressionBase join:
                    Table(join.Table);
                    break;

                case TableExpression or FromSqlExpression:
                    break;

                // A list written in the query, new[] { g.Owner, g.Login }: each column takes its collation from the
                // rows' expressions, as a derived table's does from its projection (#829). A list sent as one
                // parameter has no rows to read, and a parameter has the default collation.
                case ValuesExpression values:
                    foreach (var child in ChildCollector.Of(table)) Visit(child);
                    if (values is { Alias: { } alias, RowValues: { } rows })
                        for (var i = 0; i < values.ColumnNames.Count; i++)
                            if (rows.Where(row => i < row.Values.Count).Select(row => row.Values[i]).ToList() is var inputs && inputs.Any(Collatable))
                                _collatedColumns[(alias, values.ColumnNames[i])] = Collation(inputs).AsColumn();
                    break;

                default:
                    // Table-valued functions and provider-specific sources: their text columns take the collation
                    // of their text inputs, unnest(array) and string_to_table(g."Owner", ','), and the default where
                    // they have none, jsonb_array_elements_text(document). PostgreSQL passes the collation on only
                    // when a function returns a scalar; a composite result gives each column its type's own (#854).
                    // Which one a function mapped with HasDbFunction returns is not in the model, whose columns are
                    // what the entity maps, so every such column takes its arguments' collation: a comparison that
                    // might compare under it is refused, and EF.Functions.Collate(column, "C") is the way through.
                    var arguments = ChildCollector.Of(table).ToList();
                    foreach (var child in arguments) Visit(child);
                    if (table.Alias is { } source && Collation(arguments.OfType<SqlExpression>().Where(Collatable)).AsColumn() is var taken && !taken.IsDefault)
                        _collatedSources[source] = table is TableValuedFunctionExpression { IsBuiltIn: false } ? taken.OrDefault() : taken;

                    // A column definition list gives a column the collation its type declares, whatever the arguments
                    // carry: jsonb_to_recordset(g."Members") AS ("Name" text COLLATE "ci"), which Npgsql writes for a
                    // property of a JSON column whose column type says COLLATE (#905).
                    if (table is PgTableValuedFunctionExpression { Alias: { } listed, ColumnInfos: { } columns } function)
                        foreach (var column in columns)
                        {
                            if (StringSetCollation.OfStoreType(column.TypeMapping?.StoreType) is { } declared)
                                _collatedColumns[(listed, column.Name)] = Collations.Of(declared);
                            _jsonProperties[(listed, column.Name)] = JsonProperty(function.Arguments.FirstOrDefault(), column.Name);
                        }
                    break;
            }
        }

        private void Register(string? alias, SelectExpression source, Func<int, Collations> collation)
        {
            if (alias is null) return;
            for (var i = 0; i < source.Projection.Count; i++)
                if (Collatable(source.Projection[i].Expression))
                    _collatedColumns[(alias, source.Projection[i].Alias)] = collation(i);
        }

        /// <summary>
        /// The collations of a column of a set operation, as PostgreSQL derives them (#1017): left to right over the inputs
        /// as the SQL names them, two at a time, and each step's result is a column like another, so an explicit
        /// <c>COLLATE</c> counts in its own step only. A <c>UNION ALL</c> of two columns under different collations has none
        /// and compares bytes; the other operations fail on the server then (<c>42P21</c>).
        /// </summary>
        private Collations OfSetOperation(SetOperationBase operation, int column)
        {
            Collations? result = null;
            foreach (var input in Inputs(operation))
            {
                var next = Collation(input.Projection[column].Expression);
                result = result is not { } before ? next
                       : Collations.Common([before, next]).AsColumn(refuseConflict: operation is not UnionExpression { IsDistinct: false });
            }

            return result!.Value;
        }

        /// <summary>
        /// The inputs of a set operation in the order of the SQL. EF Core writes one nested in another of its kind without
        /// parentheses, <c>a.Concat(b.Concat(c))</c> as <c>a UNION ALL b UNION ALL c</c>, which PostgreSQL reads from the
        /// left; with a row limit, or of another kind, it is one input. The test is EF Core's own (<c>QuerySqlGenerator</c>).
        /// </summary>
        private static IEnumerable<SelectExpression> Inputs(SetOperationBase operation)
            => new[] { operation.Source1, operation.Source2 }.SelectMany(
                source => source is { Tables: [SetOperationBase nested], IsDistinct: false, Predicate: null, GroupBy: [], Having: null, Orderings: [], Limit: null, Offset: null }
                       && nested is not ExceptExpression && nested.GetType() == operation.GetType() && nested.IsDistinct == operation.IsDistinct
                       && source.Projection.Count == nested.Source1.Projection.Count
                       && source.Projection.Zip(nested.Source1.Projection).All(pair => pair.First.Expression is ColumnExpression column && column.TableAlias == nested.Alias && column.Name == pair.Second.Alias)
                              ? Inputs(nested)
                              : [source]);

        /// <summary>Walks one expression, checking each comparison of a string set on the way.</summary>
        private void Visit(Expression? expression)
        {
            switch (expression)
            {
                case null or ColumnExpression:
                    return;

                case SelectExpression select:
                    Select(select);
                    return;

                // array_remove compares the element with each one the set holds.
                case SqlFunctionExpression { Name: "array_remove", Arguments: [var input, var element] } removal when IsSet(removal):
                    Compared(input, element);
                    Visit(element);
                    Visit(input);
                    return;

                // A set operation filters by containment and deduplicates, so it compares its operands too.
                case SqlFunctionExpression { Name: var name, Arguments: { } arguments } when IsCanonical(name):
                    Compared([.. arguments]);
                    foreach (var argument in arguments) Visit(argument);
                    return;

                // EF.Functions.Collate over a string set: the operators would compare its elements by that
                // collation, where memory compares them exactly (#483).
                case CollateExpression { Operand: var collated, Collation: var collation }
                    when StringSetCollation.IsStringSet(collated.Type) && !StringSetCollation.ComparesBytes(collation):
                    throw Refusal.Collation(collation);

                // IS NULL / IS NOT NULL compare nothing.
                case SqlUnaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual } nullTest:
                    Visit(nullTest.Operand);
                    return;

                // IsEmpty, cardinality(x) = 0, compares a number.
                case SqlBinaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual } comparison
                    when CardinalityComparedWithZero(comparison) is { } counted:
                    Visit(counted);
                    return;

                case SqlBinaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual } equality:
                    Compared(equality.Left, equality.Right);
                    Visit(equality.Left);
                    Visit(equality.Right);
                    return;

                case PgBinaryExpression { OperatorType: PgExpressionType.Contains or PgExpressionType.ContainedBy or PgExpressionType.Overlaps } containment:
                    Compared(containment.Left, containment.Right);
                    Visit(containment.Left);
                    Visit(containment.Right);
                    return;

                case ScalarSubqueryExpression scalar:
                    Select(scalar.Subquery);
                    return;

                case ExistsExpression exists:
                    Select(exists.Subquery);
                    return;

                case InExpression membership:
                    Visit(membership.Item);
                    Visit(membership.Subquery);
                    foreach (var value in membership.Values ?? []) Visit(value);
                    return;

                default:
                    if (expression is SqlExpression || expression.NodeType == ExpressionType.Extension)
                        foreach (var child in ChildCollector.Of(expression)) Visit(child);
                    return;
            }
        }

        /// <summary>
        /// Refuses a string set operator whose comparison PostgreSQL would make under a collation that may not compare
        /// bytes (#507). It derives the operator's collation from both sides, so a value from a case-insensitive column,
        /// or collated by <c>EF.Functions.Collate</c>, makes <c>@&gt;</c>, <c>&amp;&amp;</c> and <c>array_remove</c>
        /// compare case-insensitively however the set column is collated (#483 rejects that one when the model is built).
        /// </summary>
        /// <remarks>
        /// An explicit <c>COLLATE</c> wins over the implicit collations of columns, as PostgreSQL's rule is, so
        /// <c>EF.Functions.Collate(value, "C")</c> is the way to compare such a value as memory does.
        /// </remarks>
        private void Compared(params SqlExpression?[] operands)
        {
            if (!operands.Any(operand => operand is not null && StringSetCollation.IsStringSet(operand.Type))) return;

            // EF.Functions.Collate over the set itself keeps its own message (#483).
            foreach (var operand in operands)
                if (operand is CollateExpression { Operand: var collated, Collation: var own }
                    && StringSetCollation.IsStringSet(collated.Type) && !StringSetCollation.ComparesBytes(own))
                    throw Refusal.Collation(own);

            if (Collation(operands).NotByBytes is { } name)
                throw StringSetCollation.OfUnknownTextType(name) is var (storeType, column, json) ? Refusal.UnknownTextType(storeType, column, json) : Refusal.ElementCollation(name);
        }

        /// <summary>The collations PostgreSQL may derive for one operator over the operands.</summary>
        private Collations Collation(IEnumerable<SqlExpression?> operands) => Collations.Common(operands.Select(Collation));

        /// <summary>
        /// The collations an expression may carry into a comparison: a <c>COLLATE</c>, a mapped column's, a subquery
        /// column's, or what a string-typed function, operator or array takes from its string-typed inputs. A
        /// <c>CASE</c> takes it from its results only, and a non-string expression has none.
        /// </summary>
        private Collations Collation(SqlExpression? expression) => expression switch
        {
            null                       => Collations.Default,
            CollateExpression collate  => Collations.Of(collate.Collation, isExplicit: true),
            ColumnExpression column    => ColumnCollation(column),
            CaseExpression conditional => Collation([.. conditional.WhenClauses.Select(clause => clause.Result), conditional.ElseResult]),
            ScalarSubqueryExpression { Subquery: { Projection: [var only] } subquery } => Collation(subquery, only.Expression),
            PgNewArrayExpression array => Collation(array.Expressions),
            _ when !Collatable(expression) => Collations.Default,
            // A value sent as it is has no collation of its own, and a JSON property read with ->> is text under the default.
            SqlConstantExpression or SqlParameterExpression or JsonScalarExpression => Collations.Default,
            SqlFunctionExpression { Arguments: { } arguments } => OfInputs(expression, arguments),
            // Any other text node, an array's element or slice among them: what its text inputs carry, as for a
            // function. A node kind without an arm here was taken for uncollated (#829).
            _ => OfInputs(expression, ChildCollector.Of(expression).OfType<SqlExpression>())
        };

        /// <summary>
        /// What a function or another operator takes from its text inputs, as PostgreSQL derives it, and only without one its
        /// own type's: <c>name_of(g."Id")</c>, a function that returns a domain over text, compares under the domain's
        /// collation, which the model does not show.
        /// </summary>
        private Collations OfInputs(SqlExpression expression, IEnumerable<SqlExpression> inputs)
        {
            var texts = inputs.Where(Collatable).ToList();
            var taken = Collation(texts);

            // A string the model keeps as jsonb or an enum is no text input: PostgreSQL gives those types no collation.
            return taken.IsDefault && !texts.Any(text => StringSetCollation.IsTextType(text.TypeMapping?.StoreType))
                && StringSetCollation.UnknownTextType(expression.TypeMapping?.StoreType, expression is SqlFunctionExpression { Name: var name } ? Refusal.ResultOf + $"'{name}'" : null) is { } unknown
                       ? Collations.Of(unknown)
                       : taken;
        }

        /// <summary>
        /// The collations of <paramref name="projected"/>, a column of <paramref name="subquery"/>, after the subquery's
        /// row sources have been read. A comparison is judged before its operands are walked, so a scalar subquery
        /// over a list, <c>(SELECT v."Value" FROM (VALUES …) AS v ORDER BY … LIMIT 1)</c>, was asked for its column's
        /// collation before the list's columns were known (#829).
        /// </summary>
        private Collations Collation(SelectExpression subquery, SqlExpression projected)
        {
            if (_read.Add(subquery))
                foreach (var table in subquery.Tables) Table(table);
            return Collation(projected).AsColumn();
        }

        /// <summary>The subqueries whose row sources were read ahead of the walk, by reference.</summary>
        private readonly HashSet<SelectExpression> _read = new(ReferenceEqualityComparer.Instance);

        private Collations ColumnCollation(ColumnExpression column)
        {
            // The read-optimized model keeps no collation; the convention that rejects a collated string set column
            // names the others on their properties.
            var mapped = column.Column?.PropertyMappings.Select(mapping => StringSetCollation.OfElement(mapping.Property))
                                       .FirstOrDefault(name => name is not null);

            // A column type that declares a collation is read where it is written: on a table column by the convention,
            // which annotates the property; in a column definition list, jsonb_to_recordset(…) AS ("Typed" text COLLATE
            // "ci"), by Table. Reading the column's store type here as well saw nothing either of them misses (#916).

            // A column of a derived table carries the table column its first input reads, and that one's collation; what the
            // source derived from all inputs is asked first (#1017).
            return _collatedColumns.TryGetValue((column.TableAlias, column.Name), out var derived) ? derived
                 : mapped is not null ? Collations.Of(mapped)
                 : Collatable(column) && _collatedSources.TryGetValue(column.TableAlias, out var source) ? source
                 // A text column whose type is not one of PostgreSQL's own text types, a domain over text, may carry a
                 // collation the model does not show: CREATE DOMAIN ci_text AS text COLLATE ci keeps it through the
                 // ARRAY[x]::text[] the operators are written with (#914). Unknown, so refused unless collated explicitly.
                 : Collatable(column) && StringSetCollation.UnknownTextType(column.TypeMapping?.StoreType, Named(column), InJson(column)) is { } unknown ? Collations.Of(unknown)
                 : Collations.Default;
        }

        /// <summary>
        /// Text, or a set or array of it: what carries a collation. Decided by what the mapping writes (#871), never by
        /// a store type's name: a <c>StringSet&lt;T&gt;</c> element converted to text is text in the column, and a
        /// string converted to a number or a date is not.
        /// </summary>
        private static bool Collatable(SqlExpression? expression)
            => expression is not null
            && (Held(expression) is var held && (held == typeof(string) || typeof(IEnumerable<string>).IsAssignableFrom(held))
             || StringSetCollation.IsStringSet(expression.Type));

        /// <summary>
        /// The property a column maps, <c>Post.Owner</c>, the property of a JSON document a column definition list reads,
        /// or the column's name where it is neither.
        /// </summary>
        private string Named(ColumnExpression column)
            => column.Column?.PropertyMappings.FirstOrDefault()?.Property is { } property
                ? property.DeclaringType.DisplayName() + "." + property.Name
                : _jsonProperties.TryGetValue((column.TableAlias, column.Name), out var read) ? read
                : column.Name;

        /// <summary>Whether a column is read from a JSON document through a column definition list.</summary>
        private bool InJson(ColumnExpression column) => _jsonProperties.ContainsKey((column.TableAlias, column.Name));

        /// <summary>The complex types of <paramref name="type"/>, nested ones included.</summary>
        private static IEnumerable<ITypeBase> Complex(ITypeBase type)
            => type.GetComplexProperties().SelectMany(complex => Complex(complex.ComplexType).Prepend(complex.ComplexType));

        /// <summary>
        /// The property of the JSON column <paramref name="document"/> that a column definition list reads as
        /// <paramref name="key"/>, <c>DomainMember.Typed</c>: of an owned type or a complex type mapped to that column.
        /// The key itself, quoted as a JSON property, where the document is not a mapped JSON column.
        /// </summary>
        private static string JsonProperty(Expression? document, string key)
        {
            if ((document as ColumnExpression ?? (document as JsonScalarExpression)?.Json as ColumnExpression) is { Column: { } container })
            {
                var model = container.Table.Model.Model;
                var types = model.GetEntityTypes().Cast<ITypeBase>()
                                 .Concat(model.GetEntityTypes().SelectMany(Complex))
                                 .Where(type => type.GetContainerColumnName() == container.Name
                                             && container.Table.EntityTypeMappings.Any(mapping => mapping.TypeBase == ((type as IComplexType)?.ComplexProperty.DeclaringType ?? type)
                                                                                               || mapping.TypeBase == (type as IEntityType)?.FindOwnership()?.PrincipalEntityType));
                foreach (var type in types)
                    if (type.GetProperties().FirstOrDefault(property => (property.GetJsonPropertyName() ?? property.Name) == key) is { } property)
                        return type.DisplayName() + "." + property.Name;
            }

            return $"the JSON property \"{key}\"";
        }

        /// <summary>The CLR type the expression's mapping writes into the column; its own type where it has no mapping.</summary>
        private static Type Held(SqlExpression expression)
            => expression.TypeMapping?.Converter?.ProviderClrType ?? expression.TypeMapping?.ClrType ?? expression.Type;

        /// <summary>
        /// Refuses <c>to_jsonb(set)</c> (or <c>to_json</c>) inside an <c>UPDATE</c> setter, naming the
        /// JSON path from the enclosing <c>jsonb_set</c> where there is one.
        /// </summary>
        /// <param name="column">The JSON column the setter writes.</param>
        /// <param name="value">What it writes, or a part of it.</param>
        /// <param name="path">Where in the document, for the message.</param>
        /// <param name="segments">The same, to look the property up.</param>
        /// <param name="literal">
        /// Whether the property written there holds a literal of the library, as the model says. It decides beside the value's
        /// own type: a value of the consumer's type a converter stores as a range is no range by its CLR type, and one copied
        /// from another property carries the document's mapping, so a JSON null went into a required property (#892).
        /// </param>
        private static void JsonSetter(ColumnExpression column, SqlExpression? value, string? path, IReadOnlyList<PathSegment>? segments = null, bool literal = false)
        {
            switch (value)
            {
                case null:
                    break;

                // Npgsql 11 writes jsonb_set_lax on PostgreSQL 16 and later when the value may be null.
                case SqlFunctionExpression { Name: "jsonb_set" or "jsonb_set_lax" or "json_set", Arguments: [var document, SqlConstantExpression { Value: var written }, var serialized, ..] } set:
                    JsonSetter(column, document, path, segments);
                    var named = written as IReadOnlyList<PathSegment> ?? (written as IEnumerable<PathSegment>)?.ToList();
                    var target = JsonDocumentCopy.WrittenTo(column, set) is { } property && JsonDocumentCopy.WrittenAs(property) is not null;

                    // A property of a document is copied as it is stored, r."Doc" -> 'MaybeSeats', with no to_jsonb: the
                    // JSON null of a nullable property, or the NULL of a missing one, is what the target then holds (#787).
                    // A date range copied so is behind the last-day test, CASE WHEN … THEN to_jsonb(<raise>) ELSE r."Doc" ->
                    // 'MaybeBlocks' END, which writes the copy on every row it doesn't raise on (#939).
                    if (CopiedAsStored(serialized) is { } copied
                     && (target || HoldsALiteral(copied))
                     && MayBeNull(copied, []) && TargetIsNullable(column, named ?? segments) is not true)
                        throw Refusal.MayBeNullIntoRequired(column.Name, named is null ? path : string.Join('.', named));

                    JsonSetter(column, serialized, named is null ? path : string.Join('.', named), named ?? segments, target);
                    break;

                // A null value, range or range set — a constant or a null parameter, which the provider's processing
                // has inlined as NULL by now — is written as a typed NULL (#327), which jsonb_set_lax stores as JSON
                // null, as SaveChanges does. On a nullable property that is the update asked for (#72); on one that
                // is not nullable the row would no longer load.
                case SqlFunctionExpression { Name: "to_jsonb" or "to_json", Arguments: [var serialized] }
                    when Unwrap(serialized) is SqlConstantExpression { Value: null } nothing
                      && (literal || HoldsALiteral(nothing)):
                    if (TargetIsNullable(column, segments) is not true) throw Refusal.NullIntoRequired(column.Name, path);
                    break;

                // A range or range set that is NULL on some row writes JSON null there: behind a CASE that can give NULL, as
                // in r => r.Id > 0 ? null : r.Doc.Period (#732), or read from a nullable column or a subquery that may
                // find no row (#787). So does a value set a converter writes as text (#1025). A value set written as its
                // array is refused below in any case.
                case SqlFunctionExpression { Name: "to_jsonb" or "to_json", Arguments: [var serialized] }
                    when Unwrap(serialized) is var maybe and not SqlConstantExpression
                      && !WritesSetArray(maybe) && (literal || HoldsALiteral(maybe)) && MayBeNull(maybe, []):
                    if (TargetIsNullable(column, segments) is not true) throw Refusal.MayBeNullIntoRequired(column.Name, path);
                    break;

                // Any other value set written as its array is the JSON array the document can't hold.
                case SqlFunctionExpression { Name: "to_jsonb" or "to_json", Arguments: [var serialized] } when WritesSetArray(Unwrap(serialized)):
                    throw Refusal.JsonSetter(column.Name, path);

                default:
                    foreach (var child in ChildCollector.Of(value))
                        if (child is SqlExpression sql) JsonSetter(column, sql, path, segments, literal);
                    break;
            }
        }

        /// <summary>
        /// Whether the property a JSON path names inside <paramref name="column"/> is nullable: the path is followed
        /// from the complex or owned type stored in that column, by JSON property name. <see langword="null"/> where
        /// the model doesn't say, which the caller treats as not nullable.
        /// </summary>
        private static bool? TargetIsNullable(ColumnExpression column, IReadOnlyList<PathSegment>? segments)
            => PathIsNullable(column, segments, containers: false);

        /// <summary>
        /// Whether reading the property a JSON path names inside <paramref name="column"/> may give NULL: the property
        /// is nullable, or the column or a complex type on the way to it is, where the path then leads nowhere (#792).
        /// <see langword="null"/> where the model doesn't say.
        /// </summary>
        private static bool? SourceMayBeNull(ColumnExpression column, IReadOnlyList<PathSegment>? segments)
            => PathIsNullable(column, segments, containers: true);

        private static bool? PathIsNullable(ColumnExpression column, IReadOnlyList<PathSegment>? segments, bool containers)
        {
            if (column.Column?.Table is not { } table || segments is not { Count: > 0 }
             || segments.Any(segment => segment.PropertyName is null)) return null;

            foreach (var root in table.EntityTypeMappings.Select(mapping => mapping.TypeBase))
            foreach (var container in Containers(root))
            {
                if (container.Type.GetContainerColumnName() != column.Name) continue;
                if (containers && (container.Nullable || column.IsNullable)) return true;

                ITypeBase current = container.Type;
                for (var i = 0; i < segments.Count - 1; i++)
                {
                    if (Nested(current, segments[i].PropertyName!) is not { } next) return null;
                    if (containers && next.Nullable) return true;
                    current = next.Type;
                }

                var last = segments[^1].PropertyName!;
                return current.GetProperties().FirstOrDefault(property => (property.GetJsonPropertyName() ?? property.Name) == last)?.IsNullable
                    ?? Nested(current, last)?.Nullable;
            }

            return null;
        }

        /// <summary>The complex properties and owned navigations of a type, each with the type it holds.</summary>
        private static IEnumerable<(ITypeBase Type, bool Nullable, string JsonName)> Children(ITypeBase type)
        {
            foreach (var complex in type.GetComplexProperties())
                yield return (complex.ComplexType, complex.IsNullable, complex.ComplexType.GetJsonPropertyName() ?? complex.Name);

            if (type is IEntityType entity)
                foreach (var navigation in entity.GetNavigations().Where(navigation => navigation.ForeignKey.IsOwnership && navigation.IsOnDependent is false))
                    yield return (navigation.TargetEntityType, !navigation.ForeignKey.IsRequiredDependent, navigation.TargetEntityType.GetJsonPropertyName() ?? navigation.Name);
        }

        private static IEnumerable<(ITypeBase Type, bool Nullable, string JsonName)> Containers(ITypeBase type)
            => Children(type).SelectMany(child => new[] { child }.Concat(Containers(child.Type)));

        private static (ITypeBase Type, bool Nullable, string JsonName)? Nested(ITypeBase type, string jsonName)
            => Children(type).Where(child => child.JsonName == jsonName).Select(child => ((ITypeBase, bool, string)?)child).FirstOrDefault();

        /// <summary>
        /// Whether <paramref name="function"/> is PostgreSQL's constructor of the range type it returns. It is not strict:
        /// a NULL bound leaves that side open, and the result is never NULL.
        /// </summary>
        private static bool IsRangeConstructor(SqlFunctionExpression function)
            => RangeTypeRegistry.TryGetByClrType(function.Type, out var definition, out var isSet) && !isSet && function.Name == definition.RangeStoreType;

        /// <summary>
        /// Whether <paramref name="value"/> may be NULL on some row: anything the model and the expression do not prove
        /// non-null (#787). <paramref name="known"/> holds the operands an enclosing <c>CASE</c> has tested with
        /// <c>IS NULL</c> or <c>IS NOT NULL</c> on the way to this value, which are not NULL here.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Until #787 only a NULL the query itself wrote counted, a NULL constant behind a <c>CASE</c> or a
        /// <c>COALESCE</c> (#732), and everything else was taken as a value: a nullable column, a nullable property of a
        /// document and a subquery over no row wrote JSON null into a required property, and the row no longer loaded.
        /// </para>
        /// <para>
        /// It runs after EF Core's nullability processing, so a NULL parameter is a NULL constant by now and a null
        /// test of a column that is not nullable is gone. A property of a document is nullable as the model declares
        /// the property the path names, and where the column or a complex type above it is nullable (#792); a <c>COALESCE</c> is NULL only where every argument is; a function declared
        /// never NULL is believed; a range constructor gives a value whatever its bounds are (#843); and any other operator or function is NULL where an operand is.
        /// </para>
        /// </remarks>
        private static bool MayBeNull(SqlExpression value, IReadOnlyList<SqlExpression> known)
        {
            value = Unwrap(value);
            if (known.Any(tested => tested.Equals(value))) return false;

            switch (value)
            {
                case SqlConstantExpression { Value: var constant }:
                    return constant is null;
                case SqlParameterExpression:
                    return false;
                case ColumnExpression column:
                    return column.IsNullable;
                case JsonScalarExpression { Json: ColumnExpression document, Path: var path } scalar:
                    return SourceMayBeNull(document, path) ?? scalar.IsNullable;
                case JsonScalarExpression scalar:
                    return scalar.IsNullable;
                case ScalarSubqueryExpression:
                    return true;
                case SqlFunctionExpression { Name: "COALESCE", Arguments: { Count: > 0 } arguments }:
                    return arguments.All(argument => MayBeNull(argument, known));
                case SqlFunctionExpression { IsNullable: false }:
                    return false;
                // int4range(r."Id", NULL, '[)'): an absent bound is a NULL argument, and the range is a value (#843).
                case SqlFunctionExpression constructor when IsRangeConstructor(constructor):
                    return false;

                case CaseExpression { Operand: null } conditional:
                {
                    // WHEN x IS NULL THEN … leaves x a value in every later branch, and WHEN x IS NOT NULL THEN … in its own.
                    var narrowed = known.ToList();
                    foreach (var clause in conditional.WhenClauses)
                    {
                        var tested = clause.Test is SqlUnaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual, Operand: var operand } test
                            ? (Operand: Unwrap(operand), IsNull: test.OperatorType == ExpressionType.Equal)
                            : ((SqlExpression Operand, bool IsNull)?)null;

                        if (MayBeNull(clause.Result, tested is { IsNull: false } ? [.. narrowed, tested.Value.Operand] : narrowed)) return true;
                        if (tested is { IsNull: true }) narrowed.Add(tested.Value.Operand);
                    }

                    return conditional.ElseResult is null || MayBeNull(conditional.ElseResult, narrowed);
                }

                case CaseExpression conditional:
                    return conditional.ElseResult is null || MayBeNull(conditional.ElseResult, known)
                        || conditional.WhenClauses.Any(clause => MayBeNull(clause.Result, known));

                default:
                    return ChildCollector.Of(value).OfType<SqlExpression>().Any(operand => MayBeNull(operand, known));
            }
        }

        /// <summary>
        /// Whether <paramref name="value"/> is a value set its mapping writes as the set's PostgreSQL array, which
        /// <c>to_jsonb</c> turns into a JSON array where the document holds the set's literal string: one whose mapping
        /// writes a set's literal (<see cref="JsonDocumentCopy.WrittenAs(RelationalTypeMapping, Type)"/>), the set's own
        /// or the library's mapping a converter of the consumer's goes through, whatever its CLR type; and any value of
        /// a set type, unless its mapping's value converter writes text (#1025). Only that is a positive pass: the
        /// document then holds the converter's text, which <c>to_jsonb</c> writes as a JSON string. A set with no
        /// mapping, or one of a class nobody has listed, is refused as before.
        /// </summary>
        private static bool WritesSetArray(SqlExpression value)
            => value.TypeMapping is { } mapping && JsonDocumentCopy.WrittenAs(mapping, value.Type) is { } written && SetTypeRegistry.TryGetByClrType(written, out _)
            || IsSet(value) && !WritesText(value.TypeMapping);

        /// <summary>Whether <paramref name="mapping"/> has a value converter that writes text.</summary>
        private static bool WritesText(RelationalTypeMapping? mapping)
            => mapping?.Converter is { } converter && (Nullable.GetUnderlyingType(converter.ProviderClrType) ?? converter.ProviderClrType) == typeof(string);

        private static SqlExpression Unwrap(SqlExpression expression)
            => expression is SqlUnaryExpression { OperatorType: ExpressionType.Convert } convert ? Unwrap(convert.Operand) : expression;

        /// <summary>
        /// The property of a document a setter copies as it is stored, bare or behind the test
        /// <c>LastDateUpdateRefusal</c> puts around a date range: a <c>CASE</c> whose one branch raises through
        /// <c>to_jsonb</c> and whose <c>ELSE</c> is the copy. A property behind a consumer's converter is tested as a part of
        /// the document, in a further <c>CASE jsonb_typeof(…) WHEN 'object' THEN … ELSE</c> the copy <c>END</c>
        /// (<see cref="JsonDocumentCopy.Refused"/>).
        /// </summary>
        private static JsonScalarExpression? CopiedAsStored(SqlExpression serialized)
            => Unwrap(serialized) switch
            {
                JsonScalarExpression copied => copied,
                CaseExpression { Operand: null, WhenClauses: [{ Result: SqlFunctionExpression { Name: "to_jsonb" or "to_json" } }], ElseResult: JsonScalarExpression copied } => copied,
                CaseExpression { Operand: not null, WhenClauses: [{ Result: var tested }], ElseResult: JsonScalarExpression copied } when CopiedAsStored(tested) is not null => copied,
                _ => null
            };
    }

    /// <summary>
    /// Builds every canonical placeholder: in canonical form where the consumer can see order or
    /// duplicates, and in the cheaper multiset form where it cannot.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The multiset form is <c>array_cat(a, b)</c> for <c>Union</c> and <c>Add</c>, and the filter without
    /// <c>DISTINCT ON</c> and <c>ORDER BY</c> for <c>Intersect</c> and <c>Except</c>. It is written for an
    /// operand of <c>@&gt;</c>, <c>&lt;@</c> and <c>&amp;&amp;</c>, under <c>cardinality(…) = 0</c> and a null
    /// test, for a column of the outermost <c>SELECT</c> unless that <c>SELECT</c> groups or deduplicates
    /// (the read canonicalizes), and for the operands of a placeholder, which the form built around them
    /// canonicalizes. A <c>CASE</c>, a <c>COALESCE</c> and <c>array_remove</c> pass it on to what they may
    /// return. The canonical subquery costs about 1.5 µs a row over ten elements, roughly fifteen times a
    /// bare <c>array_cat</c> (PostgreSQL 16, #478), which is what the multiset form saves.
    /// </para>
    /// <para>
    /// It runs after EF Core's alias pass, which reads every alias as one letter and a number, so the
    /// two-letter <c>vrN</c> aliases it chooses can neither break that pass nor collide with an alias EF
    /// Core generated. Neither EF Core nor Npgsql has a node for <c>DISTINCT ON</c>, so that projection is
    /// a <see cref="SqlFragmentExpression"/> naming its alias, which is final by now. Npgsql's <c>ANY</c>
    /// node insists on an enumerable CLR type, which a value set deliberately is not, so the filters test
    /// containment, <c>b @&gt; ARRAY[x]</c>, which also answers <c>false</c> rather than NULL against a
    /// NULL element of <c>b</c>.
    /// </para>
    /// </remarks>
    private sealed class CanonicalExpander(IRelationalTypeMappingSource typeMappingSource) : ExpressionVisitor
    {
        private readonly RelationalTypeMapping? _boolMapping = typeMappingSource.FindMapping(typeof(bool));

        private int _aliases;

        /// <summary>Visits a whole query, update or delete.</summary>
        public Expression Root(Expression expression)
        {
            // The outermost SELECT's columns are read, and reading canonicalizes, unless the SELECT
            // compares them first.
            if (expression is not SelectExpression { IsDistinct: false, GroupBy.Count: 0 } select)
                return Visit(expression);

            return select.Update(
                [.. select.Tables.Select(table => (TableExpressionBase)Visit(table))],
                (SqlExpression?)Visit(select.Predicate),
                select.GroupBy,
                (SqlExpression?)Visit(select.Having),
                [.. select.Projection.Select(projection => projection.Update(Multiset(projection.Expression)))],
                [.. select.Orderings.Select(ordering => (OrderingExpression)Visit(ordering))],
                (SqlExpression?)Visit(select.Offset),
                (SqlExpression?)Visit(select.Limit));
        }

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                case PgBinaryExpression { OperatorType: PgExpressionType.Contains or PgExpressionType.ContainedBy or PgExpressionType.Overlaps } containment:
                    return containment.Update(Multiset(containment.Left), Multiset(containment.Right));

                // IsEmpty: a multiset is empty exactly when its canonical form is.
                case SqlBinaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual } comparison
                    when CardinalityComparedWithZero(comparison) is { } counted:
                    return comparison.Update(Counted(comparison.Left, counted), Counted(comparison.Right, counted));

                // IS NULL, IS NOT NULL: a multiset is NULL exactly when its canonical form is, and a bridged
                // multirange exactly when its set is. A bridged array is NULL exactly when its range set is too, but
                // building it raises for an unbounded range, as memory throws, so a lone test builds it (#736).
                case SqlUnaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual } nullTest:
                    return nullTest.Update(Multiset(BridgedSet(nullTest.Operand, raising: false) ?? nullTest.Operand));

                // Beside an operand that builds the same bridged array, its null test reads the range set: the
                // other operand raises where the bridge would, so the array is built once per row (#736).
                case SqlBinaryExpression { OperatorType: ExpressionType.AndAlso or ExpressionType.OrElse } logical:
                    return Logical(logical);

                case SqlFunctionExpression { Name: var name } placeholder when IsCanonical(name):
                    return Build(placeholder, canonical: true);

                case SqlFunctionExpression { Name: RangeBridge, Arguments: [var bridged] } placeholder:
                    return Bridge(placeholder, bridged);

                case SqlFunctionExpression { Name: ValueBridge, Arguments: [var ranges] } placeholder:
                    return Values(placeholder, ranges, canonical: true);

                default:
                    return base.VisitExtension(node);
            }
        }

        private SqlExpression Counted(SqlExpression side, SqlExpression counted)
            => side is SqlFunctionExpression { Name: "cardinality" } cardinality
                ? cardinality.Update(cardinality.Instance, [Multiset(counted)])
                : (SqlExpression)Visit(side);

        /// <summary>An expression whose consumer ignores order and duplicates.</summary>
        private SqlExpression Multiset(SqlExpression expression) => expression switch
        {
            SqlFunctionExpression { Name: var name } placeholder when IsCanonical(name) => Build(placeholder, canonical: false),

            SqlFunctionExpression { Name: ValueBridge, Arguments: [var ranges] } placeholder => Values(placeholder, ranges, canonical: false),

            CaseExpression conditional => conditional.Update(
                (SqlExpression?)Visit(conditional.Operand),
                [.. conditional.WhenClauses.Select(clause => new CaseWhenClause((SqlExpression)Visit(clause.Test), Multiset(clause.Result)))],
                conditional.ElseResult is null ? null : Multiset(conditional.ElseResult)),

            SqlFunctionExpression { Name: "COALESCE", Arguments: { } arguments } coalesce
                => coalesce.Update(coalesce.Instance, [.. arguments.Select(Multiset)]),

            SqlFunctionExpression { Name: "array_remove", Arguments: [var input, var element] } remove when IsSet(remove)
                => remove.Update(remove.Instance, [Multiset(input), (SqlExpression)Visit(element)]),

            _ => (SqlExpression)Visit(expression)
        };

        private SqlExpression Build(SqlFunctionExpression placeholder, bool canonical)
        {
            var definition = SetTypeRegistry.TryGetByClrType(placeholder.Type, out var found)
                ? found
                : throw new InvalidOperationException($"No value set type is registered for '{placeholder.Type}'.");

            // What is built around the operands canonicalizes them, so they need only be multisets.
            var left  = Multiset(placeholder.Arguments![0]);
            var right = Multiset(placeholder.Arguments[1]);

            switch (placeholder.Name)
            {
                case CanonicalUnion or CanonicalAdd:
                    var concatenation = new SqlFunctionExpression(
                        "array_cat", [left, placeholder.Name is CanonicalAdd ? Singleton(right, definition) : right],
                        nullable: false, argumentsPropagateNullability: [false, false], placeholder.Type, placeholder.TypeMapping);
                    return canonical ? Subquery(concatenation, filter: null, canonical: true, definition, placeholder) : concatenation;

                case CanonicalIntersect:
                    return Subquery(left, x => Contains(right, x, definition), canonical, definition, placeholder);

                case CanonicalExcept:
                    return Subquery(left, x => new SqlUnaryExpression(ExpressionType.Not, Contains(right, x, definition), typeof(bool), _boolMapping),
                                    canonical, definition, placeholder);

                default:
                    throw new InvalidOperationException($"No canonical set operation is named '{placeholder.Name}'. This is a bug in CodoMetis.ValueRanges.");
            }
        }

        /// <summary>
        /// <c>ARRAY((SELECT DISTINCT ON (vrN.x) vrN.x FROM unnest(source) WITH ORDINALITY AS vrN(x)
        /// WHERE vrN.x IS NOT NULL [AND filter] ORDER BY vrN.x, vrN.ordinality))</c>, or without the
        /// <c>DISTINCT ON</c>, the ordinality and the <c>ORDER BY</c> as a multiset.
        /// </summary>
        /// <remarks>
        /// A text family sorts and deduplicates by <c>convert_to(vrN.x, 'UTF8')</c> in place of <c>vrN.x</c>
        /// (<see cref="ISetTypeDefinition.SortsByUtf8Bytes"/>): <c>bytea</c> compares bytes, and the bytes
        /// of UTF-8 are in code point order, the order a string set has in memory (#479). Two strings have
        /// the same UTF-8 bytes exactly when they are the same string, so the <c>DISTINCT ON</c> folds what
        /// memory folds, under any collation.
        /// </remarks>
        private SqlExpression Subquery(
            SqlExpression source, Func<ColumnExpression, SqlExpression>? filter, bool canonical, ISetTypeDefinition definition,
            SqlFunctionExpression placeholder)
        {
            var alias          = "vr" + (_aliases++).ToString(CultureInfo.InvariantCulture);
            var elementMapping = definition.ElementTypeMapping
                              ?? typeMappingSource.FindMapping(definition.ElementClrType, definition.ElementStoreType);
            var x              = new ColumnExpression("x", alias, definition.ElementClrType, elementMapping, nullable: true);

            // A set never holds NULL: one another tool stored is dropped, as the read would refuse it.
            SqlExpression predicate = new SqlUnaryExpression(ExpressionType.NotEqual, x, typeof(bool), _boolMapping);
            if (filter is not null)
                predicate = new SqlBinaryExpression(ExpressionType.AndAlso, predicate, filter(x), typeof(bool), _boolMapping);

            // The key the elements are sorted and deduplicated by, as a node and as the text the
            // DISTINCT ON fragment needs: PostgreSQL wants the two spelled alike.
            var (key, keySql) = definition.SortsByUtf8Bytes
                ? ((SqlExpression)new SqlFunctionExpression(
                       "convert_to", [x, new SqlConstantExpression("UTF8", typeMappingSource.FindMapping(typeof(string)))],
                       nullable: true, argumentsPropagateNullability: [true, false], typeof(byte[]), typeMappingSource.FindMapping(typeof(byte[]))),
                   $"convert_to({alias}.{x.Name}, 'UTF8')")
                : (x, $"{alias}.{x.Name}");

            var select = canonical
                ? new SelectExpression(
                    alias: null,
                    tables: [new PgUnnestExpression(alias, source, x.Name, withOrdinality: true)],
                    predicate: predicate,
                    groupBy: [],
                    having: null,
                    projections: [new ProjectionExpression(
                        new SqlFragmentExpression($"DISTINCT ON ({keySql}) {alias}.{x.Name}", x.Type, elementMapping), "")],
                    distinct: false,
                    orderings:
                    [
                        new OrderingExpression(key, ascending: true),
                        new OrderingExpression(
                            new ColumnExpression("ordinality", alias, typeof(long), typeMappingSource.FindMapping(typeof(long)), nullable: false),
                            ascending: true)
                    ],
                    offset: null,
                    limit: null,
                    sqlAliasManager: new SqlAliasManager())
                : new SelectExpression(
                    alias: null,
                    tables: [new PgUnnestExpression(alias, source, x.Name, withOrdinality: false)],
                    predicate: predicate,
                    groupBy: [],
                    having: null,
                    projections: [new ProjectionExpression(x, x.Name)],
                    distinct: false,
                    orderings: [],
                    offset: null,
                    limit: null,
                    sqlAliasManager: new SqlAliasManager());

            return new SqlFunctionExpression(
                "ARRAY", [new ScalarSubqueryExpression(select)], nullable: false, argumentsPropagateNullability: [false],
                placeholder.Type, placeholder.TypeMapping);
        }

        /// <summary>
        /// <c>COALESCE((SELECT range_agg(&lt;range&gt;(vrN.x, vrN.x, '[]')) FROM unnest(set) AS vrN(x) WHERE vrN.x IS
        /// NOT NULL), '{}')</c>: the multirange holding exactly the set's values, which is what
        /// <c>ToRangeSet()</c> returns in memory (#487).
        /// </summary>
        /// <remarks>
        /// <para>
        /// <c>range_agg</c> merges overlapping and adjacent ranges, so consecutive values become one range
        /// whatever the array's order and repeats: the operand need only be a multiset. Over no rows it is
        /// NULL, where memory answers the empty range set, hence the <c>COALESCE</c>. A NULL element another
        /// tool stored would build <c>&lt;range&gt;(NULL, NULL, '[]')</c>, which is <c>(,)</c>, the whole domain,
        /// so it is dropped, as a set never holds one. Measured on PostgreSQL 16 and 18.
        /// </para>
        /// <para>
        /// <b>At a domain's end the range is the one this library stores for <c>[x,x]</c></b>, and where that
        /// has no stored form the query fails as storing it does. <c>int4range(2147483647, 2147483647, '[]')</c>
        /// raises <c>22003</c>, as saving <c>[int.MaxValue,int.MaxValue]</c> does: the canonical form needs
        /// <c>x + 1</c>. Writing it as <c>[2147483647,)</c> instead would load as an unbounded range where
        /// memory holds a finite one. A date at an extreme, which Npgsql writes as an infinity, becomes
        /// <c>[infinity,infinity]</c>, which no date is next to, so it stays apart from its neighbour until
        /// the row is read (<c>docs/architecture.md#domain-width-and-the-boundary</c>).
        /// </para>
        /// </remarks>
        private SqlExpression Bridge(SqlFunctionExpression placeholder, SqlExpression bridged)
        {
            var set = SetTypeRegistry.TryGetByClrType(bridged.Type, out var foundSet)
                ? foundSet
                : throw new InvalidOperationException($"No value set type is registered for '{bridged.Type}'.");
            var range = RangeTypeRegistry.TryGetByClrType(placeholder.Type, out var foundRange, out var isRangeSet) && isRangeSet
                ? foundRange
                : throw new InvalidOperationException($"No range set type is registered for '{placeholder.Type}'.");

            var alias          = "vr" + (_aliases++).ToString(CultureInfo.InvariantCulture);
            var elementMapping = set.ElementTypeMapping ?? typeMappingSource.FindMapping(set.ElementClrType, set.ElementStoreType);
            var x              = new ColumnExpression("x", alias, set.ElementClrType, elementMapping, nullable: true);

            var aggregate = new SqlFunctionExpression(
                "range_agg", [ElementRange(x, range, elementMapping)], nullable: true, argumentsPropagateNullability: [false],
                placeholder.Type, placeholder.TypeMapping);

            var select = new SelectExpression(
                alias: null,
                tables: [new PgUnnestExpression(alias, Multiset(bridged), x.Name, withOrdinality: false)],
                predicate: new SqlUnaryExpression(ExpressionType.NotEqual, x, typeof(bool), _boolMapping),
                groupBy: [],
                having: null,
                projections: [new ProjectionExpression(aggregate, "")],
                distinct: false,
                orderings: [],
                offset: null,
                limit: null,
                sqlAliasManager: new SqlAliasManager());

            return new SqlFunctionExpression(
                "COALESCE",
                [new ScalarSubqueryExpression(select), new SqlConstantExpression(range.EmptyRangeSet, placeholder.Type, placeholder.TypeMapping)],
                nullable: false, argumentsPropagateNullability: [false, false], placeholder.Type, placeholder.TypeMapping);
        }

        /// <summary>
        /// The operand of a bridge as the translator wrote it, <c>CASE WHEN set IS NULL THEN NULL ELSE
        /// &lt;placeholder&gt;(set) END</c> (or the same over a range set, #650), or <see langword="null"/> for
        /// anything else. That expression is NULL exactly when its operand is, so a null test reads the operand
        /// and the subquery is not run to answer it.
        /// EF Core writes such a test beside every predicate over a nullable operand
        /// (<c>x IS NOT NULL AND x @&gt; …</c>), which would otherwise aggregate each row's set twice.
        /// </summary>
        /// <remarks>
        /// The bridge from a range set to a value set raises for an unbounded range (<c>Cannot enumerate</c>), as
        /// memory throws, so its null test reads the operand only when <paramref name="raising"/> says that the
        /// bridge is built beside it (<see cref="Logical"/>); a lone <c>ToDateSet() != null</c> answered for a set
        /// holding <c>(,)</c> where memory throws (#736). The other bridge, <c>ToRangeSet()</c>, raises only where
        /// memory answers (<c>int.MaxValue</c>), so skipping it there is the closer answer.
        /// </remarks>
        private static SqlExpression? BridgedSet(SqlExpression expression, bool raising)
            => expression is CaseExpression
               {
                   Operand: null,
                   WhenClauses: [{ Test: SqlUnaryExpression { OperatorType: ExpressionType.Equal, Operand: var tested }, Result: SqlConstantExpression { Value: null } }],
                   ElseResult: SqlFunctionExpression { Name: RangeBridge or ValueBridge, Arguments: [var bridged] } bridge
               } && tested.Equals(bridged) && (bridge.Name == RangeBridge || raising)
                ? bridged
                : null;

        /// <summary>
        /// An <c>AND</c> or an <c>OR</c> visited, where a null test of a bridged array reads the range set when the
        /// other operand builds the array on every row the test doesn't settle: <c>IS NOT NULL</c> under <c>AND</c>
        /// and <c>IS NULL</c> under <c>OR</c>, which don't decide the row for a set that isn't NULL, so the other
        /// operand is evaluated and raises where the bridge would (#736). The other two, <c>IS NULL</c> under
        /// <c>AND</c> and <c>IS NOT NULL</c> under <c>OR</c>, decide the row for every set that isn't NULL, so they
        /// build the array.
        /// </summary>
        /// <remarks>
        /// Another link of the chain must build it wherever memory would have run the test (#794). Before the test
        /// that is any link, since memory ran them all on its way to the test. After it, it is the next link only,
        /// which memory runs next; a null test of the same set in between doesn't settle the row either, and EF Core
        /// writes one before every predicate over a nullable operand. And the use must not sit where it can be
        /// skipped: inside a chain of the other operator, <c>r.Id &gt; 0 || set == r.Stored</c>, a <c>CASE</c> or a
        /// <c>COALESCE</c>. There the test read the range set, the other operand settled without the array, and the
        /// query answered for an unbounded range where memory throws.
        /// </remarks>
        private SqlExpression Logical(SqlBinaryExpression logical)
        {
            var chain = logical.OperatorType;
            var links = Links(logical, chain).ToList();
            var next  = 0;
            return Rebuilt(logical);

            SqlExpression Rebuilt(SqlExpression expression)
                => expression is SqlBinaryExpression nested && nested.OperatorType == chain
                    ? nested.Update(Rebuilt(nested.Left), Rebuilt(nested.Right))
                    : Link(next++);

            SqlExpression Link(int at)
                => links[at] is SqlUnaryExpression nullTest && Unsettling(nullTest, chain)
                && BridgedSet(nullTest.Operand, raising: true) is { } bridged
                && (links.Take(at).Any(link => Builds(link, nullTest.Operand, bridged))
                 || Builds(Next(links.Skip(at + 1), chain, nullTest.Operand, bridged), nullTest.Operand, bridged))
                    ? nullTest.Update(Multiset(bridged))
                    : (SqlExpression)Visit(links[at]);
        }

        /// <summary>A null test that can't settle a chain for an operand that isn't NULL: <c>IS NOT NULL</c> under <c>AND</c>, <c>IS NULL</c> under <c>OR</c>.</summary>
        private static bool Unsettling(SqlUnaryExpression test, ExpressionType chain)
            => (test.OperatorType, chain) is (ExpressionType.NotEqual, ExpressionType.AndAlso) or (ExpressionType.Equal, ExpressionType.OrElse);

        /// <summary>
        /// Whether <paramref name="link"/> builds <paramref name="bridge"/> whenever it is evaluated, for a set that
        /// isn't NULL: it uses the bridge outside a <c>CASE</c> or a <c>COALESCE</c>, or it is itself a chain whose
        /// first link does, as in the <c>set IS NOT NULL AND set @&gt; …</c> EF Core writes for a nullable operand.
        /// </summary>
        private static bool Builds(SqlExpression? link, SqlExpression bridge, SqlExpression bridged)
            => link switch
            {
                null => false,
                SqlBinaryExpression { OperatorType: (ExpressionType.AndAlso or ExpressionType.OrElse) and var chain } nested
                    => Builds(Next(Links(nested, chain), chain, bridge, bridged), bridge, bridged),
                _ => BridgeUse.In(link, bridge)
            };

        /// <summary>The first of <paramref name="links"/> that isn't a null test of the set which leaves the chain open.</summary>
        private static SqlExpression? Next(IEnumerable<SqlExpression> links, ExpressionType chain, SqlExpression bridge, SqlExpression bridged)
            => links.SkipWhile(link => link is SqlUnaryExpression between && Unsettling(between, chain)
                                    && (between.Operand.Equals(bridged) || between.Operand.Equals(bridge)))
                    .FirstOrDefault();

        /// <summary>The links of <paramref name="expression"/> as a chain of <paramref name="chain"/>, in the order written.</summary>
        private static IEnumerable<SqlExpression> Links(SqlExpression expression, ExpressionType chain)
            => expression is SqlBinaryExpression nested && nested.OperatorType == chain
                ? Links(nested.Left, chain).Concat(Links(nested.Right, chain))
                : [expression];

        /// <summary>
        /// Whether an expression uses a bridge other than in a null test of it, and wherever it is evaluated: a use
        /// inside an <c>AND</c>, an <c>OR</c>, a <c>CASE</c> or a <c>COALESCE</c> may be skipped, so it doesn't count.
        /// Neither does one in a subquery, which may return no rows and never reach it (#798), nor one among the
        /// values of an <c>IN</c> list, which stops at the first match.
        /// </summary>
        private sealed class BridgeUse(SqlExpression bridge) : ExpressionVisitor
        {
            private bool _found;

            public static bool In(SqlExpression expression, SqlExpression bridge)
            {
                var use = new BridgeUse(bridge);
                use.Visit(expression);
                return use._found;
            }

            public override Expression? Visit(Expression? node)
            {
                if (_found || node is null) return node;
                if (node is SqlUnaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual } test && test.Operand.Equals(bridge))
                    return node;
                if (node.Equals(bridge))
                {
                    _found = true;
                    return node;
                }

                // Only a scalar expression evaluates its operands once for the row. Anything else the walk reaches is
                // a query of its own: the SELECT under an EXISTS, an IN or a scalar subquery.
                if (node is not SqlExpression
                         or SqlBinaryExpression { OperatorType: ExpressionType.AndAlso or ExpressionType.OrElse }
                         or CaseExpression
                         or SqlFunctionExpression { Name: "COALESCE" })
                    return node;

                if (node is InExpression { Item: var item })
                {
                    Visit(item);
                    return node;
                }

                return base.Visit(node);
            }
        }

        /// <summary>
        /// <c>ARRAY((SELECT vrN.x FROM unnest(ranges) AS vrM(r) CROSS JOIN generate_series(first, last) AS vrN(x)
        /// ORDER BY vrN.x))</c>: every value the ranges hold, in order, which is what <c>ToInt32Set()</c> and its
        /// siblings return in memory (#650). Without the <c>ORDER BY</c> where the consumer ignores order.
        /// </summary>
        /// <remarks>
        /// <para>
        /// PostgreSQL stores a multirange sorted, disjoint and with no adjacent ranges, so the values come out without
        /// repeats; the <c>ORDER BY</c> makes their order a guarantee rather than the plan's. The empty range set
        /// is <c>'{}'</c>. Each range's series, with its unbounded ranges, extremes and sentinels, is
        /// <see cref="RangeSeries"/>'s; the <c>DISTINCT</c> keeps one value where a sentinel and the extreme another
        /// tool wrote read as the same date.
        /// </para>
        /// </remarks>
        private SqlExpression Values(SqlFunctionExpression placeholder, SqlExpression ranges, bool canonical)
        {
            var set = SetTypeRegistry.TryGetByClrType(placeholder.Type, out var foundSet)
                ? foundSet
                : throw new InvalidOperationException($"No value set type is registered for '{placeholder.Type}'.");
            var range = RangeTypeRegistry.TryGetByClrType(ranges.Type, out var foundRange, out var isRangeSet) && isRangeSet
                ? foundRange
                : throw new InvalidOperationException($"No range set type is registered for '{ranges.Type}'.");

            var rangeAlias = "vr" + (_aliases++).ToString(CultureInfo.InvariantCulture);
            var r          = new ColumnExpression("r", rangeAlias, range.RangeClrType, range.RangeTypeMapping, nullable: false);
            var series     = RangeSeries.Build(r, range, "vr" + (_aliases++).ToString(CultureInfo.InvariantCulture), typeMappingSource);
            var (x, value) = (series.Column, series.Value);

            var select = new SelectExpression(
                alias: null,
                tables:
                [
                    new PgUnnestExpression(rangeAlias, Multiset(ranges), r.Name, withOrdinality: false),
                    new CrossJoinExpression(series.Table)
                ],
                predicate: null,
                groupBy: [],
                having: null,
                projections: [new ProjectionExpression(value, x.Name)],
                // A finite first or last date another tool wrote reads as the extreme, beside the sentinel's own.
                distinct: canonical && series.HasSentinels,
                orderings: canonical ? [new OrderingExpression(series.HasSentinels ? value : x, ascending: true)] : [],
                offset: null,
                limit: null,
                sqlAliasManager: new SqlAliasManager());

            return new SqlFunctionExpression(
                "ARRAY", [new ScalarSubqueryExpression(select)], nullable: false, argumentsPropagateNullability: [false],
                placeholder.Type, placeholder.TypeMapping);
        }

        private SqlExpression Function(string name, IReadOnlyList<SqlExpression> arguments, Type type, RelationalTypeMapping? mapping)
            => new SqlFunctionExpression(name, arguments, nullable: true, argumentsPropagateNullability: arguments.Select(_ => true).ToArray(), type, mapping);

        private SqlExpression Or(SqlExpression left, SqlExpression right)
            => new SqlBinaryExpression(ExpressionType.OrElse, left, right, typeof(bool), _boolMapping);

        /// <summary>
        /// The range one element stands for: <c>&lt;range&gt;(x, x, '[]')</c>, or for a type whose element spans
        /// several store values (<see cref="CoarseUpperBound"/>, a month of dates) the span from <c>x</c> to
        /// the next element.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A <c>YearMonthSet</c> holds the first day of each month, so <c>daterange(x, x, '[]')</c> would be
        /// one day a month and consecutive months would never merge. The month is <c>daterange(x, CAST(x +
        /// INTERVAL '1 month' AS date), '[)')</c>, the form a <c>YearMonthRange</c> column stores.
        /// </para>
        /// <para>
        /// Two elements don't step. 9999-12 ends on the date Npgsql writes as <c>infinity</c>, so a stored
        /// <c>[9999-12,9999-12]</c> is <c>[9999-12-01,infinity]</c>, and the stepped <c>[9999-12-01,10000-01-01)</c>
        /// would not load; with <c>Npgsql.DisableDateTimeInfinityConversions</c> the stepped form is the
        /// stored one, so that arm is left out. And -9998-01 is itself stored as <c>-infinity</c>, which no
        /// interval moves: the span would be empty and the month would vanish from the result. It becomes
        /// <c>[-infinity,-infinity]</c>, which answers every predicate as memory does and fails on load, as
        /// saving <c>[-9998-01,-9998-01]</c> fails (its last day is before PostgreSQL's first). The same arm
        /// keeps an <c>infinity</c> another tool wrote from vanishing. Measured on PostgreSQL 16 and 18.
        /// </para>
        /// </remarks>
        private SqlExpression ElementRange(ColumnExpression x, IRangeTypeDefinition range, RelationalTypeMapping? elementMapping)
        {
            var closed = Range(x, x, "[]");
            if (range.CoarseUpperBound is not { } coarse) return closed;

            // date + interval is a timestamp, typed as one so the cast back to the subtype is written.
            var next = new SqlUnaryExpression(
                ExpressionType.Convert,
                new SqlBinaryExpression(
                    ExpressionType.Add, x, new SqlFragmentExpression($"INTERVAL '{coarse.Step}'", typeof(object), null),
                    typeof(DateTime), typeMappingSource.FindMapping(typeof(DateTime), "timestamp without time zone")),
                x.Type, elementMapping);

            var arms = new List<CaseWhenClause>
            {
                new(new SqlUnaryExpression(
                        ExpressionType.Not,
                        new SqlFunctionExpression("isfinite", [x], nullable: true, argumentsPropagateNullability: [true], typeof(bool), _boolMapping),
                        typeof(bool), _boolMapping),
                    closed)
            };
            if (StoreTemporal.InfinityConversions)
                arms.Add(new CaseWhenClause(
                    new SqlBinaryExpression(ExpressionType.Equal, x, new SqlConstantExpression(coarse.Last, x.Type, elementMapping), typeof(bool), _boolMapping),
                    Range(x, new SqlFragmentExpression("'infinity'", x.Type, elementMapping), "[]")));

            return new CaseExpression(arms, Range(x, next, "[)"));

            SqlExpression Range(SqlExpression lower, SqlExpression upper, string bounds) => new SqlFunctionExpression(
                range.RangeStoreType,
                [lower, upper, new SqlConstantExpression(bounds, typeMappingSource.FindMapping(typeof(string)))],
                nullable: false, argumentsPropagateNullability: [false, false, false], range.RangeClrType, range.RangeTypeMapping);
        }

        /// <summary><c>set @&gt; ARRAY[x]</c>.</summary>
        private SqlExpression Contains(SqlExpression set, ColumnExpression x, ISetTypeDefinition definition)
            => new PgBinaryExpression(PgExpressionType.Contains, set, Singleton(x, definition), typeof(bool), _boolMapping);

        private static PgNewArrayExpression Singleton(SqlExpression element, ISetTypeDefinition definition)
            => new([element], definition.ElementClrType.MakeArrayType(), definition.SetTypeMapping);
    }

    private sealed class ChildCollector : ExpressionVisitor
    {
        private readonly List<Expression> _children = [];

        public static List<Expression> Of(Expression node)
        {
            var collector = new ChildCollector();
            collector.Collect(node);
            return collector._children;
        }

        private void Collect(Expression node) => base.VisitExtension(node);

        public override Expression? Visit(Expression? node)
        {
            if (node is not null) _children.Add(node);
            return node;
        }
    }

    private static class Refusal
    {
        // Until 10.0.0 a value that may be NULL on some row got a second reason: jsonb_set returned NULL
        // for a NULL value, so the UPDATE wrote NULL as the whole document. Npgsql 11 writes such a value
        // through jsonb_set_lax (PostgreSQL 16 and later) or coalesces it to JSON null, which sets the
        // property to JSON null as SaveChanges does, so only the JSON array is left to refuse.
        public static InvalidOperationException JsonSetter(string column, string? path) => new(
            $"'ExecuteUpdate' cannot set the value set '{column}{(path is null ? "" : "." + path)}' inside a JSON column. "
          + "EF Core writes it with PostgreSQL's to_jsonb, which stores a JSON array where the document holds the "
          + "set's literal string, so the row would no longer load and queries on the property would fail. "
          + $"Load the entity and save it with SaveChanges, or set the whole JSON property (SetProperty(e => e.{column}, …)) "
          + "or a whole complex property that contains the set.");

        public static InvalidOperationException Collation(string collation) => new(
            $"A string set cannot be compared under the collation '{collation}' (EF.Functions.Collate). A string set "
          + "compares its elements ordinally in memory, and under a case- or accent-insensitive collation Contains, the "
          + "subset operators, == and Remove would answer differently in the database. Use \"C\", or compare in memory.");

        public static InvalidOperationException ElementCollation(string collation) => new(
            $"A string set cannot be compared with a value under the collation '{collation}', which the value takes from its "
          + "column or from EF.Functions.Collate. PostgreSQL compares under the collation of either side, so under a case- "
          + "or accent-insensitive one Contains, the subset operators, == and Remove would answer differently from memory, "
          + "which compares ordinally, and Remove in ExecuteUpdate would delete elements memory keeps. Collate the value "
          + "with EF.Functions.Collate(value, \"C\"), or compare in memory.");

        /// <summary>What a function's result is called where a column's property would be named.</summary>
        public const string ResultOf = "the result of ";

        public static InvalidOperationException UnknownTextType(string storeType, string? column, bool json) => column?.StartsWith(ResultOf, StringComparison.Ordinal) == true
            ? new InvalidOperationException(
                $"A string set cannot be compared with {column}, whose type '{storeType}' is not one of PostgreSQL's text types. A domain "
              + "over text can carry a collation the model does not show, and PostgreSQL compares under it, so under a case- or "
              + "accent-insensitive one Contains, the subset operators, == and Remove would answer differently from memory, which "
              + "compares ordinally. Collate the value with EF.Functions.Collate(value, \"C\"). "
              + $"If '{storeType}' is a PostgreSQL enum type, which has no collation, map the function with HasStoreType(\"text\") instead "
              + "(docs/efcore.md#store-a-value-set-in-an-array-column).")
            : new(
            $"A string set cannot be compared with {(column is null ? "a value" : column.StartsWith("the ", StringComparison.Ordinal) ? column : $"'{column}'")}, "
          + $"whose column type '{storeType}' is not one of PostgreSQL's text types. A domain over text can carry a collation the "
          + "model does not show, and PostgreSQL compares under it, so under a case- or accent-insensitive one Contains, the "
          + "subset operators, == and Remove would answer differently from memory, which compares ordinally. "
          + (json
              // Npgsql reads a JSON property through a column definition list, which takes the column type and not UseCollation.
              ? $"Give the property a column type that compares bytes, HasColumnType(\"{storeType} COLLATE \\\"C\\\"\"), "
              : $"Give the column a collation that compares bytes, HasColumnType(\"{storeType} COLLATE \\\"C\\\"\") or UseCollation(\"C\"), "
              + "and apply the migration that changes the column, ")
          + "or collate the value with EF.Functions.Collate(value, \"C\"). "
          + $"If '{storeType}' is a PostgreSQL enum type, declare it in the model with HasPostgresEnum or MapEnum instead: an enum "
          + "has no collation, so the comparison runs, and it takes neither of those "
          + "(docs/efcore.md#store-a-value-set-in-an-array-column).");

        public static InvalidOperationException NullIntoRequired(string column, string? path) => new(
            $"'ExecuteUpdate' cannot set '{column}{(path is null ? "" : "." + path)}' inside a JSON column to null: the "
          + "property is not nullable, so the document would hold JSON null where the row reads a value, and the row "
          + "would no longer load. Make the property nullable, or set it to a value such as the empty range or set.");

        public static InvalidOperationException MayBeNullIntoRequired(string column, string? path) => new(
            $"'ExecuteUpdate' cannot set '{column}{(path is null ? "" : "." + path)}' inside a JSON column to null: the "
          + "value written may be null on some rows, as a nullable column or property, a null branch or a subquery that "
          + "finds no row is, and the property is not nullable, so the document would hold JSON null where the row reads "
          + "a value, and the row would no longer load. Give the value a fallback with ??, such as the empty range or "
          + "set, or make the property nullable.");
    }
}
