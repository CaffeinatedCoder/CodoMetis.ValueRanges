using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Computes <c>float</c> in <c>real</c> in the whole of a statement that asks a computed value or a column of a float
/// range or set, as .NET does (#1016).
/// </summary>
/// <remarks>
/// <para>
/// Npgsql writes <c>0.1f</c> as a bare <c>0.1</c>, which PostgreSQL types <c>numeric</c>, so <c>r."Small" + 0.1</c> is
/// computed in <c>double precision</c>, one ulp away from memory for some values, and a bound at the value memory
/// computes answered the other way (#894). So is a constant EF Core inlines after translation, <c>EF.Constant(k)</c>,
/// and a <c>float</c> a <c>double</c> operand computes before it widens (#927). Behind a derived table, a <c>VALUES</c>
/// list or an arm of a set operation the operand is a column, and the sum stands in the row source.
/// </para>
/// <para>
/// Typing the constants of the operand and the row source alone would change every other comparison with the value: <c>x.V == x.Small +
/// 0.1f</c> answered no row, with <c>real</c> on one side. So every <c>float</c> constant of the statement is typed, bare
/// ones included. Nothing is followed from column to column: a path missed there is a wrong answer without an error. A
/// statement without such a question is EF Core's alone and stays as it is.
/// </para>
/// <para>
/// Two things PostgreSQL computes worse in <c>real</c> than in the <c>double precision</c> it had are kept right.
/// <c>sum(real)</c> adds in <c>real</c>, where .NET adds in <c>double</c> and rounds once, so the values are added in
/// <c>double precision</c>. And <c>real</c> to <c>numeric</c> keeps six digits, where .NET converts the exact value, so a
/// <c>float</c> converted to <c>decimal</c> goes through <c>double precision</c>, which keeps fifteen.
/// </para>
/// </remarks>
internal static class FloatArithmetic
{
    public static Expression Rewrite(Expression command, IRelationalTypeMappingSource mappings)
    {
        var question = new Question();
        question.Visit(command);
        return question.Asked ? new InReal(mappings).Visit(command) : command;
    }

    /// <summary>Whether the command holds an operand <see cref="FiniteFloatSql.Operand"/> decided or left to be decided.</summary>
    private sealed class Question : ExpressionVisitor
    {
        public bool Asked { get; private set; }

        protected override Expression VisitExtension(Expression node)
        {
            Asked |= node is SqlExpression value && FiniteFloatSql.IsDecided(value);
            return Asked ? node : base.VisitExtension(node);
        }
    }

    private sealed class InReal(IRelationalTypeMappingSource mappings) : ExpressionVisitor
    {
        // Named float4, so the SQL generator writes the cast (see FiniteFloatSql.Tested).
        private readonly RelationalTypeMapping _real   = mappings.FindMapping(typeof(float), "float4")!;
        private readonly RelationalTypeMapping _double = mappings.FindMapping(typeof(double), "double precision")!;

        private bool _inOperand;

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                case SqlExpression value when !_inOperand && FiniteFloatSql.IsDecided(value):
                    _inOperand = true;
                    var operand = base.VisitExtension(node);
                    _inOperand = false;
                    return operand;

                // Inside an operand, a constant below a conversion to another type stays as EF Core writes it, its shortest
                // round-trip text, (decimal)(EF.Constant(k) + r.Small): real to numeric keeps six digits of it (#927).
                case SqlUnaryExpression { OperatorType: ExpressionType.Convert } when _inOperand && !IsFloatingPoint(node.Type):
                    return node;

                // Converted by itself, a constant is EF Core's text of it, which is exact; typed already, it is done.
                case SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var constant } when IsConstant(constant) && (!IsFloatingPoint(node.Type) || Underlying(node.Type) == typeof(float)):
                    return node;

                case SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var value } conversion
                    when Underlying(node.Type) == typeof(decimal) && IsHeldAsFloat(value):
                    return conversion.Update(Cast((SqlExpression)Visit(value), typeof(double), _double));

                case SqlFunctionExpression { Name: "sum", Arguments: [var summed] } sum when IsHeldAsFloat(summed is DistinctExpression { Operand: var distinct } ? distinct : summed):
                    var visited = (SqlFunctionExpression)base.VisitExtension(sum);
                    return Cast(visited.Update(visited.Instance, [InDouble(visited.Arguments![0])]), sum.Type, _real);

                case SqlExpression constant when IsConstant(constant):
                    return Cast(constant, typeof(float), _real);

                default:
                    return base.VisitExtension(node);
            }
        }

        private SqlExpression InDouble(SqlExpression value)
            => value is DistinctExpression distinct ? distinct.Update(InDouble(distinct.Operand)) : Cast(value, typeof(double), _double);

        private static SqlUnaryExpression Cast(SqlExpression value, Type type, RelationalTypeMapping mapping) => new(ExpressionType.Convert, value, type, mapping);
    }

    /// <summary>
    /// Whether EF Core writes <paramref name="value"/> as a bare number that .NET holds as a <c>float</c>. One beside a
    /// <c>float</c> kept as text or as <c>numeric</c> took that column's mapping and is written for it. A parameter written
    /// with <c>EF.Constant</c> is one too: EF Core's processor, which runs first, has inlined it.
    /// </summary>
    private static bool IsConstant(SqlExpression value)
        => value is SqlConstantExpression { Value: float } && IsHeldAsFloat(value);

    /// <summary>Whether a <c>float</c> is held as a floating-point number, not as text or <c>numeric</c>.</summary>
    private static bool IsHeldAsFloat(SqlExpression value)
        => Underlying(value.Type) == typeof(float)
        && (value.TypeMapping is not { } mapping
         || Underlying(mapping.Converter?.ProviderClrType ?? mapping.ClrType) is var held && IsFloatingPoint(held) && mapping.DbType is not System.Data.DbType.Decimal and not System.Data.DbType.VarNumeric
         && !mapping.StoreTypeNameBase.Equals("numeric", StringComparison.OrdinalIgnoreCase) && !mapping.StoreTypeNameBase.Equals("decimal", StringComparison.OrdinalIgnoreCase));

    private static bool IsFloatingPoint(Type type) => Underlying(type) is var t && (t == typeof(float) || t == typeof(double));

    private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;
}
