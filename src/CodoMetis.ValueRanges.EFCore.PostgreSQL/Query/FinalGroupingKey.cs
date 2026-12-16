using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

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
/// Only the key of a <c>GroupBy</c> that gives the query's groups may be declared so: it is read and never compared. Anywhere
/// else, a result selector of the <c>GroupBy</c> among it, EF Core answers <c>Equals</c> on it with <c>FALSE</c>. EF Core
/// translates no operator after such a <c>GroupBy</c>, so only what is no LINQ operator, a tag or a tracking call, is looked
/// through. And only a key that reads a value of this library is wrapped (<see cref="LibraryKey"/>).
/// </para>
/// </remarks>
internal static class FinalGroupingKey
{
    internal static readonly MethodInfo KeyMethod = typeof(FinalGroupingKey).GetMethod(nameof(Key))!;

    /// <summary>Stands for <paramref name="key"/> in a query, for <see cref="FinalGroupingKeyTranslator"/>.</summary>
    public static T? Key<T>(T? key) where T : struct => key;

    internal static readonly MethodInfo BoxedKeyMethod = typeof(FinalGroupingKey).GetMethod(nameof(BoxedKey))!;

    /// <summary>The same for a key declared as <see cref="object"/>, whose SQL alone says what the box holds.</summary>
    public static object? BoxedKey(object? key) => key;

    public static Expression Rewrite(Expression query, DbContext? context)
    {
        if (query is not MethodCallExpression { Object: null, Method: var method, Arguments: [var source, ..] } call) return query;

        if (method.DeclaringType != typeof(Queryable))
        {
            var inner = Rewrite(source, context);
            return inner == source ? query : call.Update(null, [inner, .. call.Arguments.Skip(1)]);
        }

        if (method.Name != nameof(Queryable.GroupBy)
         || !ReturnsTheGroups(method)
         || call.Arguments[1] is not UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression key }
         || context is null)
            return query;

        var body = new Wrapper(new LibraryKey(source, context.Model), context).Wrap(key.Body);
        return body == key.Body
                   ? query
                   : call.Update(null, [source, Expression.Quote(Expression.Lambda(key.Type, body, key.Parameters)), .. call.Arguments.Skip(2)]);
    }

    /// <summary>Whether an overload has no result selector: one gives a sequence of what the selector makes, a type parameter.</summary>
    private static bool ReturnsTheGroups(MethodInfo groupBy)
        => !groupBy.GetGenericMethodDefinition().ReturnType.GetGenericArguments()[0].IsGenericParameter;

    private sealed class Wrapper(LibraryKey library, DbContext context)
    {
        private readonly IRelationalTypeMappingSource _mappings = context.GetService<IRelationalTypeMappingSource>();

        public Expression Wrap(Expression key)
        {
            switch (key)
            {
                case NewExpression composite:
                    return composite.Update(composite.Arguments.Select(Wrap));

                case MemberInitExpression composite:
                    return composite.Update(
                        (NewExpression)Wrap(composite.NewExpression),
                        composite.Bindings.Select(b => b is MemberAssignment member ? member.Update(Wrap(member.Expression)) : b));
            }

            if (key.Type == typeof(object)) return library.Reads(key) ? Expression.Call(BoxedKeyMethod, key) : key;

            // A nullable struct is no scalar where it is mapped as a complex type.
            return Nullable.GetUnderlyingType(key.Type) is { } type
                && (RangeTypeRegistry.TryGetByElementType(type, out _) || _mappings.FindMapping(type, context.Model) is not null)
                && library.Reads(key)
                       ? Expression.Call(KeyMethod.MakeGenericMethod(type), key)
                       : key;
        }
    }

    /// <summary>Whether a grouping key reads a range, a range set or a value set, itself or through an earlier projection.</summary>
    /// <remarks>
    /// <c>Select(r =&gt; new { r.Id, K = r.Price.LowerBound() }).Distinct().GroupBy(x =&gt; x.K)</c>: the member <c>K</c> is
    /// what any projection of the source gives that member of that type. Where the tree does not name it, for a projected
    /// scalar (<c>GroupBy(x =&gt; x)</c>) or <c>EF.Property</c> over a projected row, the key counts as this library's if the source
    /// reads a value of it anywhere.
    /// </remarks>
    private sealed class LibraryKey : ExpressionVisitor
    {
        private readonly IModel                                               _model;
        private readonly Dictionary<(Type Type, string Name), List<Expression>> _projected = [];
        private readonly bool                                                 _inSource;
        private readonly HashSet<(Type, string)>                              _followed = [];
        private          bool                                                 _found;

        public LibraryKey(Expression source, IModel model)
        {
            _model = model;
            var projections = new Projections(_projected);
            projections.Visit(source);
            _inSource = projections.ReadsLibraryValue;
        }

        public bool Reads(Expression key)
        {
            _found = false;
            _followed.Clear();
            Visit(key);
            return _found;
        }

        public override Expression? Visit(Expression? node)
        {
            _found |= IsLibraryValue(node);
            return _found ? node : base.Visit(node);
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            var member = (node.Member.DeclaringType!, node.Member.Name);
            if (_projected.TryGetValue(member, out var values))
            {
                if (_followed.Add(member))
                    foreach (var value in values) Visit(value);
                return node;
            }

            return base.VisitMember(node);
        }

        // A projected row, where no projection named the member read from it.
        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (!IsMapped(node.Type)) _found |= _inSource;
            return node;
        }

        private bool IsMapped(Type type) => _model.FindEntityTypes(type).Any() || _model.IsShared(type);

        private static bool IsLibraryValue(Expression? node)
            => node is not null && (RangeTypeRegistry.TryGetByClrType(node.Type, out _, out _) || SetTypeRegistry.TryGetByClrType(node.Type, out _));

        /// <summary>What the projections of a source give each member of the types they make.</summary>
        private sealed class Projections(Dictionary<(Type Type, string Name), List<Expression>> members) : ExpressionVisitor
        {
            public bool ReadsLibraryValue { get; private set; }

            public override Expression? Visit(Expression? node)
            {
                ReadsLibraryValue |= IsLibraryValue(node);
                return base.Visit(node);
            }

            protected override Expression VisitNew(NewExpression node)
            {
                for (var i = 0; i < node.Members?.Count; i++) Add(node.Members[i], node.Arguments[i]);
                return base.VisitNew(node);
            }

            protected override MemberAssignment VisitMemberAssignment(MemberAssignment node)
            {
                Add(node.Member, node.Expression);
                return base.VisitMemberAssignment(node);
            }

            private void Add(MemberInfo member, Expression value)
            {
                // The compiler may name a member of an anonymous type by its getter.
                var key = (member.DeclaringType!, member is MethodInfo getter ? getter.Name["get_".Length..] : member.Name);
                if (!members.TryGetValue(key, out var values)) members[key] = values = [];
                values.Add(value);
            }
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
        if (method != FinalGroupingKey.BoxedKeyMethod
         && !(method.IsGenericMethod && method.GetGenericMethodDefinition() == FinalGroupingKey.KeyMethod))
            return null;

        var key = sqlExpressionFactory.ApplyDefaultTypeMapping(arguments[0]);
        return key is ColumnExpression { Column: not null } or JsonScalarExpression
            || !key.Type.IsValueType || Nullable.GetUnderlyingType(key.Type) is not null
                   ? key
                   : new SqlUnaryExpression(ExpressionType.Convert, key, typeof(Nullable<>).MakeGenericType(key.Type), key.TypeMapping);
    }
}
