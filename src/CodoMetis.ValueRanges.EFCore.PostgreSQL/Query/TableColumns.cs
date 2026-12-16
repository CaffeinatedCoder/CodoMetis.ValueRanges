using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Gives each column of a mapped table the table's column back, <see cref="ColumnExpression.Column"/>, and each mapped
/// table-valued function its mapping, where EF Core dropped it (#1060).
/// </summary>
/// <remarks>
/// <para>
/// After it has translated a statement, EF Core closes the gaps in its table aliases (<c>SqlAliasManager</c>). It
/// rebuilds every column of a renumbered table with the constructor that takes no table column, and a renumbered
/// function without its <see cref="TableValuedFunctionExpression.StoreFunction"/>, which it also drops where an argument
/// changes. The SQL is the same, but a guard that asks the column for its property is told there is none: a string set
/// compared with a case-insensitive column was taken for uncollated, so the statement ran and compared as the collation
/// does. A gap is left wherever a table was translated and not used. An <c>ExecuteDelete</c> over a <c>Take</c> always
/// has one, since EF Core translates its source twice, and so can a <c>SELECT</c> and an <c>ExecuteUpdate</c>.
/// </para>
/// <para>
/// So it is put right once, before the first step that reads a column, rather than in each step: a step added later
/// sees a renumbered statement as it sees any other. Only a column whose alias names a mapped table, view or function
/// is completed. What a column of a derived table holds is for each step to follow (<see cref="FiniteFloatSql.TablesOf"/>).
/// </para>
/// </remarks>
internal static class TableColumns
{
    /// <summary><paramref name="statement"/>, the same instance where nothing in it lacks its mapping.</summary>
    public static Expression Restore(Expression statement, IModel model)
    {
        var finder = new Finder();
        finder.Visit(statement);
        return finder.Found ? new Restorer(FiniteFloatSql.TablesOf(statement), model).Visit(statement) : statement;
    }

    /// <summary>A function the consumer may have mapped. Npgsql's own table functions are nodes of other types.</summary>
    private static bool HasNoMapping(Expression node)
        => node is TableValuedFunctionExpression { StoreFunction: null } && node.GetType() == typeof(TableValuedFunctionExpression);

    /// <summary>Whether a statement has a column or a function without its mapping, as most have not.</summary>
    private sealed class Finder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            Found |= node is ColumnExpression { Column: null } || node is not null && HasNoMapping(node);
            return Found ? node : base.Visit(node);
        }
    }

    private sealed class Restorer(Dictionary<string, List<TableExpressionBase>> sources, IModel model) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            if (node is ColumnExpression { Column: null } column && StoredBy(column) is { } stored)
                return new ColumnExpression(column.Name, column.TableAlias, stored, column.Type, column.TypeMapping, column.IsNullable);

            // A changed argument drops the mapping, so it is asked for before the visit. The constructor that takes a
            // mapping takes no annotations: a function with some keeps them, and its columns are completed all the same.
            var mapped = (node as TableValuedFunctionExpression)?.StoreFunction ?? MappingOf(node);
            return base.VisitExtension(node) is var visited && mapped is not null && HasNoMapping(visited)
                && (TableValuedFunctionExpression)visited is var function && !function.GetAnnotations().Any()
                       ? new TableValuedFunctionExpression(function.Alias, mapped, function.Arguments)
                       : visited;
        }

        /// <summary>The table's column; <see langword="null"/> where the alias names anything but one mapped table that has it.</summary>
        private IColumnBase? StoredBy(ColumnExpression column)
        {
            if (!sources.TryGetValue(column.TableAlias, out var named)) return null;

            IColumnBase? stored = null;
            foreach (var source in named)
            {
                var table = (source as ITableBasedExpression)?.Table ?? MappingOf(source);
                if (table?.FindColumn(column.Name) is not { } held || stored is not null && stored != held) return null;
                stored = held;
            }

            return stored;
        }

        /// <summary>
        /// The mapping a function lost: the model's function of that name with as many parameters that returns rows of an
        /// entity. <see langword="null"/> where the model has none, or several: EF Core itself fails to query the second.
        /// </summary>
        private IStoreFunction? MappingOf(Expression node)
        {
            if (!HasNoMapping(node)) return null;

            var function   = (TableValuedFunctionExpression)node;
            var candidates = model.GetRelationalModel().Functions
                                  .Where(mapped => mapped.Name == function.Name && mapped.Schema == function.Schema && mapped.IsBuiltIn == function.IsBuiltIn
                                                && mapped.Parameters.Count() == function.Arguments.Count && mapped.EntityTypeMappings.Any())
                                  .ToList();
            return candidates is [var only] ? only : null;
        }
    }
}
