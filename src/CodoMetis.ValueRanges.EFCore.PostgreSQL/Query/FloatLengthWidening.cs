using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Types the value a widened float range length is compared with as the length meets it, so a <c>NaN</c> is refused
/// there too (#734).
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
/// Here a parameter or constant compared with a length behind a conversion, or met by arithmetic over one, is given
/// the refusing mapping of its own type, naming the length's range type: binding <c>NaN</c> throws, and a finite
/// constant is written as a typed literal, as for an unwidened length. It runs from <see cref="ValueRangesParameterBasedSqlProcessorFactory"/>, after the translation has
/// inferred the operands' mappings, and depends on no parameter's value, so the processed tree stays cacheable.
/// </para>
/// </remarks>
internal static class FloatLengthWidening
{
    /// <summary>Retypes every operand compared with a widened float length in <paramref name="queryExpression"/>.</summary>
    public static Expression Retype(Expression queryExpression) => new Visitor().Visit(queryExpression);

    private sealed class Visitor : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            var visited = base.VisitExtension(node);
            if (visited is not SqlBinaryExpression { OperatorType: var op } binary || !IsComparison(op)) return visited;

            if (Widened(binary.Left, widened: false) is { } left)
                return binary.Update(left.Side, Retyped(binary.Right, left.Length) ?? binary.Right);
            if (Widened(binary.Right, widened: false) is { } right)
                return binary.Update(Retyped(binary.Left, right.Length) ?? binary.Left, right.Side);

            return visited;
        }

        private static bool IsComparison(ExpressionType op)
            => op is ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan
                  or ExpressionType.GreaterThanOrEqual or ExpressionType.Equal or ExpressionType.NotEqual;

        /// <summary>
        /// The length's mapping, where <paramref name="side"/> computes a float length through a widening conversion,
        /// directly or under arithmetic (<c>(double?)r.Ratio.Length + 0.0</c>), with each parameter or constant the
        /// arithmetic meets retyped as the length meets it; <see langword="null"/> for anything else. Without a
        /// conversion EF Core has already given the arithmetic and its operands the length's mapping.
        /// </summary>
        private static (SqlExpression Side, RelationalTypeMapping Length)? Widened(SqlExpression side, bool widened)
        {
            switch (side)
            {
                case SqlUnaryExpression { OperatorType: ExpressionType.Convert } convert
                    when Widened(convert.Operand, widened: true) is { } operand:
                    return (convert.Update(operand.Side), operand.Length);

                case SqlUnaryExpression { OperatorType: ExpressionType.Negate } negate
                    when Widened(negate.Operand, widened) is { } operand:
                    return (negate.Update(operand.Side), operand.Length);

                case SqlBinaryExpression
                    {
                        OperatorType: ExpressionType.Add or ExpressionType.Subtract or ExpressionType.Multiply
                                   or ExpressionType.Divide or ExpressionType.Modulo
                    } arithmetic:
                {
                    var left  = Widened(arithmetic.Left, widened);
                    var right = Widened(arithmetic.Right, widened);
                    if ((left ?? right) is not { Length: var length }) return null;

                    return (arithmetic.Update(
                                left?.Side ?? Retyped(arithmetic.Left, length) ?? arithmetic.Left,
                                right?.Side ?? Retyped(arithmetic.Right, length) ?? arithmetic.Right),
                            length);
                }

                case { TypeMapping: var mapping } when widened && ValueRangesMemberTranslator.IsFloatLength(mapping):
                    return (side, mapping!);

                default:
                    return null;
            }
        }

        /// <summary>
        /// The parameter or constant under any conversions, given the refusing mapping of its type for the length whose
        /// mapping is <paramref name="length"/>; <see langword="null"/> for anything else.
        /// </summary>
        private static SqlExpression? Retyped(SqlExpression expression, RelationalTypeMapping length)
        {
            switch (expression)
            {
                case SqlUnaryExpression { OperatorType: ExpressionType.Convert } convert
                    when Retyped(convert.Operand, length) is { } operand:
                    return convert.Update(operand);
                case SqlParameterExpression or SqlConstantExpression
                    when ValueRangesMemberTranslator.FloatLengthMapping(length, expression.Type) is { } mapping
                      && !ReferenceEquals(expression.TypeMapping, mapping):
                    return expression switch
                    {
                        SqlParameterExpression parameter => parameter.ApplyTypeMapping(mapping),
                        SqlConstantExpression constant   => constant.ApplyTypeMapping(mapping),
                        _                                => null
                    };
                default:
                    return null;
            }
        }
    }
}
