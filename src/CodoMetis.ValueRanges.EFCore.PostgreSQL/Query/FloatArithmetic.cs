using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// PgFunctionExpression is Npgsql-internal (EF1001): the aggregate that carries a FILTER and an ORDER BY of its own.
#pragma warning disable EF1001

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
/// So a <c>float</c> is a <c>real</c> everywhere in the statement, and wherever it leaves <c>float</c> it is converted as .NET
/// converts it. To <c>decimal</c>, or into a column that keeps a <c>float</c> as <c>numeric</c>, <see cref="DecimalConversion"/>
/// writes the digits the running .NET keeps (#1074). To an integer it is truncated, where PostgreSQL rounds.
/// What a function computes in <c>double precision</c>, <c>sqrt</c>, is rounded to <c>real</c>, as <c>MathF</c> rounds it.
/// <c>sum(real)</c> adds in <c>real</c>, where .NET adds in <c>double</c> and rounds once, so the values are added in
/// <c>double precision</c>. A property kept as <c>numeric</c>, <c>double precision</c> or text is a <c>real</c> once it is
/// computed with, and itself where it is only passed on or compared with a constant, so its index is used.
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

    /// <summary>One <c>float</c> or <c>double</c> with each <c>float</c> in it computed in <c>real</c>, whatever its statement asks (#1078).</summary>
    public static SqlExpression Alone(SqlExpression value, IRelationalTypeMappingSource mappings) => new InReal(mappings, isAlone: true).Real(value);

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

    private sealed class InReal(IRelationalTypeMappingSource mappings, bool isAlone = false) : ExpressionVisitor
    {
        private readonly RelationalTypeMapping _real    = mappings.FindMapping(typeof(float), "real")!;
        // Named float4, so the SQL generator writes the cast (see FiniteFloatSql.Tested).
        private readonly RelationalTypeMapping _float4  = mappings.FindMapping(typeof(float), "float4")!;
        private readonly RelationalTypeMapping _double  = mappings.FindMapping(typeof(double), "double precision")!;

        private bool _inOperand;

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                case SqlExpression value when FiniteFloatSql.IsDecided(value):
                    return Asked(value);

                // A double that EF Core calls a float. Only beside a cast to decimal: a statement with a float question keeps its SQL.
                case SqlExpression value when isAlone && DecimalConversion.IsWider(value):
                    return base.VisitExtension(node);

                // Inside an operand, a constant below a conversion to another type stays as EF Core writes it, its shortest
                // round-trip text, (decimal)(EF.Constant(k) + r.Small): real to numeric keeps six digits of it (#927).
                case SqlUnaryExpression { OperatorType: ExpressionType.Convert } when _inOperand && !IsFloatingPoint(node.Type):
                    return node;

                case SqlUnaryExpression { OperatorType: ExpressionType.Convert } conversion when !IsFloat(node):
                    return Left(conversion);

                case SqlBinaryExpression { OperatorType: var of } comparison when IsComparison(of) && (IsFloat(comparison.Left) || IsFloat(comparison.Right)):
                    return IsKeptAs(Held(comparison.Left), comparison.Left, comparison.Right)
                               ? base.VisitExtension(node)
                               : comparison.Update(Compared(comparison.Left, comparison.Right), Compared(comparison.Right, comparison.Left));

                case InExpression { Values: { } values } membership when IsFloat(membership.Item) && !IsKeptAs(Held(membership.Item), [membership.Item, .. values]):
                    return membership.Update(Real(membership.Item), [.. values.Select(Real)]);

                case InExpression { Subquery: { Projection: [var only] } subquery } membership when IsFloat(membership.Item) && Held(only.Expression) is Kind.Real:
                    return membership.Update(Real(membership.Item), (SelectExpression)Visit(subquery));

                case UpdateExpression update:
                    return update.Update(
                        (SelectExpression)Visit(update.SelectExpression),
                        [.. update.ColumnValueSetters.Select(setter => setter with { Value = IsFloat(setter.Value) ? As(setter.Column.TypeMapping, setter.Value) : (SqlExpression)Visit(setter.Value) })]);

                // A function of the consumer's own takes a bare constant as its parameter's type, which the model need not name.
                case SqlFunctionExpression { IsBuiltIn: false, Arguments: { } arguments } function when !IsFloat(node):
                    return function.Update((SqlExpression?)Visit(function.Instance), Own(arguments));

                case TableValuedFunctionExpression { IsBuiltIn: false, StoreFunction: { } mapped, Alias: { } alias } function
                    when Own([.. function.Arguments.Cast<SqlExpression>()]) is var own && !own.SequenceEqual(function.Arguments):
                    return new TableValuedFunctionExpression(alias, mapped, own);

                case TableValuedFunctionExpression { IsBuiltIn: false, StoreFunction: not null }:
                    return node;

                case SqlExpression value when IsFloat(value):
                    return As(value.TypeMapping, value);

                default:
                    return base.VisitExtension(node);
            }
        }

        /// <summary>The operand of a question, which may hold another question, in a condition, an index or a subquery.</summary>
        private SqlExpression Asked(SqlExpression operand)
        {
            var within = _inOperand;
            _inOperand = true;
            var asked = (SqlExpression)base.VisitExtension(operand);
            _inOperand = within;
            return asked;
        }

        /// <summary>
        /// A float in the type its mapping holds it in: <c>real</c>, or for a property kept as <c>numeric</c>, <c>double
        /// precision</c> or text, that. <c>real</c> reaches <c>numeric</c> through <c>double precision</c>, because the direct
        /// conversion keeps six digits and the column must give the float back.
        /// </summary>
        private SqlExpression As(RelationalTypeMapping? mapping, SqlExpression value)
        {
            var kind = Held(mapping);
            if (kind is Kind.Other || Held(value) == kind && IsKeptAs(kind, value)) return (SqlExpression)base.VisitExtension(value);

            var real = Real(value);
            return kind switch
            {
                Kind.Real    => real,
                // Without the property's precision, which rounds when the value is stored and not before.
                Kind.Numeric => Cast(Cast(real, typeof(double), _double), value.Type, mapping!.WithPrecisionAndScale(null, null).WithStoreTypeAndSize("numeric", size: null)),
                // Without the property's length: a cast to varchar(4) cuts the text short, where the assignment refuses it (#1051).
                Kind.Text    => Cast(real, value.Type, mapping!.WithStoreTypeAndSize(mapping.StoreTypeNameBase, size: null)),
                _            => Cast(real, value.Type, mapping!)
            };
        }

        /// <summary>A float computed in <c>real</c>, which is what .NET computes with; any other value as <see cref="VisitExtension"/> has it.</summary>
        /// <remarks>
        /// <see cref="VisitExtension"/> hands a float to this method, so a float must never go back to <c>Visit</c> here, only its
        /// children: the two would hand it to each other until the stack is full, which ends the process. Were one to slip
        /// through, the check here fails the query instead.
        /// </remarks>
        public SqlExpression Real(SqlExpression value)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            if (!IsFloat(value) || isAlone && DecimalConversion.IsWider(value)) return (SqlExpression)Visit(value);
            if (FiniteFloatSql.IsDecided(value)) return Asked(value);

            switch (value)
            {
                case SqlConstantExpression { Value: float } constant:
                    return Cast(Held(constant) is Kind.Real ? constant : new SqlConstantExpression(constant.Value, constant.Type, _real), constant.Type, _float4);

                case SqlConstantExpression:
                    return value;

                case SqlBinaryExpression binary:
                    return new SqlBinaryExpression(binary.OperatorType, Operand(binary.Left), Operand(binary.Right), binary.Type, _real);

                case SqlUnaryExpression { OperatorType: ExpressionType.Negate } negated:
                    return new SqlUnaryExpression(ExpressionType.Negate, Real(negated.Operand), negated.Type, _real);

                // Typed already: a value converted to decimal is computed by itself (Alone), in a statement that was rewritten too.
                case SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: SqlConstantExpression { Value: float }, TypeMapping.StoreType: "float4" }:
                    return value;

                case SqlUnaryExpression { OperatorType: ExpressionType.Convert } conversion:
                    return conversion.Operand is SqlConstantExpression { Value: float } || Held(conversion) is not Kind.Real
                               ? Cast(Real(conversion.Operand), conversion.Type, _float4)
                               : conversion.Update(Real(conversion.Operand));

                case CaseExpression choice:
                    return choice.Update(
                        (SqlExpression?)Visit(choice.Operand),
                        [.. choice.WhenClauses.Select(clause => new CaseWhenClause((SqlExpression)Visit(clause.Test), Real(clause.Result)))],
                        choice.ElseResult is null ? null : Real(choice.ElseResult));

                case SqlFunctionExpression { Arguments: { } arguments } function:
                    return function switch
                    {
                        // sum(real) adds in real; .NET adds in double and rounds once.
                        { Name: "sum" }                               => Cast(Over(function, arguments.Select(InDouble)), function.Type, _float4),
                        _ when OfItsArguments.Contains(function.Name) => Over(function, arguments.Select(Real)),
                        _ when OfARange(function)                     => Over(function, arguments.Select(argument => (SqlExpression)Visit(argument))),
                        // PostgreSQL computes these in double precision, where .NET's MathF rounds the result to a float.
                        { IsBuiltIn: true }                           => Cast(Over(function, arguments.Select(Real)), function.Type, _float4),
                        _                                             => Cast(Over(function, Own(arguments)), function.Type, _float4)
                    };

                case DistinctExpression distinct:
                    return distinct.Update(Real(distinct.Operand));

                default:
                    var other = (SqlExpression)base.VisitExtension(value);
                    return Held(value) is Kind.Real or Kind.Other ? other : Cast(other, value.Type, _float4);
            }
        }

        /// <summary>
        /// A function over <paramref name="arguments"/>, visited already, and once: a second visit would double the work at each
        /// level of a nested call. What else it holds, its FILTER and ORDER BY, is visited here.
        /// </summary>
        private SqlFunctionExpression Over(SqlFunctionExpression function, IEnumerable<SqlExpression> arguments)
        {
            if (function is PgFunctionExpression { AggregatePredicate: var filter, AggregateOrderings: { } orderings } aggregate && (filter is not null || orderings.Count > 0))
                function = aggregate.UpdateAggregateComponents(
                    (SqlExpression?)Visit(filter), [.. orderings.Select(ordering => ordering.Update((SqlExpression)Visit(ordering.Expression)))]);
            return function.Update((SqlExpression?)Visit(function.Instance), [.. arguments]).ApplyTypeMapping(Held(function) is Kind.Real ? function.TypeMapping : _real);
        }

        /// <summary>
        /// A side of a comparison. EF Core drops the conversion to <c>decimal</c> of a float kept as <c>numeric</c>, so a float can
        /// stand beside a <c>decimal</c>. Beside another converted float the two are compared as the floats they are, which is
        /// exact; beside any other <c>decimal</c> PostgreSQL compares the two in <c>double precision</c>.
        /// </summary>
        private SqlExpression Compared(SqlExpression side, SqlExpression other)
            => side is SqlConstantExpression { Value: null }                                               ? side
             // double precision holds the float exactly and real widens to it exactly, so the column keeps its index.
             : side is ColumnExpression && IsFloat(side) && IsFloat(other) && Held(side) is Kind.Double     ? side
             : IsFloat(side) && Underlying(other.Type) == typeof(decimal) && IsNumeric(side)                ? side
             : IsFloat(other) && !IsNumeric(other) && Converted(side) is { } single && !IsNumeric(single) ? Real(single)
                                                                                                           : Real(side);

        private static SqlExpression? Converted(SqlExpression value)
            => value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var single } && Underlying(value.Type) == typeof(decimal) && IsFloat(single) ? single : null;

        /// <summary>An operand of float arithmetic. EF Core drops the conversion of a <c>decimal</c> beside a float kept as one.</summary>
        private SqlExpression Operand(SqlExpression value)
            => IsFloat(value) || value is SqlConstantExpression { Value: null } ? Real(value) : Cast((SqlExpression)Visit(value), typeof(float), _float4);

        /// <summary>A conversion to a type that is not a float: the value as .NET converts it.</summary>
        private Expression Left(SqlUnaryExpression conversion)
        {
            var (of, to) = (conversion.Operand, Underlying(conversion.Type));

            // PostgreSQL rounds where C# truncates. Convert.ToInt32 rounds too, and is a node of its own.
            if (IsInteger(to) && Underlying(of.Type) is var from && (IsFloatingPoint(from) || from == typeof(decimal)) && conversion is not RoundedConversionExpression
             && of is not SqlFunctionExpression { Name: "floor" or "ceiling" or "round" or "trunc" or "date_part" })
            {
                // A float that goes through decimal is truncated as the float it is, not as the numeric it was computed in.
                var value = from == typeof(decimal) && of is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var single } inner && IsFloat(single) ? Decimal(inner, single) : Real(of);
                return conversion.Update(
                    new SqlFunctionExpression("trunc", [value], nullable: true, argumentsPropagateNullability: [true], from == typeof(decimal) ? of.Type : typeof(double), from == typeof(decimal) ? of.TypeMapping : _double));
            }

            if (!IsFloat(of)) return base.VisitExtension(conversion);

            // Converted by itself, a constant is EF Core's text of it. What numeric holds and computes alone stays exact in it,
            // where the way through double precision keeps fifteen digits.
            if (of is SqlConstantExpression && to != typeof(double) || to == typeof(decimal) && IsNumeric(of)) return conversion;
            return to == typeof(decimal) ? Decimal(conversion, of) : conversion.Update(Real(of));
        }

        /// <summary>
        /// A float as <c>numeric</c>, computed in <c>real</c> and converted by <see cref="DecimalConversion"/>, which has to see
        /// that it is a <c>real</c>: .NET 10 keeps seven digits of it, and 15 of a <c>double</c> (#1074).
        /// </summary>
        private SqlUnaryExpression Decimal(SqlUnaryExpression conversion, SqlExpression value)
            => (SqlUnaryExpression)conversion.Update(Real(value));

        private IReadOnlyList<SqlExpression> Own(IReadOnlyList<SqlExpression> arguments)
            => [.. arguments.Select(argument => argument is SqlConstantExpression { Value: float } ? argument
                                              // real passes where the parameter is real and where it is double precision; the other way round doesn't.
                                              : IsFloat(argument) && Held(argument) is Kind.Double ? Real(argument)
                                              : (SqlExpression)Visit(argument))];

        private SqlExpression InDouble(SqlExpression value)
            => value is DistinctExpression distinct ? distinct.Update(InDouble(distinct.Operand)) : Cast(Real(value), typeof(double), _double);

        private static SqlUnaryExpression Cast(SqlExpression value, Type type, RelationalTypeMapping mapping) => new(ExpressionType.Convert, value, type, mapping);
    }

    /// <summary>The functions whose result has the type of their arguments: <c>real</c> for <c>real</c>.</summary>
    private static readonly HashSet<string> OfItsArguments = new(StringComparer.OrdinalIgnoreCase) { "abs", "greatest", "least", "coalesce", "nullif", "min", "max" };

    /// <summary>Whether a function reads a bound or an operand of a range, which is of the range's element type already.</summary>
    private static bool OfARange(SqlFunctionExpression function)
        => function.Name is "lower" or "upper" || function.Name.StartsWith("valueranges_", StringComparison.Ordinal);

    private enum Kind { Real, Double, Numeric, Text, Other }

    private static Kind Held(SqlExpression value) => Held(value.TypeMapping);

    /// <summary>What a mapping keeps a <c>float</c> as, by what its converter writes and, for a <c>float</c>, its store type.</summary>
    private static Kind Held(RelationalTypeMapping? mapping)
    {
        if (mapping is null) return Kind.Real;
        var held = Underlying(mapping.Converter?.ProviderClrType ?? mapping.ClrType);
        return held == typeof(float)   ? mapping.StoreTypeNameBase.ToUpperInvariant() switch
                                         {
                                             "NUMERIC" or "DECIMAL"         => Kind.Numeric,
                                             "DOUBLE PRECISION" or "FLOAT8" => Kind.Double,
                                             _                              => Kind.Real
                                         }
             : held == typeof(double)  ? Kind.Double
             : held == typeof(decimal) ? Kind.Numeric
             : held == typeof(string)  ? Kind.Text
                                       // A property of a JSON document, and whatever else a converter writes: left as it is.
                                       : Kind.Other;
    }

    /// <summary>
    /// Whether the values are all kept as <paramref name="kind"/>, another type than <c>real</c>, and only passed on: a column
    /// kept as <c>numeric</c> compared with a constant is compared as <c>numeric</c>, by its index.
    /// </summary>
    private static bool IsKeptAs(Kind kind, params IEnumerable<SqlExpression> values)
        => kind is not Kind.Real && values.All(value => value switch
           {
               SqlConstantExpression { Value: null }                                => true,
               ColumnExpression or SqlConstantExpression or SqlParameterExpression  => Held(value) == kind,
               DistinctExpression { Operand: var distinct }                         => IsKeptAs(kind, distinct),
               CaseExpression choice                                                => IsKeptAs(kind, [.. choice.WhenClauses.Select(clause => clause.Result), .. choice.ElseResult is { } otherwise ? [otherwise] : Array.Empty<SqlExpression>()]),
               SqlFunctionExpression { Name: var name, Arguments: { } arguments } when OfItsArguments.Contains(name) => IsKeptAs(kind, arguments),
               _                                                                    => false
           });

    /// <summary>Whether a float is computed from values kept as <c>numeric</c> and constants beside them, and nothing else.</summary>
    private static bool IsNumeric(SqlExpression value)
        => value switch
        {
            SqlBinaryExpression binary                                         => IsNumeric(binary.Left) && IsNumeric(binary.Right),
            SqlUnaryExpression { OperatorType: ExpressionType.Negate } negated => IsNumeric(negated.Operand),
            _                                                                  => IsKeptAs(Kind.Numeric, value)
        };

    private static bool IsComparison(ExpressionType type)
        => type is ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual;

    private static bool IsFloat(Expression? value) => value is not null && Underlying(value.Type) == typeof(float);

    private static bool IsFloatingPoint(Type type) => Underlying(type) is var t && (t == typeof(float) || t == typeof(double));

    private static bool IsInteger(Type type) => Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.UInt64;

    private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;
}
