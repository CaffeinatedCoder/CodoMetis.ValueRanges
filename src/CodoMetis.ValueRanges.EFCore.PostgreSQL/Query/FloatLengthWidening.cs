using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Types every value a float range length is compared with as the length meets it, so a <c>NaN</c> is refused
/// wherever it can reach the length (#734, #799), and no value that cannot reach it is touched (#804).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ValueRangesMemberTranslator"/> gives a float length the mapping that refuses <c>NaN</c> and writes
/// <c>float8out</c>'s text (#693), and a value compared with the length directly takes that mapping. C# compares a
/// <c>float?</c> with a <c>double</c> by converting the length, <c>(double?)r.Ratio.Length &lt; double.NaN</c>, and
/// EF Core types that conversion as a plain <c>double precision</c>, so the value took the plain mapping: the
/// comparison ran in SQL, where PostgreSQL sorts <c>NaN</c> above every number, and answered true where memory
/// answers false.
/// </para>
/// <para>
/// Here every <c>double</c> or <c>float</c> parameter and constant that can reach a float length in a comparison,
/// and every captured collection of them, is given the refusing mapping of its type, naming the length's range type:
/// binding <c>NaN</c> throws, and a finite constant is written as a typed literal, as for an unwidened length. Which
/// node the value sits under is not asked (#799). It runs from
/// <see cref="ValueRangesParameterBasedSqlProcessorFactory"/>, after the translation has inferred the operands'
/// mappings, and depends on no parameter's value, so the processed tree stays cacheable.
/// </para>
/// <para>
/// Two things stop a value from reaching the length, and both are read off the tree rather than listed by node
/// (#804). A predicate answers true or false, so nothing below one is compared with the length:
/// <c>(r.Score.Length &gt; 1) == double.IsNaN(r.Plain)</c> holds the <c>NaN</c> Npgsql writes for <c>IsNaN</c>, and a
/// subquery's <c>WHERE</c> holds whatever its own columns are compared with. And a value whose mapping came from a
/// property, one with a value converter or another store type than <c>double precision</c> or <c>real</c>, is that
/// property's: giving it the refusing mapping would bind it unconverted.
/// </para>
/// </remarks>
internal static class FloatLengthWidening
{
    /// <summary>Retypes every operand compared with a widened float length in <paramref name="queryExpression"/>.</summary>
    public static Expression Retype(Expression queryExpression, IRelationalTypeMappingSource typeMappingSource)
        => new Visitor(typeMappingSource).Visit(queryExpression);

    /// <summary>
    /// A model with nothing in it: the type mapping source asks one for a type's configured mapping before it builds a
    /// collection's mapping from its element's, and the processor has no model to hand it.
    /// </summary>
    private static readonly IModel NoModel = new ModelBuilder(new ConventionSet()).FinalizeModel();

    private sealed class Visitor(IRelationalTypeMappingSource typeMappingSource) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            var visited = base.VisitExtension(node);
            if (visited is not SqlBinaryExpression { OperatorType: var op } binary || !IsComparison(op)) return visited;

            return LengthFinder.Find(binary) is { } length ? new Retyper(binary, length, typeMappingSource).Visit(binary)! : visited;
        }

        private static bool IsComparison(ExpressionType op)
            => op is ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan
                  or ExpressionType.GreaterThanOrEqual or ExpressionType.Equal or ExpressionType.NotEqual;
    }

    /// <summary>
    /// Whether <paramref name="node"/> is a predicate inside <paramref name="comparison"/>: a comparison, an
    /// <c>IN</c>, a <c>LIKE</c>, a subquery's <c>WHERE</c>, anything that answers true or false. Its operands are
    /// compared with each other, and what leaves it is a boolean, so no value below it reaches the length (#804).
    /// </summary>
    private static bool IsInnerPredicate(Expression node, SqlBinaryExpression comparison)
        => node is SqlExpression { Type: var type }
        && !ReferenceEquals(node, comparison)
        && (Nullable.GetUnderlyingType(type) ?? type) == typeof(bool);

    /// <summary>
    /// The mapping of the first float length a comparison holds as a value: the length itself, under a conversion, a
    /// function or arithmetic, or in a subquery's projection. Which node it sits under is not asked (#799): three
    /// fixes named the nodes a length may sit under, and each left one out. A length inside an inner predicate is that
    /// predicate's (#804).
    /// </summary>
    private sealed class LengthFinder(SqlBinaryExpression comparison) : ExpressionVisitor
    {
        private RelationalTypeMapping? _length;

        public static RelationalTypeMapping? Find(SqlBinaryExpression comparison)
        {
            var finder = new LengthFinder(comparison);
            finder.Visit(comparison);
            return finder._length;
        }

        public override Expression? Visit(Expression? node)
        {
            if (_length is not null || node is null || IsInnerPredicate(node, comparison)) return node;
            if (node is SqlExpression { TypeMapping: var mapping }
             && !(node is SqlParameterExpression or SqlConstantExpression)
             && ValueRangesMemberTranslator.IsFloatLength(mapping))
            {
                _length = mapping;
                return node;
            }

            return base.Visit(node);
        }
    }

    /// <summary>
    /// Gives every <c>double</c> or <c>float</c> parameter and constant that can reach the float length of a
    /// comparison the refusing mapping of its type, naming the length's range type, whichever node it sits under: a
    /// conversion, arithmetic, a <c>CASE</c> result, a function such as <c>abs</c> or <c>power</c>, or a subquery's
    /// projection (#788, #793, #799). Any of them can carry a <c>NaN</c> to the comparison, and a list of the ones that
    /// can was incomplete three times. An inner predicate cannot, and a property's own mapping stays (#804).
    /// </summary>
    private sealed class Retyper(SqlBinaryExpression comparison, RelationalTypeMapping length, IRelationalTypeMappingSource typeMappingSource)
        : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
            => node is null || IsInnerPredicate(node, comparison) ? node : base.Visit(node);

        protected override Expression VisitExtension(Expression node)
            => node switch
            {
                SqlParameterExpression parameter when Refusing(parameter) is { } mapping => parameter.ApplyTypeMapping(mapping),
                SqlConstantExpression constant when Refusing(constant) is { } mapping   => constant.ApplyTypeMapping(mapping),
                _                                                                       => base.VisitExtension(node)
            };

        /// <summary>
        /// The refusing mapping for <paramref name="value"/>: its own for a <c>double</c> or a <c>float</c>, and for a
        /// collection of them, <c>values[r.Id % 4]</c> or <c>values.Where(…).Max()</c>, the collection's mapping over
        /// the refusing element, so a <c>NaN</c> anywhere in it is refused when it is bound.
        /// </summary>
        private RelationalTypeMapping? Refusing(SqlExpression value)
        {
            if (ValueRangesMemberTranslator.FloatLengthMapping(length, value.Type) is { } own)
                return IsPlainFloat(value.TypeMapping) ? own : null;

            if (ElementType(value.Type) is not { } elementType
             || ValueRangesMemberTranslator.FloatLengthMapping(length, elementType) is not { } element
             || !IsPlainFloat(value.TypeMapping?.ElementTypeMapping as RelationalTypeMapping))
                return null;

            return typeMappingSource.FindMapping(value.Type, NoModel, element) as RelationalTypeMapping;
        }

        /// <summary>
        /// Whether <paramref name="mapping"/> is the provider's own for a <c>double</c> or a <c>float</c>, or none yet.
        /// One with a value converter or another store type came from a property the value is compared with or
        /// written to, and binds the value as that column holds it; replacing it would bind the value unconverted
        /// (#804). A refusing mapping has a converter too, so a value that already has one is left as it is.
        /// </summary>
        private static bool IsPlainFloat(RelationalTypeMapping? mapping)
            => mapping is null or { Converter: null, StoreType: "double precision" or "real" };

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
