using System.Data;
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
/// second. This one is translated to the same SQL under a mapping of its own.
/// </summary>
internal sealed class RoundedConversion(ISqlExpressionFactory sql) : IMethodCallTranslator
{
    // Npgsql's own mappings under another identity; one of each, so two equal conversions stay equal, as a GroupBy key and
    // its projection must.
    private static readonly Dictionary<string, RelationalTypeMapping> Rounded = new(StringComparer.Ordinal)
    {
        [nameof(Convert.ToByte)]  = new ByteTypeMapping("smallint", DbType.Byte),
        [nameof(Convert.ToInt16)] = new ShortTypeMapping("smallint", DbType.Int16),
        [nameof(Convert.ToInt32)] = new IntTypeMapping("integer", DbType.Int32),
        [nameof(Convert.ToInt64)] = new LongTypeMapping("bigint", DbType.Int64)
    };

    public static bool Is(SqlUnaryExpression conversion) => Rounded.Values.Any(mapping => ReferenceEquals(mapping, conversion.TypeMapping));

    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
        => method.DeclaringType == typeof(Convert) && arguments is [var value] && (value.Type == typeof(float) || value.Type == typeof(double) || value.Type == typeof(decimal))
        && Rounded.TryGetValue(method.Name, out var mapping)
               ? sql.Convert(value, method.ReturnType, mapping)
               : null;
}
