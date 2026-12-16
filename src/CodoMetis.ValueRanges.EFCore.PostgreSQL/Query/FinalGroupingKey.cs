using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Lets a <c>GroupBy</c> that ends a query group the rows whose key has no answer, such as the bound of an empty range (#1032).
/// </summary>
/// <remarks>
/// <para>
/// EF Core types a SQL expression as the type under the nullable, and reads the key of a final <c>GroupBy</c> as that type
/// (<c>SelectExpression.AddGroupByKeySelectorToProjection</c>), so the first <c>NULL</c> key threw. Here the key, or each
/// member of a composite one, is wrapped in <see cref="Key{T}"/>, and <see cref="FinalGroupingKeyTranslator"/> declares its
/// SQL as the nullable type.
/// </para>
/// <para>
/// Only the key of a final <c>GroupBy</c> may be declared so: it is read and never compared. Anywhere else EF Core answers
/// <c>Equals</c> on it with <c>FALSE</c>. EF Core translates no operator after a <c>GroupBy</c> that returns the groups,
/// so only what is no LINQ operator, a tag or a tracking call, is looked through. A query that reads no value of this
/// library is left alone.
/// </para>
/// </remarks>
internal static class FinalGroupingKey
{
    internal static readonly MethodInfo KeyMethod = typeof(FinalGroupingKey).GetMethod(nameof(Key))!;

    /// <summary>Stands for <paramref name="key"/> in a query, for <see cref="FinalGroupingKeyTranslator"/>.</summary>
    public static T? Key<T>(T? key) where T : struct => key;

    public static Expression Rewrite(Expression query)
    {
        if (query is not MethodCallExpression { Object: null, Method: var method, Arguments: [var source, ..] } call) return query;

        if (method.DeclaringType != typeof(Queryable))
        {
            var inner = Rewrite(source);
            return inner == source ? query : call.Update(null, [inner, .. call.Arguments.Skip(1)]);
        }

        return method.Name == nameof(Queryable.GroupBy)
            && call.Arguments[1] is UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression key }
            && LibraryValue.IsReadIn(call)
                   ? call.Update(null, [source, Expression.Quote(Expression.Lambda(key.Type, Wrap(key.Body), key.Parameters)), .. call.Arguments.Skip(2)])
                   : query;
    }

    private static Expression Wrap(Expression key)
        => key switch
           {
               NewExpression composite => composite.Update(composite.Arguments.Select(Wrap)),
               MemberInitExpression composite => composite.Update(
                   (NewExpression)Wrap(composite.NewExpression),
                   composite.Bindings.Select(b => b is MemberAssignment member ? member.Update(Wrap(member.Expression)) : b)),
               _ => Nullable.GetUnderlyingType(key.Type) is { } type ? Expression.Call(KeyMethod.MakeGenericMethod(type), key) : key
           };

    /// <summary>Finds a range, a range set or a value set in a query.</summary>
    private sealed class LibraryValue : ExpressionVisitor
    {
        private bool _found;

        public static bool IsReadIn(Expression query)
        {
            var finder = new LibraryValue();
            finder.Visit(query);
            return finder._found;
        }

        public override Expression? Visit(Expression? node)
        {
            _found |= node is not null && (RangeTypeRegistry.TryGetByClrType(node.Type, out _, out _) || SetTypeRegistry.TryGetByClrType(node.Type, out _));
            return _found ? node : base.Visit(node);
        }
    }
}

/// <summary>Declares the SQL of a <see cref="FinalGroupingKey.Key{T}"/> as the nullable type.</summary>
/// <remarks>
/// A conversion in the key's own store type, which EF Core takes out of the SQL again. A plain column stays as it is: EF
/// Core throws for its <c>NULL</c> keys with and without this library.
/// </remarks>
internal sealed class FinalGroupingKeyTranslator(ISqlExpressionFactory sqlExpressionFactory) : IMethodCallTranslator
{
    /// <inheritdoc />
    public SqlExpression? Translate(
        SqlExpression?                             instance,
        MethodInfo                                 method,
        IReadOnlyList<SqlExpression>               arguments,
        IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        if (!method.IsGenericMethod || method.GetGenericMethodDefinition() != FinalGroupingKey.KeyMethod) return null;

        var key = sqlExpressionFactory.ApplyDefaultTypeMapping(arguments[0]);
        return key is ColumnExpression { Column: not null } or JsonScalarExpression
                   ? key
                   : new SqlUnaryExpression(ExpressionType.Convert, key, method.ReturnType, key.TypeMapping);
    }
}
