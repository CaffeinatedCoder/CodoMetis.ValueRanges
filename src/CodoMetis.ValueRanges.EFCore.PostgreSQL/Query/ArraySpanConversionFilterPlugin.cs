using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Keeps EF Core from evaluating the implicit conversion of an array to a span, so that
/// <c>Int32Set.From(new[] { 1, 2 })</c> inline in a query reaches the query interceptor (#583).
/// </summary>
/// <remarks>
/// <para>
/// Since C# 14 an array converts to a span implicitly, and overload resolution prefers
/// <c>From(params ReadOnlySpan&lt;T&gt;)</c> to <c>From(IEnumerable&lt;T&gt;)</c>, so the tree holds
/// <c>ReadOnlySpan&lt;T&gt;.op_Implicit(array)</c>. EF Core evaluates a subtree that depends on nothing
/// in the query with the LINQ interpreter before any plugin sees the query, and the interpreter cannot
/// call a method that returns a ref struct: every such query threw "An exception was thrown while
/// attempting to evaluate a LINQ query parameter expression". EF Core rewrites the conversion away for
/// <see cref="MemoryExtensions"/> only.
/// </para>
/// <para>
/// Declared not evaluatable, the conversion stays in the tree with the array under it, which EF Core
/// keeps as an inline array of constants and parameters, and the query interceptor replaces the call
/// with its <see cref="IEnumerable{T}"/> overload. No expression that evaluates today is changed: the
/// interpreter fails on every one that holds this conversion.
/// </para>
/// </remarks>
internal sealed class ArraySpanConversionFilterPlugin : IEvaluatableExpressionFilterPlugin
{
    public bool IsEvaluatableExpression(Expression expression)
        => !IsArrayToSpan(expression);

    /// <summary><c>Span&lt;T&gt;.op_Implicit(T[])</c> or <c>ReadOnlySpan&lt;T&gt;.op_Implicit(T[])</c>.</summary>
    internal static bool IsArrayToSpan(Expression expression)
        => expression is MethodCallExpression
           {
               Method: { Name: "op_Implicit", DeclaringType: { IsGenericType: true } declaringType },
               Arguments: [{ Type.IsArray: true }]
           }
           && declaringType.GetGenericTypeDefinition() is var definition
           && (definition == typeof(ReadOnlySpan<>) || definition == typeof(Span<>));
}
