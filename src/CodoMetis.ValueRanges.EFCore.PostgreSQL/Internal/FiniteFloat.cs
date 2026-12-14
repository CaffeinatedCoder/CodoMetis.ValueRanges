using System.Globalization;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// The finite guard of the float families, applied to the values EF Core binds and inlines: an element
/// operand (<c>range @&gt; @p</c>, <c>set @&gt; ARRAY[@p]</c>) and every bound and element of a range or set
/// on its way to the store. The model refuses <c>NaN</c> and the infinities at construction, but a bare
/// <see cref="double"/> operand reaches the provider without passing a factory, so without this a
/// <c>NaN</c> parameter would bind and PostgreSQL would answer for it — <c>[0,) @&gt; 'NaN'</c> is true
/// there and false in memory (#153). Passed as the definitions' <c>normalizeValue</c>, the same check the
/// core types make in <c>NormalizeElement</c>.
/// </summary>
internal static class FiniteFloat
{
    /// <summary>
    /// The opening of the refusal for an operand of <paramref name="type"/>, up to the value: the same words whether
    /// the value is refused here, when it is bound, or by the SQL that tests a computed operand
    /// (<see cref="Query.FiniteFloatSql"/>).
    /// </summary>
    internal static string OperandsAre(Type type)
        => type == typeof(float)
               ? "float4range, float4multirange and real[] operands are finite numbers only; got "
               : "float8range, float8multirange and double precision[] operands are finite numbers only; got ";

    internal static double Require(double value)
        => double.IsFinite(value)
               ? value
               : throw new ArgumentException(
                     $"{OperandsAre(typeof(double))}{value.ToString(CultureInfo.InvariantCulture)}. "
                   + "Float64Range and Float64Set hold no NaN or infinity, so no query over them can be answered for one.",
                     nameof(value));

    internal static float Require(float value)
        => float.IsFinite(value)
               ? value
               : throw new ArgumentException(
                     $"{OperandsAre(typeof(float))}{value.ToString(CultureInfo.InvariantCulture)}. "
                   + "Float32Range and Float32Set hold no NaN or infinity, so no query over them can be answered for one.",
                     nameof(value));

    /// <summary>
    /// The guard of a value a float range's <c>Length</c> is compared with (#693): an infinity is a length memory
    /// answers, where the difference overflows, but <c>NaN</c> is none, and PostgreSQL sorts it above every number
    /// where .NET's operators answer <see langword="false"/>, so <c>Length &lt; NaN</c> would hold on the server
    /// for every row.
    /// </summary>
    internal static T RequireNumber<T>(T value) where T : System.Numerics.IFloatingPointIeee754<T>
        => RequireNumber(value, typeof(T) == typeof(float) ? "Float32Range" : "Float64Range");

    /// <summary>
    /// <see cref="RequireNumber{T}(T)"/> for a value of one float type compared with the length of the other range type,
    /// through a widening conversion (#734): the message names the range whose length it is.
    /// </summary>
    internal static T RequireNumber<T>(T value, string rangeType) where T : System.Numerics.IFloatingPointIeee754<T>
        => !T.IsNaN(value)
               ? value
               : throw new ArgumentException(
                     $"A {rangeType}.Length is compared with a number or an infinity only; got NaN. "
                   + "PostgreSQL sorts NaN above every number, where .NET answers false for every comparison with it.",
                     nameof(value));
}
