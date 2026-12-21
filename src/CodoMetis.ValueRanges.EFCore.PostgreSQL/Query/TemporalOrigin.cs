using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>Where the SQL of a temporal value comes from.</summary>
internal enum Origin
{
    /// <summary>A column of a table, a parameter, or a computation over them: Npgsql's own.</summary>
    Plain,

    /// <summary>A column of a derived table, which a translator cannot see into: the finished statement says.</summary>
    Derived,

    /// <summary>A bound or <c>Clamp</c>, or a computation that can give one.</summary>
    Library
}

/// <summary>
/// Says whether a temporal value in SQL was read out of a type of this library, however the query carried it (#1056, #1011 on <c>main</c>).
/// </summary>
/// <remarks>
/// <para>
/// How the LINQ is written does not say it: EF Core inlines a projection, an anonymous type, <c>??</c>, <c>?:</c> and a
/// subquery while it translates, so every walk of the LINQ tree is a list of forms that misses the next one. The SQL of
/// the value shows it: <c>lower(x)</c> over a range carries this library's mapping, wherever it stands in the value.
/// </para>
/// <para>
/// One thing a translator cannot see is what a derived table (<c>DISTINCT</c>, <c>LIMIT</c>, <c>UNION</c>) projects: it is
/// given the column only. There both readings are kept, and <see cref="Resolve"/> picks one in the finished statement, following each column to its projection. It runs from the
/// decorated processor; without that the placeholder reaches PostgreSQL, which has no such function, so it fails closed.
/// </para>
/// </remarks>
internal static class TemporalOrigin
{
    /// <summary>A part of a value (<see cref="StoredInfinityPart.Pack"/>), until <see cref="Resolve"/> writes it.</summary>
    public const string Placeholder = "valueranges_temporal_part_without_sql_guard";

    [ThreadStatic] private static (bool Place, bool SetOperation) _compiling;

    /// <summary>
    /// Tells the translators what the query about to be translated holds, which they are not shown. EF Core translates it
    /// on this thread right after <see cref="ValueRangesQueryTranslationPreprocessorFactory"/> has told. A query without a place
    /// leaves a derived table's column alone; after a set operation a column that names a table's may hold the other side's values.
    /// </summary>
    public static void Compiling(Expression query, IModel? model)
    {
        var places = new PlaceFinder();
        places.Visit(query);
        foreach (var filter in model is null ? [] : Filters.GetValue(model, FiltersOf).Value!) places.Visit(filter);
        _compiling = (places.Place, places.SetOperation);
    }

    private static readonly ConditionalWeakTable<IModel, StrongBox<Expression[]>> Filters = [];

    /// <summary>The query filters of a model, which EF Core adds to a query after its interceptors.</summary>
    private static StrongBox<Expression[]> FiltersOf(IModel model)
        => new([.. model.GetEntityTypes().SelectMany(entity => entity.GetDeclaredQueryFilters()).Select(filter => filter.Expression).OfType<Expression>()]);

    /// <summary>Where <paramref name="value"/> comes from, as far as a translator can see.</summary>
    public static Origin Of(SqlExpression value)
        => Of(value, column => _compiling.Place && (column.Column is null || _compiling.SetOperation) ? Origin.Derived : Origin.Plain);

    /// <summary>The highest origin of the parts of <paramref name="value"/> that can be its value: a test picks one and is none.</summary>
    private static Origin Of(SqlExpression value, Func<ColumnExpression, Origin> column)
    {
        var parts = new Parts(column);
        parts.Visit(value);
        return parts.Found;
    }

    /// <summary><paramref name="statement"/> with every part written, as its value calls for.</summary>
    public static Expression Resolve(Expression statement, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        var finder = new PlaceholderFinder();
        finder.Visit(statement);
        return finder.Found ? new Resolver(Sources.In(statement), new StoredInfinityPart(sql, typeMappingSource)).Visit(statement) : statement;
    }

    private sealed class Parts(Func<ColumnExpression, Origin> column) : ExpressionVisitor
    {
        public Origin Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            if (Found == Origin.Library || node is null) return node;

            switch (node)
            {
                // A bound is a function over a range or range set column, whose mapping is this library's, and so is that of an
                // operand bound as an element.
                case SqlExpression { TypeMapping: { } mapping } when IsOwn(mapping):
                    Found = Origin.Library;
                    return node;

                case ColumnExpression leaf:
                    Found = (Origin)Math.Max((int)Found, (int)column(leaf));
                    return node;

                // Its other arguments are the same value again, and a constant that is no SQL.
                case SqlFunctionExpression { Name: Placeholder, Arguments: [var of, ..] }:
                    return Visit(of);

                case CaseExpression condition:
                    foreach (var clause in condition.WhenClauses) Visit(clause.Result);
                    Visit(condition.ElseResult);
                    return node;

                case ScalarSubqueryExpression { Subquery.Projection: var projections }:
                    foreach (var projection in projections) Visit(projection.Expression);
                    return node;

                // What a date is moved by is not the date: r.Day.AddDays(r.Stay.Length) is a plain one.
                case SqlBinaryExpression arithmetic:
                    if (IsTemporal(arithmetic.Left)) Visit(arithmetic.Left);
                    if (IsTemporal(arithmetic.Right)) Visit(arithmetic.Right);
                    return node;

                // A bound is made of a range, and a date of dates: the numbers make_date takes are none, whoever counted them.
                case SqlFunctionExpression { Arguments: { } arguments }:
                    foreach (var argument in arguments)
                        if (IsTemporal(argument) || argument.TypeMapping is { } given && IsOwn(given)) Visit(argument);
                    return node;

                default:
                    return base.Visit(node);
            }
        }

        /// <summary>Whether a mapping is one of this library's, the NodaTime satellite's included, and not the provider's or the consumer's.</summary>
        private static bool IsOwn(RelationalTypeMapping mapping)
            => mapping.GetType().Assembly.GetName().Name?.StartsWith("CodoMetis.ValueRanges.", StringComparison.Ordinal) == true;

        private static bool IsTemporal(SqlExpression operand) => StoredInfinity.For(Nullable.GetUnderlyingType(operand.Type) ?? operand.Type) is not null;
    }

    private sealed class PlaceholderFinder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            Found |= node is SqlFunctionExpression { Name: Placeholder or StoredInfinityPart.ProviderPlaceholder };
            return Found ? node : base.Visit(node);
        }
    }

    /// <summary>The columns of a statement's derived tables that can hold a value of this library.</summary>
    private sealed class Sources : ExpressionVisitor
    {
        private readonly HashSet<(string Table, string? Column)> _library = [];

        public static Sources In(Expression statement)
        {
            var sources = new Sources();
            int found;
            do
            {
                // A derived table over another is known once the inner one is.
                found = sources._library.Count;
                sources.Visit(statement);
            } while (sources._library.Count > found);

            return sources;
        }

        public bool IsLibrary(SqlExpression value)
            => Of(value, column => _library.Contains((column.TableAlias, column.Name)) || _library.Contains((column.TableAlias, null)) ? Origin.Library : Origin.Plain) == Origin.Library;

        public override Expression? Visit(Expression? node)
        {
            switch (node)
            {
                case SelectExpression { Alias: { } alias } select: Project(alias, select); break;
                // EXCEPT gives values of its first side only.
                case ExceptExpression except:    Project(except.Alias, except.Source1); break;
                case SetOperationBase operation: Project(operation.Alias, operation.Source1); Project(operation.Alias, operation.Source2); break;
                case ValuesExpression { RowValues: { } rows } values:
                    foreach (var row in rows)
                        for (var column = 0; column < row.Values.Count; column++)
                            if (IsLibrary(row.Values[column])) _library.Add((values.Alias, values.ColumnNames[column]));
                    break;
                // unnest(ARRAY[…]) over bounds: any of its columns.
                case TableValuedFunctionExpression { Arguments: { } arguments } function:
                    if (arguments.OfType<SqlExpression>().Any(IsLibrary)) _library.Add((function.Alias, null));
                    break;
            }

            return base.Visit(node);
        }

        private void Project(string table, SelectExpression select)
        {
            foreach (var projection in select.Projection)
                if (IsLibrary(projection.Expression)) _library.Add((table, projection.Alias));
        }
    }

    /// <summary>Whether <paramref name="node"/> reads a temporal value out of a type of this library: a bound or <c>Clamp</c>.</summary>
    internal static bool IsPlace(MethodCallExpression node)
    {
        var method = node.Method;
        return method.DeclaringType == typeof(RangeExtensions)
                   && method.Name is nameof(RangeExtensions.LowerBound) or nameof(RangeExtensions.UpperBound) or nameof(RangeExtensions.Clamp)
            || node.Object is not null
                   && method.Name is "LowerBound" or "UpperBound"
                   && method.DeclaringType is { IsGenericType: true } owner && owner.GetGenericTypeDefinition() == typeof(RangeSet<,>);
    }

    /// <summary>Whether a query reads a temporal value out of a type of this library, and whether it has a set operation.</summary>
    private sealed class PlaceFinder : ExpressionVisitor
    {
        public bool Place { get; private set; }

        public bool SetOperation { get; private set; }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var method = node.Method;
            Place |= IsPlace(node);
            SetOperation |= (method.DeclaringType == typeof(Queryable) || method.DeclaringType == typeof(Enumerable))
                         && method.Name is nameof(Queryable.Concat) or nameof(Queryable.Union) or nameof(Queryable.Intersect) or nameof(Queryable.Except);
            return base.VisitMethodCall(node);
        }
    }

    /// <summary>Writes each part from the inside out: a part's value may be one itself, handed on by a derived table or a condition.</summary>
    private sealed class Resolver(Sources sources, StoredInfinityPart part) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            if (node is SqlFunctionExpression packed && StoredInfinityPart.Unpack(packed) is { } reading)
            {
                if (reading.Arms.TooLarge || !reading.Arms.Library && !sources.IsLibrary(reading.Value)) return Visit(reading.Plain)!;

                var written = (SqlFunctionExpression)base.VisitExtension(packed);
                return part.Answer(StoredInfinityPart.Unpack(written)!, StoredInfinityPart.NullableArguments(reading).Select(v => (SqlExpression)Visit(v)!));
            }

            return base.VisitExtension(node) is var visited && visited is SqlFunctionExpression { Name: StoredInfinityPart.ProviderPlaceholder, Arguments: [var value] } typed
                       ? part.ProviderValue(value, typed.Type)
                       : visited;
        }
    }
}
