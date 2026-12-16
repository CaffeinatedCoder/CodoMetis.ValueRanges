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

    /// <summary>The function <see cref="FinalGroupingKeyTranslator"/> emits until <see cref="Expand"/> takes it out.</summary>
    public const string Placeholder = "valueranges_final_grouping_key_without_sql_guard";

    /// <summary>The query with every <see cref="Placeholder"/> replaced by its argument, whose SQL is left as it is.</summary>
    public static Expression Expand(Expression queryExpression) => new Expander().Visit(queryExpression);

    private sealed class Expander : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node is SqlFunctionExpression { Name: Placeholder, Arguments: [var key] }
                   ? Visit(key)
                   : base.VisitExtension(node);
    }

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

    /// <summary>
    /// EF Core 10.0.0 and 10.0.1 take a SQL expression typed as the type under the nullable for a non-nullable value and write
    /// <c>COALESCE(x, 0)</c> over a <c>DefaultIfEmpty</c> of it (dotnet/efcore#37178, fixed in 10.0.2): a row that has no bound
    /// got <c>0</c>, not <c>null</c>. The projected bound is declared as nullable there, as a grouping key is.
    /// </summary>
    private static readonly bool CoalescesNullableProjections = typeof(DbContext).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion is { } text
        && Version.TryParse(text.Split('+', '-')[0], out var version) && version < new Version(10, 0, 2);

    /// <summary>Marks the selector of a <c>Select(…).DefaultIfEmpty()</c> that reads a bound, where EF Core would turn its <c>NULL</c> into a zero.</summary>
    public static Expression RewriteDefaultIfEmpty(Expression query, DbContext? context)
        => CoalescesNullableProjections && context is not null ? new DefaultIfEmptyMarker(context).Visit(query) : query;

    private sealed class DefaultIfEmptyMarker(DbContext context) : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node is { Method: { Name: nameof(Queryable.DefaultIfEmpty), DeclaringType: var type }, Arguments: [MethodCallExpression { Method.Name: nameof(Queryable.Select), Arguments: [var source, var selected] } select] }
                && (type == typeof(Queryable) || type == typeof(Enumerable))
                && (selected is UnaryExpression { Operand: LambdaExpression quoted } ? quoted : selected as LambdaExpression) is { } selector)
            {
                var body = new Wrapper(new LibraryKey(source, context.Model), context).Wrap(selector.Body);
                if (body != selector.Body)
                {
                    var lambda = Expression.Lambda(selector.Type, body, selector.Parameters);
                    return node.Update(null, [select.Update(null, [Visit(source), selected is UnaryExpression ? Expression.Quote(lambda) : lambda])]);
                }
            }

            return base.VisitMethodCall(node);
        }
    }

    /// <summary>Whether an overload has no result selector: one gives a sequence of what the selector makes, a type parameter.</summary>
    private static bool ReturnsTheGroups(MethodInfo groupBy)
        => !groupBy.GetGenericMethodDefinition().ReturnType.GetGenericArguments()[0].IsGenericParameter;

    private sealed class Wrapper(LibraryKey library, DbContext context)
    {
        private readonly IRelationalTypeMappingSource _mappings = context.GetService<IRelationalTypeMappingSource>();
        private          int                          _depth;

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

            if (library.Rebuild(key) is { } rebuilt)
            {
                // A row made of the row before it: r.Next.Next has no end.
                if (_depth == 8) return key;
                _depth++;
                var wrapped = Wrap(rebuilt);
                _depth--;
                return Marked(wrapped) ? wrapped : key;
            }

            if (key.Type == typeof(object)) return library.Reads(key) ? Expression.Call(BoxedKeyMethod, key) : key;

            // A nullable struct is no scalar where it is mapped as a complex type.
            return Nullable.GetUnderlyingType(key.Type) is { } type
                && (RangeTypeRegistry.TryGetByElementType(type, out _) || _mappings.FindMapping(type, context.Model) is not null)
                && library.Reads(key)
                       ? Expression.Call(KeyMethod.MakeGenericMethod(type), key)
                       : key;
        }

        private static bool Marked(Expression key)
            => key switch
               {
                   NewExpression composite        => composite.Arguments.Any(Marked),
                   MemberInitExpression composite => composite.Bindings.Any(b => b is MemberAssignment member && Marked(member.Expression)),
                   MethodCallExpression call      => call.Method.DeclaringType == typeof(FinalGroupingKey),
                   _                              => false
               };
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
        private readonly Dictionary<Type, List<Expression>>                     _made = [];
        private readonly bool                                                 _inSource;
        private readonly HashSet<(Type, string)>                              _followed = [];
        private          bool                                                 _found;

        public LibraryKey(Expression source, IModel model)
        {
            _model = model;
            var projections = new Projections(_projected, _made);
            projections.Visit(source);
            _inSource = projections.ReadsLibraryValue;
        }

        /// <summary>
        /// <paramref name="key"/>, an object an earlier projection made, made again of its members, as EF Core reads it:
        /// <c>x.k</c> as <c>new { x.k.L, x.k.Plain }</c>. <see langword="null"/> for any other key, and for an object whose
        /// members are not named or that projections make with different ones.
        /// </summary>
        public Expression? Rebuild(Expression key)
        {
            if (key is NewExpression or MemberInitExpression) return null;

            List<Expression> made = [];
            if (!Made(key, made, []) || made.Count == 0) return null;

            switch (made[0])
            {
                case NewExpression { Members: { } members, Constructor: { } constructor }:
                    return Expression.New(constructor, members.Select(Member), members);

                case MemberInitExpression initializer when Assigned(initializer) is { } names
                                                        && made.All(m => Assigned(m)?.SetEquals(names) == true):
                    return Expression.MemberInit(
                        initializer.NewExpression, initializer.Bindings.Select(b => Expression.Bind(b.Member, Member(b.Member))));

                default: return null;
            }

            Expression Member(MemberInfo member)
                => member is MethodInfo getter ? Expression.Property(key, getter) : Expression.MakeMemberAccess(key, member);

            static HashSet<MemberInfo>? Assigned(Expression made)
                => made is MemberInitExpression { NewExpression.Arguments.Count: 0, Bindings: var bindings } && bindings.All(b => b is MemberAssignment)
                       ? [.. bindings.Select(b => b.Member)]
                       : null;
        }

        /// <summary>The expressions that make <paramref name="value"/>, or <see langword="false"/> where the tree does not name one.</summary>
        private bool Made(Expression value, List<Expression> made, HashSet<(Type, string)> followed)
        {
            switch (value)
            {
                case NewExpression or MemberInitExpression:
                    made.Add(value);
                    return true;

                case MemberExpression { Member: var member } when _projected.TryGetValue((member.DeclaringType!, member.Name), out var values):
                    return !followed.Add((member.DeclaringType!, member.Name)) || values.All(v => Made(v, made, followed));

                // A row, or the key of an earlier group.
                case ParameterExpression or MemberExpression { Expression: ParameterExpression, Member.Name: nameof(IGrouping<,>.Key) }
                    when _made.TryGetValue(value.Type, out var objects):
                    made.AddRange(objects);
                    return true;

                default: return false;
            }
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
        private sealed class Projections(
            Dictionary<(Type Type, string Name), List<Expression>> members, Dictionary<Type, List<Expression>> made) : ExpressionVisitor
        {
            public bool ReadsLibraryValue { get; private set; }

            public override Expression? Visit(Expression? node)
            {
                ReadsLibraryValue |= IsLibraryValue(node);
                return base.Visit(node);
            }

            protected override Expression VisitNew(NewExpression node)
            {
                Made(node);
                for (var i = 0; i < node.Members?.Count; i++) Add(node.Members[i], node.Arguments[i]);
                return base.VisitNew(node);
            }

            protected override Expression VisitMemberInit(MemberInitExpression node)
            {
                Made(node);
                foreach (var binding in node.Bindings) VisitMemberBinding(binding);
                Visit(node.NewExpression.Arguments);
                return node;
            }

            private void Made(Expression node)
            {
                if (!made.TryGetValue(node.Type, out var nodes)) made[node.Type] = nodes = [];
                nodes.Add(node);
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
/// <para>
/// EF Core reads the key's type when it translates the <c>GroupBy</c>, so the nullable type has to be on a node then. A
/// conversion node would do it, and EF Core 10 writes every conversion as a <c>CAST</c> to the type mapping it inferred for
/// the key, which can be narrower than the value: <c>numeric(10,2)</c> for <c>Rate * lower(x)</c>, <c>date</c> for
/// <c>Day ?? lower(x)</c>. So the node is a placeholder function, declared as the nullable type, that
/// <see cref="FinalGroupingKey.Expand"/> replaces by its argument on the final tree, from the decorated processor
/// (<see cref="ValueRangesParameterBasedSqlProcessorFactory"/>). The SQL of the key is the SQL it would have had without
/// this library. A plain column stays as it is: EF Core throws for its <c>NULL</c> keys with and without this library.
/// </para>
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
                   : new SqlFunctionExpression(
                       FinalGroupingKey.Placeholder,
                       [key],
                       nullable: true,
                       argumentsPropagateNullability: [false],
                       typeof(Nullable<>).MakeGenericType(key.Type),
                       key.TypeMapping);
    }
}
