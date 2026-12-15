using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>Where the SQL of a temporal value comes from.</summary>
internal enum Origin
{
    /// <summary>A column of a table, a parameter, or a computation over them: Npgsql's own.</summary>
    Plain,

    /// <summary>A column of a derived table, which a translator cannot see into: the finished statement says.</summary>
    Derived,

    /// <summary>A bound, <c>Clamp</c> or an element, or a computation that can give one.</summary>
    Library
}

/// <summary>
/// Says whether a temporal value in SQL was read out of a type of this library, however the query carried it (#1011).
/// </summary>
/// <remarks>
/// <para>
/// How the LINQ is written does not say it: EF Core inlines a projection, an anonymous type, <c>??</c>, <c>?:</c> and a
/// subquery while it translates, so every walk of the LINQ tree is a list of forms that misses the next one. The SQL of
/// the value shows it: <c>lower(x)</c> over a range, or an element's placeholder, wherever it stands in the value.
/// </para>
/// <para>
/// One thing a translator cannot see is what a derived table (<c>DISTINCT</c>, <c>LIMIT</c>, <c>UNION</c>) projects: it is
/// given the column only. There both forms are kept, <c>placeholder(value, library, plain)</c>, and
/// <see cref="Resolve"/> picks one in the finished statement, following each column to its projection. It runs from the
/// decorated processor; without that the placeholder reaches PostgreSQL, which has no such function, so it fails closed.
/// </para>
/// </remarks>
internal static class TemporalOrigin
{
    /// <summary>A part of a value read in both ways, until <see cref="Resolve"/> picks one.</summary>
    public const string Placeholder = "valueranges_temporal_origin_without_sql_guard";

    /// <summary>
    /// <paramref name="plain"/> for a plain <paramref name="value"/>, <paramref name="library"/> for one of this library,
    /// and for a column of a derived table both, for <see cref="Resolve"/>. After a set operation a column that names a
    /// table's may hold the other side's values, so it is decided there too.
    /// </summary>
    public static SqlExpression Choose(SqlExpression value, bool setOperation, SqlExpression plain, Func<SqlExpression> library, ISqlExpressionFactory sql)
        => Of(value, column => column.Column is null || setOperation ? Origin.Derived : Origin.Plain) switch
        {
            Origin.Plain   => plain,
            Origin.Library => library(),
            _              => Undecided(value, plain, library(), sql)
        };

    /// <summary><c>placeholder(value, library, plain)</c>. A function, because EF Core merges a <c>CASE</c> with one inside or around it.</summary>
    private static SqlFunctionExpression Undecided(SqlExpression value, SqlExpression plain, SqlExpression library, ISqlExpressionFactory sql)
    {
        library = sql.ApplyDefaultTypeMapping(plain.TypeMapping is { } mapping ? sql.ApplyTypeMapping(library, mapping) : library);
        return new SqlFunctionExpression(
            Placeholder, [value, library, sql.ApplyTypeMapping(plain, library.TypeMapping)], nullable: true, argumentsPropagateNullability: [false, false, false],
            plain.Type, library.TypeMapping);
    }

    /// <summary>Where <paramref name="value"/> comes from, as far as a translator can see.</summary>
    public static Origin Of(SqlExpression value) => Of(value, column => column.Column is null ? Origin.Derived : Origin.Plain);

    /// <summary>The highest origin of the parts of <paramref name="value"/> that can be its value: a test picks one and is none.</summary>
    private static Origin Of(SqlExpression value, Func<ColumnExpression, Origin> column)
    {
        var parts = new Parts(column);
        parts.Visit(value);
        return parts.Found;
    }

    /// <summary><paramref name="statement"/> with every placeholder decided by what the derived tables project.</summary>
    public static Expression Resolve(Expression statement)
    {
        var finder = new PlaceholderFinder();
        finder.Visit(statement);
        return finder.Found ? new Resolver(Sources.In(statement)).Visit(statement) : statement;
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
                // operand bound as an element. An element names itself: a date's mapping is the provider's.
                case SqlFunctionExpression { Name: SetElementSubquery.ElementPlaceholder }:
                case SqlExpression { TypeMapping: { } mapping } when ConvertedElement.IsOwn(mapping):
                    Found = Origin.Library;
                    return node;

                case ColumnExpression leaf:
                    Found = (Origin)Math.Max((int)Found, (int)column(leaf));
                    return node;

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

                default:
                    return base.Visit(node);
            }
        }

        private static bool IsTemporal(SqlExpression operand) => StoredInfinity.For(Nullable.GetUnderlyingType(operand.Type) ?? operand.Type) is not null;
    }

    private sealed class PlaceholderFinder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            Found |= node is SqlFunctionExpression { Name: Placeholder };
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

    /// <summary>Puts the reading its value calls for in the place of each placeholder.</summary>
    private sealed class Resolver(Sources sources) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node is SqlFunctionExpression { Name: Placeholder, Arguments: [var value, var library, var plain] }
                   ? Visit(sources.IsLibrary(value) ? library : plain)!
                   : base.VisitExtension(node);
    }
}
