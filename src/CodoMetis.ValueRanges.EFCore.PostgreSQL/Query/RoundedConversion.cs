using System.Data;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Tells <c>Convert.ToInt32(x)</c>, which rounds half to even as PostgreSQL's cast does, from <c>(int)x</c>, which
/// truncates (#1016). Npgsql translates both to one node, <c>x::int</c>, and <see cref="FloatArithmetic"/> truncates the
/// second. This one is translated to the same SQL as a node of its own (<see cref="RoundedConversionExpression"/>).
/// </summary>
internal sealed class RoundedConversion(ISqlExpressionFactory sql) : IMethodCallTranslator
{
    // Npgsql's own mappings under another identity, so the two conversions of one value are not equal, and one of each, so two
    // equal ones are, as a GroupBy key and its projection must be.
    private static readonly Dictionary<string, RelationalTypeMapping> Rounded = new(StringComparer.Ordinal)
    {
        [nameof(Convert.ToByte)]  = new ByteTypeMapping("smallint", DbType.Byte),
        [nameof(Convert.ToInt16)] = new ShortTypeMapping("smallint", DbType.Int16),
        [nameof(Convert.ToInt32)] = new IntTypeMapping("integer", DbType.Int32),
        [nameof(Convert.ToInt64)] = new LongTypeMapping("bigint", DbType.Int64)
    };

    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
        => method.DeclaringType == typeof(Convert) && arguments is [var value] && (value.Type == typeof(float) || value.Type == typeof(double) || value.Type == typeof(decimal))
        && Rounded.TryGetValue(method.Name, out var mapping)
               ? new RoundedConversionExpression(sql.ApplyDefaultTypeMapping(value), method.ReturnType, mapping)
               : null;
}

/// <summary>
/// A conversion to an integer that rounds. The mapping alone does not say so: EF Core infers it for the other branch of a
/// condition and the other side of a comparison, <c>c ? Convert.ToInt32(x) : (int)x</c>.
/// </summary>
internal sealed class RoundedConversionExpression(SqlExpression operand, Type type, RelationalTypeMapping mapping)
    : SqlUnaryExpression(ExpressionType.Convert, operand, type, mapping)
{
    public override SqlUnaryExpression Update(SqlExpression operand)
        => ReferenceEquals(operand, Operand) ? this : new RoundedConversionExpression(operand, Type, TypeMapping!);

    public override bool Equals(object? obj) => obj is RoundedConversionExpression && base.Equals(obj);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), nameof(RoundedConversionExpression));
}
