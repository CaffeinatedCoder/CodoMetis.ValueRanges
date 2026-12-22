namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit.Internal;

/// <summary>
/// Marks a parameter whose lambda becomes part of a declaration, for SchemaKit's analyzer (#1141): what
/// SchemaKit's translator refuses there is an error (<c>SK2001</c> and following) where a consumer
/// compiles the lambda, as in SchemaKit's own factories, and not first in <c>OnModelCreating</c>.
/// </summary>
/// <remarks>
/// The analyzer finds it by its name, in any namespace and internal, and reads one constructor argument, a
/// string: the provider SchemaKit spells the lambda for. Another name or another shape is no marker, and
/// nothing says so where it is written (<c>OverlapsAnalyzerTests</c> does).
/// </remarks>
/// <param name="spelling">The provider the lambda is spelled for: <c>PostgreSQL</c>.</param>
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
internal sealed class DeclarationLambdaAttribute(string spelling) : Attribute
{
    /// <summary>The provider the lambda is spelled for.</summary>
    public string Spelling { get; } = spelling;
}
