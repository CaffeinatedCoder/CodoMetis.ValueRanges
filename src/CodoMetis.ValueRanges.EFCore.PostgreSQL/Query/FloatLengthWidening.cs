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
/// Here a parameter or constant compared with a length behind a conversion, or met by arithmetic over one or on the
/// other side of the comparison (#793), is given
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

            if (Length(binary.Left) is { } left)
                return binary.Update(left.Side, Retyped(binary.Right, left.Length) ?? binary.Right);
            if (Length(binary.Right) is { } right)
                return binary.Update(Retyped(binary.Left, right.Length) ?? binary.Left, right.Side);

            return visited;
        }

        /// <summary>
        /// <paramref name="side"/> where it computes a float length: through a widening conversion
        /// (<see cref="Widened"/>), or as it is. An unwidened length has given its mapping to a value it is compared
        /// with directly, but not to one under a conversion of a <c>CASE</c> or a <c>COALESCE</c>, as in
        /// <c>r.Score.Length &lt; (r.Id &gt; 0 ? nanf : 1f)</c>, where C# converts the whole conditional (#788).
        /// </summary>
        private static (SqlExpression Side, RelationalTypeMapping Length)? Length(SqlExpression side, bool widened = false)
            => Widened(side, widened)
            ?? (ValueRangesMemberTranslator.IsFloatLength(side.TypeMapping) ? (side, side.TypeMapping!) : null);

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

                // A length one branch of a CASE or one argument of a COALESCE gives: the other branches are values the
                // comparison meets in the length's place, as in ((double?)r.Ratio.Length ?? nan) > 1.0 (#788).
                case CaseExpression conditional:
                {
                    var results = Results(conditional);
                    var sides   = results.Select(result => Widened(result, widened)).ToList();
                    if (sides.FirstOrDefault(found => found is not null) is not { Length: var length }) return null;

                    return (WithResults(conditional, [.. results.Select((result, i) => sides[i]?.Side ?? Retyped(result, length) ?? result)]), length);
                }

                case SqlFunctionExpression { Name: "COALESCE", Arguments: { } arguments } coalesce:
                {
                    var sides = arguments.Select(argument => Widened(argument, widened)).ToList();
                    if (sides.FirstOrDefault(found => found is not null) is not { Length: var length }) return null;

                    return (coalesce.Update(coalesce.Instance, [.. arguments.Select((argument, i) => sides[i]?.Side ?? Retyped(argument, length) ?? argument)]), length);
                }

                // Math.Max and Math.Min over a length: GREATEST and LEAST return the NaN an argument holds, since it
                // sorts above every number, where .NET returns it too and then answers false. An unwidened length
                // counts here as well, as the provider types each argument on its own (#793).
                case SqlFunctionExpression { Name: "GREATEST" or "LEAST", Arguments: { } arguments } extreme:
                {
                    var sides = arguments.Select(argument => Length(argument, widened)).ToList();
                    if (sides.FirstOrDefault(found => found is not null) is not { Length: var length }) return null;

                    return (extreme.Update(extreme.Instance, [.. arguments.Select((argument, i) => sides[i]?.Side ?? Retyped(argument, length) ?? argument)]), length);
                }

                case { TypeMapping: var mapping } when widened && ValueRangesMemberTranslator.IsFloatLength(mapping):
                    return (side, mapping!);

                default:
                    return null;
            }
        }

        /// <summary>
        /// The parameter or constant under any conversions, given the refusing mapping of its type for the length whose
        /// mapping is <paramref name="length"/>; <see langword="null"/> for anything else. A <c>CASE</c> and a
        /// <c>COALESCE</c> pass it on to every value they may return, so a <c>NaN</c> chosen per row,
        /// <c>r.Id &gt; 0 ? nan : 1.0</c>, is refused as one compared directly is (#788). Arithmetic, <c>GREATEST</c>
        /// and <c>LEAST</c> pass it on to every operand, since each returns the <c>NaN</c> an operand holds:
        /// <c>r.Ratio.Length &lt; nan + r.Id</c> (#793).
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
                case SqlUnaryExpression { OperatorType: ExpressionType.Negate } negate
                    when Retyped(negate.Operand, length) is { } operand:
                    return negate.Update(operand);
                case SqlBinaryExpression
                    {
                        OperatorType: ExpressionType.Add or ExpressionType.Subtract or ExpressionType.Multiply
                                   or ExpressionType.Divide or ExpressionType.Modulo
                    } arithmetic:
                {
                    var (left, right) = (Retyped(arithmetic.Left, length), Retyped(arithmetic.Right, length));
                    return left is null && right is null ? null : arithmetic.Update(left ?? arithmetic.Left, right ?? arithmetic.Right);
                }
                case CaseExpression conditional:
                {
                    var results = Results(conditional);
                    var retyped = results.Select(result => Retyped(result, length)).ToList();
                    return retyped.Any(result => result is not null)
                        ? WithResults(conditional, [.. results.Select((result, i) => retyped[i] ?? result)])
                        : null;
                }
                case SqlFunctionExpression { Name: "COALESCE" or "GREATEST" or "LEAST", Arguments: { } arguments } function:
                {
                    var retyped = arguments.Select(argument => Retyped(argument, length)).ToList();
                    return retyped.Any(argument => argument is not null)
                        ? function.Update(function.Instance, [.. arguments.Select((argument, i) => retyped[i] ?? argument)])
                        : null;
                }
                default:
                    return null;
            }
        }

        /// <summary>Every value <paramref name="conditional"/> may return: its <c>WHEN</c> results, then its <c>ELSE</c>.</summary>
        private static List<SqlExpression> Results(CaseExpression conditional)
            => conditional.ElseResult is { } otherwise
                ? [.. conditional.WhenClauses.Select(clause => clause.Result), otherwise]
                : [.. conditional.WhenClauses.Select(clause => clause.Result)];

        /// <summary><paramref name="conditional"/> returning <paramref name="results"/>, in <see cref="Results"/>' order.</summary>
        private static CaseExpression WithResults(CaseExpression conditional, List<SqlExpression> results)
            => conditional.Update(
                conditional.Operand,
                [.. conditional.WhenClauses.Select((clause, i) => new CaseWhenClause(clause.Test, results[i]))],
                conditional.ElseResult is null ? null : results[^1]);
    }
}
