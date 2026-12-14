using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Refuses a <c>NaN</c> the application hands to a comparison with a float range length, wherever it enters the
/// query, and touches no value that does not reach such a comparison.
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL sorts <c>NaN</c> above every number, where .NET answers false for every comparison with it.
/// <see cref="ValueRangesMemberTranslator"/> gives a float length a mapping that refuses <c>NaN</c> and writes
/// <c>float8out</c>'s text (#693), and a value compared with the length directly takes that mapping. Any other value
/// does not: one behind a conversion, <c>(double?)r.Ratio.Length &lt; nan</c> (#734), arithmetic, a function, a
/// <c>CASE</c>, or a subquery (#788, #793, #799).
/// </para>
/// <para>
/// So this asks where values flow, not where they stand. <see cref="ReachFinder"/> follows both sides of every
/// comparison to their sources: through the nodes of the expression, and from a column to what its table computes it
/// from, the array behind <c>unnest</c>, the rows of a <c>VALUES</c>, the projection of a subquery or of each arm of a
/// set operation (#825). If a float length is among the sources, every parameter and constant among them reaches it.
/// One thing ends the way: a predicate answers true or false, so what is below it never reaches the comparison
/// (#804). <c>(r.Score.Length &gt; 1) == double.IsNaN(r.Plain)</c> holds the <c>NaN</c> Npgsql writes for <c>IsNaN</c>.
/// </para>
/// <para>
/// <see cref="Retyper"/> then gives those values their check by what they are, not by where they were found: a
/// parameter by its name, a constant by its value and mapping. A command binds a name once, with the mapping of its
/// first occurrence in the SQL, and EF Core has given the occurrences of one variable one name wherever their mappings
/// agreed, before this runs; so <c>r.Plain &lt; p &amp;&amp; r.Score.Length &lt; r.Plain + p</c> bound <c>@p</c> through the
/// first comparison, unchecked (#813). A constant equal to one that reaches a length, with the same mapping, is written
/// as the same typed literal wherever it stands, which is the same number.
/// </para>
/// <para>
/// A value inside raw SQL, <c>SqlQuery&lt;double&gt;($"SELECT {p}")</c>, is not followed: what raw SQL does with its
/// arguments is not known. It runs from <see cref="ValueRangesParameterBasedSqlProcessorFactory"/>, after the
/// translation has inferred the operands' mappings, and reads no parameter's value, so the processed tree stays
/// cacheable.
/// </para>
/// </remarks>
internal static class FloatLengthWidening
{
    /// <summary>Gives every value that reaches a float length in <paramref name="queryExpression"/> its <c>NaN</c> check.</summary>
    public static Expression Retype(Expression queryExpression, IRelationalTypeMappingSource typeMappingSource)
    {
        var tables = new TableFinder();
        tables.Visit(queryExpression);
        var reach = new ReachFinder(tables.ByAlias);
        reach.Visit(queryExpression);

        return reach.Parameters.Count + reach.Constants.Count == 0
                   ? queryExpression
                   : new Retyper(new NaNGuard(typeMappingSource), reach).Visit(queryExpression);
    }

    /// <summary>
    /// A model with nothing in it: the type mapping source asks one for a type's configured mapping before it builds a
    /// collection's mapping from its element's, and the processor has no model to hand it.
    /// </summary>
    private static readonly IModel NoModel = new ModelBuilder(new ConventionSet()).FinalizeModel();

    /// <summary>The tables of a command by alias, which EF Core keeps unique over the whole command.</summary>
    private sealed class TableFinder : ExpressionVisitor
    {
        public Dictionary<string, List<TableExpressionBase>> ByAlias { get; } = new(StringComparer.Ordinal);

        protected override Expression VisitExtension(Expression node)
        {
            // A join carries its table's alias; the table itself is visited below it.
            if (node is TableExpressionBase { Alias: { } alias } table and not JoinExpressionBase)
            {
                if (!ByAlias.TryGetValue(alias, out var tables)) ByAlias.Add(alias, tables = []);
                tables.Add(table);
            }

            return base.VisitExtension(node);
        }
    }

    /// <summary>What a value is computed from: the parameters, the constants, and the first float length's mapping.</summary>
    private sealed class Sources
    {
        public RelationalTypeMapping? Length { get; set; }

        public HashSet<string> Parameters { get; } = new(StringComparer.Ordinal);

        public HashSet<SqlConstantExpression> Constants { get; } = [];

        public void Add(Sources other)
        {
            Length ??= other.Length;
            Parameters.UnionWith(other.Parameters);
            Constants.UnionWith(other.Constants);
        }
    }

    /// <summary>
    /// Finds every parameter and constant that reaches a comparison with a float length, with the mapping of the
    /// length it reaches first. It changes nothing.
    /// </summary>
    private sealed class ReachFinder(Dictionary<string, List<TableExpressionBase>> tables) : ExpressionVisitor
    {
        private readonly Dictionary<(string Alias, string Column), Sources> _columns = [];

        public Dictionary<string, RelationalTypeMapping> Parameters { get; } = new(StringComparer.Ordinal);

        public Dictionary<SqlConstantExpression, RelationalTypeMapping> Constants { get; } = [];

        protected override Expression VisitExtension(Expression node)
        {
            if (node is SqlBinaryExpression { OperatorType: var op } comparison && IsComparison(op))
            {
                var sources = new Sources();
                var walker  = new SourceWalker(this, sources);
                walker.Visit(comparison.Left);
                walker.Visit(comparison.Right);

                if (sources.Length is { } length)
                {
                    foreach (var parameter in sources.Parameters) Parameters.TryAdd(parameter, length);
                    foreach (var constant in sources.Constants) Constants.TryAdd(constant, length);
                }
            }

            return base.VisitExtension(node);
        }

        private static bool IsComparison(ExpressionType op)
            => op is ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan
                  or ExpressionType.GreaterThanOrEqual or ExpressionType.Equal or ExpressionType.NotEqual;

        /// <summary>The sources of a column: what its table computes it from. A mapped table's column has none.</summary>
        public Sources SourcesOf(ColumnExpression column)
        {
            var key = (column.TableAlias, column.Name);
            if (_columns.TryGetValue(key, out var known)) return known;

            // Entered before the walk, so a table read while its own column is followed ends there.
            var sources = new Sources();
            _columns.Add(key, sources);
            if (!tables.TryGetValue(column.TableAlias, out var candidates)) return sources;

            var walker = new SourceWalker(this, sources);
            foreach (var table in candidates) Follow(table, column.Name, walker);
            return sources;
        }

        private static void Follow(TableExpressionBase table, string column, SourceWalker walker)
        {
            switch (table)
            {
                case SelectExpression select:
                    Project(select, IndexOf(select, column), walker);
                    break;
                case SetOperationBase operation:
                    // The arms have the same columns in the same order; the first one names them.
                    var index = IndexOf(operation.Source1, column);
                    Project(operation.Source1, index, walker);
                    Project(operation.Source2, index, walker);
                    break;
                case ValuesExpression { RowValues: { } rows } values:
                    var position = values.ColumnNames.ToList().IndexOf(column);
                    foreach (var row in rows)
                        if (position >= 0 && position < row.Values.Count) walker.Visit(row.Values[position]);
                        else walker.Visit(row);
                    break;
                case ValuesExpression { ValuesParameter: { } parameter }:
                    walker.Visit(parameter);
                    break;
                case TableExpression:
                    // A mapped table's column holds what is stored.
                    break;
                case FromSqlExpression:
                    // What raw SQL does with its arguments is not known (docs/efcore.md says so).
                    break;
                default:
                    // unnest(@values), any other function, and a kind of table nobody has listed here: which part of it
                    // a column comes from is its own to know, so every value in it counts.
                    walker.VisitAll(table);
                    break;
            }
        }

        private static int IndexOf(SelectExpression select, string column)
        {
            for (var i = 0; i < select.Projection.Count; i++)
                if (select.Projection[i].Alias == column) return i;
            return -1;
        }

        /// <summary>One column of a subquery, or all of them where it has none of that name.</summary>
        private static void Project(SelectExpression select, int index, SourceWalker walker)
        {
            if (index >= 0 && index < select.Projection.Count) walker.Visit(select.Projection[index].Expression);
            else
                foreach (var projection in select.Projection) walker.Visit(projection.Expression);
        }
    }

    /// <summary>
    /// Adds what a value is computed from to <paramref name="sources"/>. No node is listed as one a value may sit
    /// under: three fixes did, and each left one out (#788, #793, #799). Only these differ from "look at the children":
    /// a predicate ends the way, a subquery gives its projection alone, and a column is followed to its table.
    /// </summary>
    private sealed class SourceWalker(ReachFinder finder, Sources sources) : ExpressionVisitor
    {
        public void VisitAll(TableExpressionBase table) => base.VisitExtension(table);

        public override Expression? Visit(Expression? node)
        {
            if (node is SqlExpression { Type: var type } && (Nullable.GetUnderlyingType(type) ?? type) == typeof(bool)) return node;

            // A value that took a length's mapping is no length.
            if (node is SqlExpression { TypeMapping: var mapping } and not (SqlParameterExpression or SqlConstantExpression)
             && ValueRangesMemberTranslator.IsFloatLength(mapping))
                sources.Length ??= mapping;

            return base.Visit(node);
        }

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                case SqlParameterExpression parameter:
                    sources.Parameters.Add(parameter.Name);
                    return node;
                case SqlConstantExpression constant:
                    sources.Constants.Add(constant);
                    return node;
                case ColumnExpression column:
                    sources.Add(finder.SourcesOf(column));
                    return node;
                case ScalarSubqueryExpression { Subquery: var subquery }:
                    foreach (var projection in subquery.Projection) Visit(projection.Expression);
                    return node;
                default:
                    return base.VisitExtension(node);
            }
        }
    }

    /// <summary>Gives every occurrence of a value that reaches a float length the mapping that refuses <c>NaN</c>.</summary>
    private sealed class Retyper(NaNGuard guard, ReachFinder reach) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                case SqlParameterExpression parameter:
                    return reach.Parameters.TryGetValue(parameter.Name, out var length) && guard.Refusing(parameter, length) is { } mapping
                               ? parameter.ApplyTypeMapping(mapping)
                               : parameter;
                case SqlConstantExpression constant:
                    return reach.Constants.TryGetValue(constant, out length) && guard.Refusing(constant, length) is { } literal
                               ? constant.ApplyTypeMapping(literal)
                               : constant;
                default:
                    return base.VisitExtension(node);
            }
        }
    }

    /// <summary>Chooses the mapping that refuses <c>NaN</c> for a value that reaches a float length.</summary>
    internal sealed class NaNGuard(IRelationalTypeMappingSource typeMappingSource)
    {
        /// <summary>
        /// The refusing mapping for <paramref name="value"/>: its own for a <c>double</c> or a <c>float</c>, and for a
        /// collection of them, <c>values[r.Id % 4]</c> or <c>values.Where(…).Max()</c>, the collection's mapping over
        /// the refusing element, so a <c>NaN</c> anywhere in it is refused when it is bound. <see langword="null"/> for
        /// a value of another type, which cannot hold a <c>NaN</c>, and for one that has a refusing mapping already.
        /// </summary>
        public RelationalTypeMapping? Refusing(SqlExpression value, RelationalTypeMapping length)
        {
            if (ValueRangesMemberTranslator.FloatLengthMapping(length, value.Type) is { } own)
                return Guarded(value.TypeMapping, own, value.Type, length);

            if (BehindItsConverter(value.TypeMapping, length) is { } wrapper) return wrapper;
            if (ElementType(value.Type) is not { } elementType) return null;

            var mapping = value.TypeMapping?.ElementTypeMapping as RelationalTypeMapping;
            var element = ValueRangesMemberTranslator.FloatLengthMapping(length, elementType) is { } refusing
                              ? Guarded(mapping, refusing, elementType, length)
                              : BehindItsConverter(mapping, length);
            if (element is null) return null;

            return typeMappingSource.FindMapping(value.Type, NoModel, element) as RelationalTypeMapping ?? throw Unchecked(value.Type, length);
        }

        /// <summary>
        /// The mapping of a type of the application's own that its converter stores as a <c>double</c> or a <c>float</c>,
        /// <c>Meters</c> in a <c>double precision</c>, with the check on the number the converter gives (#826);
        /// <see langword="null"/> for any other mapping. The value's type says nothing about a <c>NaN</c> in it, so the
        /// check can only stand behind the converter, and there it needs no knowledge of the type.
        /// </summary>
        private RelationalTypeMapping? BehindItsConverter(RelationalTypeMapping? mapping, RelationalTypeMapping length)
        {
            if (mapping?.Converter is not { } converter
             || ValueRangesMemberTranslator.FloatLengthMapping(length, converter.ProviderClrType) is null)
                return null;

            var provider = typeMappingSource.FindMapping(converter.ProviderClrType, mapping.StoreType) ?? throw Unchecked(converter.ModelClrType, length);
            return (RelationalTypeMapping)provider.WithComposedConverter(
                converter.ComposeWith(NaNCheck(converter.ProviderClrType, length)), mapping.Comparer, mapping.KeyComparer);
        }

        /// <summary>
        /// The mapping that refuses <c>NaN</c> for a value that has <paramref name="mapping"/>, or
        /// <see langword="null"/> where it is one of the refusing mappings already.
        /// </summary>
        /// <remarks>
        /// A value with no mapping, or with the provider's own for its type, takes <paramref name="refusing"/>, which
        /// also writes a constant as the length meets it. Any other mapping came from a property the value met on its
        /// way: <c>r.Scaled + nan</c> and <c>r.Id &gt; 0 ? nan : r.Scaled</c> give the parameter <c>Scaled</c>'s. It
        /// binds the value as that column holds it, so it is kept, with the <c>NaN</c> check in front of it: replacing
        /// it bound the value unconverted (#804), and leaving it alone let the <c>NaN</c> through (#806). Which of the
        /// two a mapping is, is read from its class, not from its store type's spelling: a column declared
        /// <c>float8</c> has the provider's own.
        /// </remarks>
        internal RelationalTypeMapping? Guarded(RelationalTypeMapping? mapping, RelationalTypeMapping refusing, Type type, RelationalTypeMapping length)
        {
            if (mapping is null) return refusing;
            if (ValueRangesMemberTranslator.IsRefusingFloat(mapping)) return null;
            if (mapping.Converter is null && typeMappingSource.FindMapping(Nullable.GetUnderlyingType(type) ?? type)?.GetType() == mapping.GetType()) return refusing;

            // Every value is retyped once, in one pass, so a mapping is composed once.
            return (RelationalTypeMapping)mapping.WithComposedConverter(
                NaNCheck(mapping.Converter?.ModelClrType ?? mapping.ClrType, length));
        }

        /// <summary>
        /// The check for a value that a mapping takes as <paramref name="modelType"/>: the type of the mapping's own
        /// converter, which for a nullable property is a <c>double?</c> or a <c>float?</c> (#812), since a converter is
        /// composed only with one that takes exactly what it returns. Where there is no check for the type, the query
        /// is refused: leaving the value alone, as was done for a nullable one, runs its <c>NaN</c> without a word.
        /// </summary>
        private static ValueConverter NaNCheck(Type modelType, RelationalTypeMapping length)
            => Checks.TryGetValue((modelType, ValueRangesMemberTranslator.FloatLengthRange(length)), out var check)
                   ? check
                   : throw Unchecked(modelType, length);

        private static InvalidOperationException Unchecked(Type type, RelationalTypeMapping length)
            => new($"A {ValueRangesMemberTranslator.FloatLengthRange(length)}.Length is compared with a value that took the type mapping of a {type.Name} property, "
                 + "and a NaN can't be refused there. Compare the length with a value of its own type, "
                 + "or convert the property first, as in '(double)x.Property'.");

        private static readonly Dictionary<(Type ModelType, string RangeType), ValueConverter> Checks =
            new[] { nameof(Float64Range), nameof(Float32Range) }.SelectMany(ChecksFor).ToDictionary(check => (check.ModelClrType, check.RangeType), check => check.Check);

        private static IEnumerable<(Type ModelClrType, string RangeType, ValueConverter Check)> ChecksFor(string rangeType)
            =>
            [
                (typeof(double), rangeType, new ValueConverter<double, double>(value => FiniteFloat.RequireNumber(value, rangeType), value => value)),
                (typeof(float), rangeType, new ValueConverter<float, float>(value => FiniteFloat.RequireNumber(value, rangeType), value => value)),
                (typeof(double?), rangeType,
                 new ValueConverter<double?, double?>(value => value.HasValue ? FiniteFloat.RequireNumber(value.Value, rangeType) : null, value => value)),
                (typeof(float?), rangeType,
                 new ValueConverter<float?, float?>(value => value.HasValue ? FiniteFloat.RequireNumber(value.Value, rangeType) : null, value => value))
            ];

        private static Type? ElementType(Type type)
            => type == typeof(string)
                ? null
                : type.IsArray
                    ? type.GetElementType()
                    : type.GetInterfaces().Append(type)
                          .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                         ?.GetGenericArguments()[0];
    }
}
