using System.Collections.Immutable;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Lets a query ask a question of a value set's elements, <c>b.Tags.Values.Any(t =&gt; t.StartsWith("urgent-"))</c>,
/// by inlining the question into a call <see cref="SetElementTranslator"/> translates (#95).
/// </summary>
/// <remarks>
/// <para>
/// A value set is mapped as a scalar, so EF Core has no table source for it: EF Core queries a collection
/// only when it is a property mapped as a primitive collection, or a parameter. <c>Values</c> is an
/// <see cref="ImmutableArray{T}"/>, whose <c>Any</c> and <c>All</c> bind to <see cref="ImmutableArrayExtensions"/>,
/// which EF Core does not know either. So the question is rewritten before EF Core sees it:
/// </para>
/// <list type="bullet">
///   <item><c>Any(p)</c> → <see cref="SetElements.Exists{TSet}"/> with <c>p</c>'s body;</item>
///   <item><c>All(p)</c> → <see cref="SetElements.None{TSet}"/> with <c>!p</c>;</item>
///   <item><c>Count(p)</c> → <see cref="SetElements.Count{TSet}"/>, and <c>LongCount(p)</c> → <see cref="SetElements.LongCount{TSet}"/>;</item>
///   <item>any number of <c>Where</c> and <c>Select</c> before them, folded in: a <c>Where</c> adds its
///   predicate, a <c>Select</c> replaces the element with its projection.</item>
/// </list>
/// <para>
/// The lambda's parameter becomes <see cref="SetElements.Element{TSet,T}"/> at the question's depth, so a
/// question inside another question's lambda names its own set's element. These questions do not depend
/// on the order of the elements, which <c>unnest</c> reads as stored (canonical only for rows this library
/// wrote), so they agree with memory for any row. <c>First</c>, <c>ElementAt</c>, <c>Min</c>, <c>Sum</c>
/// and the rest over <c>Values</c> are left as written and run in memory in a final projection.
/// </para>
/// </remarks>
internal sealed class SetElementQueryRewriter : ExpressionVisitor
{
    private int _depth;

    /// <summary>How many questions have been rewritten so far: whether naming a <c>let</c>'s value let one more through.</summary>
    private int _questions;

    /// <summary><paramref name="queryExpression"/> with every question over a value set's elements rewritten.</summary>
    public static Expression Rewrite(Expression queryExpression) => new SetElementQueryRewriter().Visit(queryExpression);

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (node.Method.Name is "Any" or "All" or "Count" or "LongCount" && Question(node) is { } rewritten)
        {
            _questions++;
            return rewritten;
        }

        return node.Method.DeclaringType == typeof(Queryable) && node.Arguments.Count >= 2 && Named(node) is { } named
                   ? named
                   : base.VisitMethodCall(node);
    }

    /// <summary>
    /// <paramref name="node"/> with each of its lambdas reading a <c>let</c>'s value, or another member of an anonymous
    /// projection before it, as the expression that member was given, where that lets a question through (#741).
    /// </summary>
    /// <remarks>
    /// Query syntax writes <c>let codes = b.Codes.Values</c> as <c>Select(b =&gt; new { b, codes = b.Codes.Values })</c>,
    /// and the next operator reads <c>t.codes</c>. EF Core puts the expression back in its place only after this rewrite
    /// has run, so the question's source is a member of an anonymous type here. Read as <c>t.b.Codes.Values</c> it is
    /// the source a direct question has. A lambda that asks no more questions that way is left as written.
    /// </remarks>
    private Expression? Named(MethodCallExpression node)
    {
        var source    = Visit(node.Arguments[0])!;
        var arguments = new Expression[node.Arguments.Count];
        arguments[0]  = source;
        var changed   = source != node.Arguments[0];

        for (var i = 1; i < node.Arguments.Count; i++)
        {
            var argument = node.Arguments[i];
            if (Lambda(argument) is { Parameters: [var element] } lambda
             && Resolved(lambda.Body, element, node.Arguments[0]) is var body && body != lambda.Body)
            {
                var before    = _questions;
                var rewritten = Visit(body)!;
                if (_questions > before)
                {
                    var named = Expression.Lambda(lambda.Type, rewritten, lambda.Parameters);
                    arguments[i] = argument is UnaryExpression { NodeType: ExpressionType.Quote } ? Expression.Quote(named) : named;
                    changed      = true;
                    continue;
                }
            }

            arguments[i] = Visit(argument)!;
            changed     |= arguments[i] != argument;
        }

        return changed ? node.Update(node.Object, arguments) : node;
    }

    /// <summary>
    /// <paramref name="body"/> with each member of <paramref name="element"/>, an element of <paramref name="source"/>,
    /// read as the expression the anonymous projection that made <paramref name="source"/> gave it, and so on down
    /// through the projections before it: <c>t.codes</c> as <c>t.b.Codes.Values</c>.
    /// </summary>
    private static Expression Resolved(Expression body, Expression element, Expression source)
    {
        while (PassedThrough(source) is MethodCallExpression { Method.Name: "Select", Arguments: [var inner, var selector] } select
            && (select.Method.DeclaringType == typeof(Queryable) || select.Method.DeclaringType == typeof(Enumerable))
            && Lambda(selector) is { Parameters: [var parameter], Body: NewExpression { Members: { } members } projection }
            && Attribute.IsDefined(projection.Type, typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute)))
        {
            // The member that carries the element before the projection: query syntax always writes one.
            var carrier = projection.Arguments.IndexOf(parameter);
            if (carrier < 0)
                break;

            var before  = Expression.MakeMemberAccess(element, Property(projection.Type, members[carrier]));
            var initial = new Dictionary<string, Expression>(StringComparer.Ordinal);
            for (var m = 0; m < members.Count; m++)
                if (m != carrier)
                    initial[Property(projection.Type, members[m]).Name] = new Replacer(parameter, before).Visit(projection.Arguments[m])!;

            body    = new MemberResolver(element, initial).Visit(body)!;
            element = before;
            source  = inner;
        }

        return body;
    }

    /// <summary>
    /// <paramref name="source"/> without the operators that hand on each element unchanged, <c>Where</c>,
    /// <c>OrderBy</c>, <c>Skip</c>, <c>Take</c>, <c>Distinct</c> and the like: an element after them is an element
    /// the projection before them made (#741).
    /// </summary>
    /// <remarks>
    /// The operators are named rather than recognized by their types. <c>Select</c> can return the same anonymous type
    /// with other expressions in its members, <c>Concat</c> and <c>Union</c> take elements from a second sequence, and
    /// <c>Append</c> and <c>DefaultIfEmpty</c> add one: after any of them, a member need not be what the projection gave it.
    /// </remarks>
    private static Expression PassedThrough(Expression source)
    {
        source = Unconverted(source);
        while (source is MethodCallExpression { Method: var method, Arguments: [var inner, ..] } call
            && (method.DeclaringType == typeof(Queryable) || method.DeclaringType == typeof(EntityFrameworkQueryableExtensions))
            && PassingThrough.Contains(method.Name)
            && call.Type.IsGenericType && inner.Type.IsGenericType
            && call.Type.GetGenericArguments()[0] == inner.Type.GetGenericArguments()[0])
            source = Unconverted(inner);

        return source;
    }

    /// <summary>The query operators whose every element is an element of their source, unchanged.</summary>
    private static readonly HashSet<string> PassingThrough = new(StringComparer.Ordinal)
    {
        nameof(Queryable.Where), nameof(Queryable.OrderBy), nameof(Queryable.OrderByDescending), nameof(Queryable.ThenBy),
        nameof(Queryable.ThenByDescending), nameof(Queryable.Order), nameof(Queryable.OrderDescending), nameof(Queryable.Skip),
        nameof(Queryable.Take), nameof(Queryable.SkipWhile), nameof(Queryable.TakeWhile), nameof(Queryable.SkipLast),
        nameof(Queryable.TakeLast), nameof(Queryable.Distinct), nameof(Queryable.DistinctBy), nameof(Queryable.Reverse),
        nameof(EntityFrameworkQueryableExtensions.AsNoTracking), nameof(EntityFrameworkQueryableExtensions.AsTracking),
        nameof(EntityFrameworkQueryableExtensions.AsNoTrackingWithIdentityResolution),
        nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters), nameof(EntityFrameworkQueryableExtensions.IgnoreAutoIncludes),
        nameof(EntityFrameworkQueryableExtensions.TagWith), nameof(EntityFrameworkQueryableExtensions.TagWithCallSite),
    };

    /// <summary>The anonymous type's property a projection's member names: the compiler may name it by its getter.</summary>
    private static System.Reflection.PropertyInfo Property(Type type, System.Reflection.MemberInfo member)
        => type.GetProperty(member is System.Reflection.MethodInfo { Name: ['g', 'e', 't', '_', .. var name] } ? name : member.Name)!;

    /// <summary>Reads <c>element.member</c> as the expression the projection gave the member.</summary>
    private sealed class MemberResolver(Expression element, IReadOnlyDictionary<string, Expression> initial) : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
            => node.Expression is { } owner
            && ExpressionEqualityComparer.Instance.Equals(owner, element)
            && initial.TryGetValue(node.Member.Name, out var expression)
                   ? expression
                   : base.VisitMember(node);
    }

    private Expression? Question(MethodCallExpression terminal)
    {
        if (!IsSequenceOperator(terminal) || terminal.Arguments.Count is not (1 or 2))
            return null;

        // Walk the source chain down to Values, remembering the Where and Select calls on the way.
        var steps  = new Stack<MethodCallExpression>();
        var source = Unconverted(terminal.Arguments[0]);
        while (source is MethodCallExpression { Method.Name: "Where" or "Select", Arguments: [var inner, var lambda] } step
            && IsSequenceOperator(step)
            && Lambda(lambda) is { Parameters.Count: 1 })
        {
            steps.Push(step);
            source = Unconverted(inner);
        }

        if (ElementsOf(source) is not var (set, elementType))
            return null;

        var depth   = _depth;
        var element = (Expression)SetElements.ElementOf(set.Type, elementType, depth);
        var filters = new List<Expression>();

        foreach (var step in steps)
        {
            var lambda = Lambda(step.Arguments[1])!;
            var body   = Inline(lambda, element);
            if (step.Method.Name == "Where")
                filters.Add(body);
            else
                element = body;
        }

        var predicate = terminal.Arguments.Count == 2 && Lambda(terminal.Arguments[1]) is { Parameters.Count: 1 } question
                            ? Inline(question, element)
                            : null;
        if (terminal.Arguments.Count == 2 && predicate is null)
            return null;

        var receiver = Visit(set);

        // The lambdas may hold questions of their own, over another set: those are one level deeper.
        _depth++;
        try
        {
            Expression Where(Expression? last)
            {
                var all = last is null ? filters : [.. filters, last];
                return all.Count == 0
                           ? Expression.Constant(true)
                           : all.Select(f => Visit(f)!).Aggregate(Expression.AndAlso);
            }

            var exists = SetElements.ExistsMethod.MakeGenericMethod(set.Type);
            var none   = SetElements.NoneMethod.MakeGenericMethod(set.Type);
            var count  = SetElements.CountMethod.MakeGenericMethod(set.Type);
            var longCount = SetElements.LongCountMethod.MakeGenericMethod(set.Type);
            var level  = Expression.Constant(depth);

            return terminal.Method.Name switch
                   {
                       "Any"       => Expression.Call(exists, receiver, level, Where(predicate)),
                       "All"       => Expression.Call(none, receiver, level, Where(Expression.Not(predicate!))),
                       "Count"     => Expression.Call(count, receiver, level, Where(predicate)),
                       "LongCount" => Expression.Call(longCount, receiver, level, Where(predicate)),
                       _           => null
                   };
        }
        finally
        {
            _depth--;
        }
    }

    /// <summary><paramref name="lambda"/>'s body with its parameter replaced by <paramref name="element"/>.</summary>
    private static Expression Inline(LambdaExpression lambda, Expression element)
    {
        var body = new Replacer(lambda.Parameters[0], element).Visit(lambda.Body)!;
        return body.Type == lambda.ReturnType ? body : Expression.Convert(body, lambda.ReturnType);
    }

    private static bool IsSequenceOperator(MethodCallExpression call)
        => call.Method.IsStatic
        && (call.Method.DeclaringType == typeof(Enumerable) || call.Method.DeclaringType == typeof(ImmutableArrayExtensions));

    /// <summary>
    /// The set and its element type when <paramref name="expression"/> is a value set's <c>Values</c>, a
    /// range set itself, which is the list of its ranges (#94), a discrete range's <c>Values()</c> (#651), or a
    /// range's <c>Split(step)</c>, the list of its pieces (#652).
    /// </summary>
    private static (Expression Set, Type Element)? ElementsOf(Expression expression)
    {
        if (expression is MemberExpression { Member: System.Reflection.PropertyInfo { Name: "Values" } property, Expression: { } owner }
         && SetTypeRegistry.TryGetByClrType(owner.Type, out var definition)
         && property.PropertyType == typeof(ImmutableArray<>).MakeGenericType(definition.ElementClrType))
            return (owner, definition.ElementClrType);

        if (RangeTypeRegistry.TryGetByClrType(expression.Type, out var range, out var isSet) && isSet)
            return (expression, range.RangeClrType);

        // A discrete range's Values() or Values(step), declared on the range type itself (#651). The step is a
        // number of the range's own unit: a number, days or months. LocalDateRange.Values(Period) stays in memory.
        if (expression is MethodCallExpression { Method: { Name: "Values", IsStatic: false } method, Object: { } receiver } call
         && method.DeclaringType == receiver.Type
         && RangeTypeRegistry.TryGetByClrType(receiver.Type, out var discrete, out var receiverIsSet) && !receiverIsSet
         && method.ReturnType == typeof(IEnumerable<>).MakeGenericType(discrete.ElementClrType))
        {
            Type[] types = [receiver.Type, discrete.ElementClrType];
            return call.Arguments switch
                   {
                       [] => (Expression.Call(SetElements.SeriesMethod.MakeGenericMethod(types), receiver), discrete.ElementClrType),
                       [var step] when step.Type == typeof(int) || step.Type == typeof(long)
                           => (Expression.Call(SetElements.SteppedSeriesMethod.MakeGenericMethod([.. types, step.Type]), receiver, step),
                               discrete.ElementClrType),
                       _ => null
                   };
        }

        // A range's Split(step), declared on the range type itself (#652): a number of the range's own unit, or the
        // span a time or timestamp steps by (IRangeTypeDefinition.SplitStep). A float range's and a Period stay in
        // memory, as does Split(Func<…>). A span is bound through a converter of its own, which a column cannot take, so
        // a span that reads the row is left as written.
        if (expression is MethodCallExpression { Method: { Name: "Split", IsStatic: false } split, Object: { } whole, Arguments: [var splitStep] }
         && split.DeclaringType == whole.Type
         && split.ReturnType == typeof(IEnumerable<>).MakeGenericType(whole.Type)
         && RangeTypeRegistry.TryGetByClrType(whole.Type, out var cut, out var cutIsSet) && !cutIsSet
         && (splitStep.Type == typeof(int) || splitStep.Type == typeof(long) || splitStep.Type == typeof(decimal)
          || cut.SplitStep is { } span && span.Units.ModelClrType == splitStep.Type && !ReadsTheRow.In(splitStep)))
            return (Expression.Call(SetElements.PiecesMethod.MakeGenericMethod(whole.Type, splitStep.Type), whole, splitStep), whole.Type);

        return null;
    }

    /// <summary>Finds a lambda's parameter: an expression that has one cannot be evaluated before the query.</summary>
    private sealed class ReadsTheRow : ExpressionVisitor
    {
        private bool _found;

        public static bool In(Expression expression)
        {
            var finder = new ReadsTheRow();
            finder.Visit(expression);
            return finder._found;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            _found = true;
            return node;
        }
    }

    /// <summary><paramref name="expression"/> without the conversions the compiler writes around a sequence.</summary>
    private static Expression Unconverted(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs, Operand: var operand })
            expression = operand;
        return expression;
    }

    private static LambdaExpression? Lambda(Expression expression)
        => expression is UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression quoted }
               ? quoted
               : expression as LambdaExpression;

    private sealed class Replacer(ParameterExpression parameter, Expression replacement) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == parameter ? replacement : node;
    }
}
