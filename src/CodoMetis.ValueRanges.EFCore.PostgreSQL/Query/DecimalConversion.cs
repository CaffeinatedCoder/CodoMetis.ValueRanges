using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// PgNewArrayExpression, PgArrayIndexExpression and PgFunctionExpression are Npgsql-internal (EF1001): the nodes Npgsql builds for
// an array, an element of an array column and an aggregate.
#pragma warning disable EF1001

/// <summary>
/// Converts a <c>double</c> or <c>float</c> to <c>decimal</c> as the running .NET does, in the whole of a statement that asks a
/// decimal or float range or set (#1074).
/// </summary>
/// <remarks>
/// <para>
/// .NET 11 converts the exact binary value, <c>(decimal)0.1</c> is <c>0.1000000000000000055511151231</c>, .NET 10 keeps 15 digits of
/// a <c>double</c> and seven of a <c>float</c>, and PostgreSQL 15 of a <c>double precision</c> and six of a <c>real</c>. This package
/// runs on both, so the runtime decides and not the package. So <c>r.Prices.Contains((decimal)r.Weight)</c> missed a range that
/// starts at the value memory computes.
/// </para>
/// <para>
/// <b>On .NET 10 a <c>double</c> keeps PostgreSQL's cast</b>, and only a <c>float</c> is converted here. .NET 10 scales a <c>double</c>
/// before it rounds, so the last of the 15 digits is another one for about 3% of the values that have 16 or more; its own steps
/// written in SQL take 5,400 characters for each cast, and an index on the cast would no longer be used.
/// </para>
/// <para>
/// <b>One rule: a value is converted, and what computes with it is left alone.</b> Where the cast gave the right value,
/// <see cref="DecimalSql.AsDotNet"/> gives the same number at the same scale, so every operator over it answers as it did. Converted are:
/// </para>
/// <list type="bullet">
/// <item><c>(decimal)r.Weight</c>, wherever the statement holds it;</item>
/// <item>a column that keeps a <c>decimal</c> as <c>double precision</c> or <c>real</c> (<c>HasConversion&lt;double&gt;()</c>), where it
/// reaches a range, a set's array, or a <c>numeric</c> it is compared with or written into; also one that <c>??</c>, a condition,
/// <c>Math.Max</c> or <c>Max</c> only picks;</item>
/// <item>a <c>double</c> or <c>float</c> written into a column that keeps it as <c>numeric</c>.</item>
/// </list>
/// <para>
/// <b>What is computed from such a column stays as it was</b>: <c>r.Amount + 0.5m</c> is a sum in <c>double precision</c>, which
/// PostgreSQL's cast rounds to 15 digits where it meets a range. <c>Math.Round(r.Amount)</c> is <c>round(double precision)</c>, half to
/// even as in .NET, and <c>round(numeric)</c> is not. So does a value PostgreSQL may compute anew each time it is written, such as
/// <c>random()</c> or a function of the consumer's own, and what a derived table or a window function computed.
/// </para>
/// <para>
/// Four operations over a cast can't be left as they are, because they answer another way over all digits than over 15 or six: a
/// sum or product has more digits than a <c>decimal</c> holds, which Npgsql refuses to read; a quotient keeps too few;
/// <c>Math.Round</c> and <c>Convert.ToInt32</c> round half to even, and a cast to an integer truncates, where PostgreSQL rounds
/// away from zero, which six digits of <c>123456.5f</c> hid.
/// </para>
/// </remarks>
internal static class DecimalConversion
{
    /// <summary>Set by the test that compares each statement with the one this step was not run on (<c>ConditionOrderSqlTests</c>).</summary>
    internal static readonly AsyncLocal<bool> IsOff = new();

    public static Expression Rewrite(Expression statement, IRelationalTypeMappingSource mappings)
    {
        if (IsOff.Value) return statement;

        var question = new Question();
        question.Visit(statement);
        if (!question.Asked) return statement;

        var rewriter  = new AsDotNet(mappings, FiniteFloatSql.TablesOf(statement));
        if (!ConditionOrder.IsFree(statement, rewriter.Visit)) return statement;

        var rewritten = rewriter.Visit(statement);
        return rewriter.Parameters.Count == 0 ? rewritten : new Retyper(rewriter.Parameters, rewriter.Sql.Numeric).Visit(rewritten);
    }

    /// <summary>
    /// Whether the statement computes with a range, range set or set of <c>decimal</c>, <c>double</c> or <c>float</c>. A column of
    /// one that is only selected, sorted by, copied or tested for NULL asks nothing.
    /// </summary>
    private sealed class Question : ExpressionVisitor
    {
        private bool _within;

        public bool Asked { get; private set; }

        protected override Expression VisitExtension(Expression node)
        {
            if (Asked) return node;

            var outer = _within;
            if (node is SqlExpression value)
            {
                var leaf = value is ColumnExpression or JsonScalarExpression or SqlConstantExpression or SqlParameterExpression;
                Asked    = (_within || !leaf) && IsOurs(value.Type);
                _within  = value is not (ScalarSubqueryExpression or SqlUnaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual });
            }
            else _within = false;

            base.VisitExtension(node);
            _within = outer;
            return node;
        }

        private static bool IsOurs(Type type)
            => RangeTypeRegistry.TryGetByClrType(type, out var range, out _) && IsNumber(range.ElementStoreType)
            || SetTypeRegistry.TryGetByClrType(type, out var set) && IsNumber(set.ElementStoreType);

        private static bool IsNumber(string elementStoreType) => elementStoreType is "numeric" or "double precision" or "real";
    }

    private sealed class AsDotNet(IRelationalTypeMappingSource mappings, Dictionary<string, List<TableExpressionBase>> tables) : ExpressionVisitor
    {
        // Named float8 and float4, so the SQL generator writes the cast (see FiniteFloatSql.Tested).
        private readonly RelationalTypeMapping _float8 = mappings.FindMapping(typeof(double), "float8")!;
        private readonly RelationalTypeMapping _float4 = mappings.FindMapping(typeof(float), "float4")!;

        private readonly Dictionary<Expression, bool>         _computed = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<(string Table, string Name)> _followed = [];

        /// <summary>The column the setter being visited writes.</summary>
        private ColumnExpression? _target;

        public DecimalSql Sql { get; } = new(mappings);

        /// <summary>
        /// The parameters bound as <c>double precision</c> beside a converted value they are picked with, <c>r.Maybe ?? p</c>, by
        /// name: a command binds a name once, so each place it stands in is retyped (<see cref="Retyper"/>). Compared or computed
        /// with a <c>double precision</c> it is the same number as before.
        /// </summary>
        public HashSet<string> Parameters { get; } = new(StringComparer.Ordinal);

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                case UpdateExpression update:
                    return update.Update((SelectExpression)Visit(update.SelectExpression), [.. update.ColumnValueSetters.Select(setter => setter with { Value = Written(setter.Column, setter.Value) })]);

                case SqlUnaryExpression { OperatorType: ExpressionType.Convert } conversion:
                    return Cast(conversion);

                // A decimal kept as double precision written into a decimal of a JSON document: to_jsonb would print the double.
                case SqlFunctionExpression { Arguments: { Count: > 2 } parts } part
                    when _target is not null && JsonDocumentCopy.Into(part) is not null
                      && JsonDocumentCopy.WrittenTo(_target, part) is { } property && Held(property.FindTypeMapping() as RelationalTypeMapping) is StoreKind.Numeric:
                    return part.Update(part.Instance, [.. parts.Select((argument, index) => index == 2 ? AsJson(argument) : (SqlExpression)Visit(argument))]);

                // (decimal)Own(r.Weight) == (decimal)r.Weight: one side keeps PostgreSQL's cast, so the other does, or two equal
                // values would differ.
                case SqlBinaryExpression { OperatorType: not (ExpressionType.AndAlso or ExpressionType.OrElse) } mixed when Unconverted.Is(mixed.Left) || Unconverted.Is(mixed.Right):
                case PgBinaryExpression operation when Unconverted.Is(operation.Left) || Unconverted.Is(operation.Right):
                case InExpression { Values: { } listed } list when listed.Prepend(list.Item).Any(Unconverted.Is):
                    return node;

                case SqlBinaryExpression comparison when IsComparison(comparison.OperatorType):
                    return Compared(comparison) ?? base.VisitExtension(node);

                case InExpression { Values: { } values } membership when Meet([membership.Item, .. values]):
                    return membership.Update(AsNumeric(membership.Item), [.. values.Select(AsNumeric)]);

                case InExpression { Subquery: { Projection: [var only] } subquery } membership when Meet([membership.Item, only.Expression]) && CanProject(subquery):
                    return membership.Update(AsNumeric(membership.Item), Projecting(subquery, AsNumeric(only.Expression)));

                // The array an element is compared as, ARRAY[r."Amount"]::numeric[]: PostgreSQL would convert it in the cast.
                case PgNewArrayExpression array when array.TypeMapping?.StoreType is "numeric[]" && array.Expressions.Any(element => Converts(element)):
                    return array.Update([.. array.Expressions.Select(element => Converts(element) ? AsNumeric(element) : (SqlExpression)Visit(element))]);

                // An element beside a set, which array_remove takes, and which the guard puts into an array of its own.
                case SqlFunctionExpression { Arguments: { } arguments } function when arguments.Any(IsDecimalSet) && arguments.Any(argument => Converts(argument)):
                    return function.Update((SqlExpression?)Visit(function.Instance), [.. arguments.Select(argument => Converts(argument) ? AsNumeric(argument) : (SqlExpression)Visit(argument))]);

                // Math.Min(r.Amount, (decimal)r.Weight) picked in double precision takes the double itself, as .NET 11 converts it.
                case SqlFunctionExpression { Arguments: { } picked } pick when DecimalSql.IsExact && IsPick(pick) && IsKept(pick) && picked.Any(IsCast) && picked.All(one => IsCast(one) || Of(one) is StoreKind.Double):
                    return pick.Update(pick.Instance, [.. picked.Select(one => IsCast(one) ? DecimalSql.Cast((SqlExpression)Visit(((SqlUnaryExpression)one).Operand), one.Type, _float8) : (SqlExpression)Visit(one))]);

                // Computed in double precision from a column kept so: as it was, a cast in it included.
                case SqlExpression kept and not CaseExpression when IsKept(kept) && IsComputed(kept):
                    return node;

                case SqlExpression value when IsDecimal(value.Type) && IsConverted(value) && Repeatable.Is(value):
                    return Computed(value) is { } computed ? computed : base.VisitExtension(node);

                default:
                    return base.VisitExtension(node);
            }
        }

        private Expression Cast(SqlUnaryExpression conversion)
        {
            var (of, to) = (conversion.Operand, Underlying(conversion.Type));

            if (Held(conversion.TypeMapping) is StoreKind.Numeric)
            {
                // (decimal)r.Weight.
                if (to == typeof(decimal) && IsFloatingPoint(of.Type)) return Converted(of, conversion.Type, conversion);

                // A decimal kept as double precision cast to the numeric a range takes.
                if (to == typeof(decimal) && IsKept(of)) return Converts(of) ? Picked(of) : conversion;

                // (double)((decimal)r.Weight / 3m) written into a column that keeps the double as numeric, or compared with one:
                // EF Core sees numeric on both sides and writes no cast, so the column would get the decimal's digits.
                if (IsFloatingPoint(to) && IsDecimal(of.Type) && IsConverted(of))
                {
                    var number = Converts(of) ? Picked(of) : (SqlExpression)Visit(of);
                    if (DecimalSql.IsExact) return Sql.AsDotNet(DecimalSql.Cast(number, to, to == typeof(float) ? _float4 : _float8), to == typeof(float), conversion.Type, Sql.Numeric) ?? conversion;

                    // .NET 10 keeps the decimal's digits, as 10.8.0 did: read back, they give the double .NET computes from them. Twenty at
                    // most where it is large, for with the 17 fraction digits of EF Core's numeric(38,17) Npgsql can't read more.
                    return Sql.Movable(number) is { } moved
                               ? Sql.Named(moved, _ => DecimalSql.Fragment("CASE WHEN abs(vd.x) < 1e11 THEN vd.x ELSE round(vd.x, greatest(20 - length(trunc(abs(vd.x))::text), 0)) END", conversion.Type, Sql.Numeric))
                               : conversion.Update(number);
                }
            }

            // (double)(r.Small ?? r.Stored): PostgreSQL picks between a real and a numeric in real, so the stored one loses digits.
            if (IsFloatingPoint(to) && Held(conversion.TypeMapping) is StoreKind.Double && Converts(of) && HoldsNumeric.Is(of))
                return conversion.Update(Picked(of));

            // PostgreSQL rounds away from zero, .NET truncates, and Convert.ToInt32, a node of its own, rounds half to even.
            if (IsInteger(to) && IsDecimal(of.Type) && !IsKept(of) && IsConverted(of) && of is not SqlFunctionExpression { Name: "trunc" or "floor" or "ceiling" })
            {
                var whole = (SqlExpression)Visit(of);
                return conversion.Update(conversion is RoundedConversionExpression ? Sql.HalfEven(whole, null) ?? whole : DecimalSql.Function("trunc", of.Type, Sql.Numeric, whole));
            }

            return base.VisitExtension(conversion);
        }

        /// <summary>
        /// What is computed from a converted value: rounded and divided as <c>decimal</c> does it. <see langword="null"/> for
        /// everything else, which PostgreSQL computes in <c>numeric</c> as .NET does in <c>decimal</c>.
        /// </summary>
        private SqlExpression? Computed(SqlExpression value)
        {
            switch (value)
            {
                case SqlBinaryExpression { OperatorType: ExpressionType.Add or ExpressionType.Subtract or ExpressionType.Multiply } binary:
                    return Sql.Fitted(binary.Update((SqlExpression)Visit(binary.Left), (SqlExpression)Visit(binary.Right))) ?? value;

                case SqlBinaryExpression { OperatorType: ExpressionType.Divide } quotient:
                    return Sql.Divided((SqlBinaryExpression)quotient.Update((SqlExpression)Visit(quotient.Left), (SqlExpression)Visit(quotient.Right))) ?? value;

                case SqlBinaryExpression { OperatorType: ExpressionType.Modulo } remainder:
                    return Sql.Remainder((SqlBinaryExpression)remainder.Update((SqlExpression)Visit(remainder.Left), (SqlExpression)Visit(remainder.Right))) ?? value;

                // Of two equal decimals Math.Min returns the second, which can have another scale, and LEAST the first.
                case SqlFunctionExpression { IsBuiltIn: true, Arguments: { Count: 2 } arguments } least when least.Name.Equals("least", StringComparison.OrdinalIgnoreCase):
                    return least.Update(least.Instance, [(SqlExpression)Visit(arguments[1]), (SqlExpression)Visit(arguments[0])]);

                case SqlFunctionExpression { Name: "avg", IsBuiltIn: true, Arguments: [var averaged and not DistinctExpression] } average when average is not PgFunctionExpression { AggregatePredicate: not null } and not PgFunctionExpression { IsAggregateDistinct: true }:
                    return Sql.Average((SqlExpression)Visit(averaged), average.Type) ?? value;

                case SqlFunctionExpression { Name: "sum" or "avg", IsBuiltIn: true }:
                    return Sql.Fitted((SqlExpression)base.VisitExtension(value)) ?? value;

                case SqlFunctionExpression { Name: "round", IsBuiltIn: true, Arguments: { Count: 1 or 2 } arguments } when IsConverted(arguments[0]):
                    return Sql.HalfEven((SqlExpression)Visit(arguments[0]), arguments.Count == 2 ? (SqlExpression)Visit(arguments[1]) : null) ?? value;

                default:
                    return null;
            }
        }
        /// <summary>What <c>to_jsonb</c> writes into a <c>decimal</c> of a document; a value that can be NULL is <c>COALESCE(to_jsonb(x), 'null')</c>.</summary>
        private SqlExpression AsJson(SqlExpression value)
            => value switch
               {
                   SqlFunctionExpression { Name: "to_jsonb", Arguments: [var written] } json when Converts(written) => json.Update(json.Instance, [Picked(written)]),
                   SqlFunctionExpression { Name: "COALESCE", Arguments: [var written, var otherwise] } nullable                        => nullable.Update(nullable.Instance, [AsJson(written), otherwise]),
                   _                                                                                                                   => (SqlExpression)Visit(value)
               };
        /// <summary><c>(decimal)r.Weight</c>, over a value that can be written once more.</summary>
        private static bool IsCast(SqlExpression value)
            => value is SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast && IsDecimal(cast.Type) && Held(cast.TypeMapping) is StoreKind.Numeric && IsFloatingPoint(cast.Operand.Type);

        private SqlExpression Written(ColumnExpression column, SqlExpression value)
        {
            _target = column;
            var written = value is SqlConstantExpression or SqlParameterExpression || Held(column.TypeMapping) is not StoreKind.Numeric ? (SqlExpression)Visit(value)
                        : Converts(value)                                                                        ? Picked(value)
                        : DecimalSql.IsExact && IsFloatingPoint(value.Type) && IsBinary(value)                                                         ? Converted(value, value.Type, null)
                                                                                                                                 : (SqlExpression)Visit(value);
            _target = null;
            return written;
        }

        /// <summary>
        /// A comparison of a value kept as <c>double precision</c> with a <c>numeric</c>, which PostgreSQL compares in <c>double
        /// precision</c>: as <c>numeric</c>, behind the comparison as it was. That one is cheap, so it runs first, as it did, and still
        /// uses the column's index. <see langword="null"/> where nothing is converted.
        /// </summary>
        /// <remarks>
        /// The first comparison is widened to <c>&gt;=</c> and <c>&lt;=</c>, so a row it answered rightly is never lost: where memory
        /// and 10.8.0 agree, both conditions say so. A value that is converted itself, <c>(decimal)r.Weight == r.Price</c>, has no such
        /// first comparison: 10.8.0's rounded the value to 15 digits and misses the rows this step is for. Nor has <c>&lt;&gt;</c>, which no
        /// index answers: what differs in <c>double precision</c> differs in <c>numeric</c>. And none on .NET 10: seven
        /// digits of a <c>real</c> are another number than the <c>real</c>, so 0.1 is not 0.1f, and the first comparison would drop it.
        /// </remarks>
        private SqlExpression? Compared(SqlBinaryExpression comparison)
        {
            var (left, right) = (comparison.Left, comparison.Right);
            if (!Meet([left, right])) return null;

            var exact = comparison.Update(AsNumeric(left), AsNumeric(right));
            var other = IsKept(left) ? right : left;
            if (!DecimalSql.IsExact || comparison.OperatorType is ExpressionType.NotEqual || !(IsKept(left) || IsKept(right)) || !IsDecimal(other.Type) || IsConverted(other)) return exact;

            var weak = comparison.OperatorType switch
            {
                ExpressionType.LessThan    => ExpressionType.LessThanOrEqual,
                ExpressionType.GreaterThan => ExpressionType.GreaterThanOrEqual,
                var same                   => same
            };
            return new SqlBinaryExpression(
                ExpressionType.AndAlso,
                new SqlBinaryExpression(weak, left, right, comparison.Type, comparison.TypeMapping), exact, comparison.Type, comparison.TypeMapping);
        }

        /// <summary>
        /// Whether values that meet are held as different types and all of them can be brought to <c>numeric</c>. A constant or a
        /// parameter takes the other's type, so a column compared with one stays as it is.
        /// </summary>
        private bool Meet(IReadOnlyList<SqlExpression> values)
        {
            if (!values.Any(value => IsDecimal(value.Type))) return false;
            var held = values.Where(value => value is not (SqlConstantExpression or SqlParameterExpression)).ToList();
            return (held.Any(Converts) && held.Any(value => IsDecimal(value.Type) && !IsKept(value))
                 // A float kept as numeric beside a decimal: EF Core dropped its conversion.
                 || DecimalSql.IsExact && held.Any(value => IsFloatingPoint(value.Type)) && held.Any(value => IsDecimal(value.Type)))
                // PostgreSQL rounds a numeric half away from zero, so it is not the number memory compares: as before.
                && !held.Any(value => !IsConverted(value) && RoundsAway.Is(value))
                && values.All(value => IsFloatingPoint(value.Type) ? value is SqlConstantExpression || Repeatable.Is(value) : !IsKept(value) || IsPicked(value));
        }

        /// <summary>
        /// Whether a <c>decimal</c> kept as <c>double precision</c> or <c>real</c> can be converted and is another value then: on .NET 10
        /// only where a <c>real</c> is part of it.
        /// </summary>
        private bool Converts(SqlExpression value) => IsKept(value) && IsPicked(value) && (DecimalSql.IsExact || HoldsReal.Is(value));

        private SqlExpression AsNumeric(SqlExpression value)
            => IsFloatingPoint(value.Type) ? Converted(value, value.Type, null)
             : IsKept(value)               ? Picked(value)
                                           : (SqlExpression)Visit(value);

        /// <summary>
        /// Whether a <c>decimal</c> kept as <c>double precision</c> is a stored one, or picked from stored ones, so each of them can be
        /// converted. What is computed from one is not.
        /// </summary>
        private bool IsPicked(SqlExpression value)
            => value switch
               {
                   _ when !IsKept(value)                                                            => true,
                   SqlConstantExpression or JsonScalarExpression or PgArrayIndexExpression          => true,
                   SqlParameterExpression                                                           => Held(value.TypeMapping) is StoreKind.Double,
                   ColumnExpression column                                                          => IsStored(column, []),
                   SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var operand } => IsFloatingPoint(operand.Type) ? Repeatable.Is(operand) : !IsDecimal(operand.Type) || IsPicked(operand),
                   ScalarSubqueryExpression { Subquery: { Projection: [var only] } subquery }       => CanProject(subquery) && IsPicked(only.Expression),
                   CaseExpression choice                                                            => choice.WhenClauses.All(clause => IsPicked(clause.Result)) && (choice.ElseResult is null || IsPicked(choice.ElseResult)),
                   SqlFunctionExpression { Arguments: { } arguments } function when IsPick(function) => arguments.All(argument => IsDecimal(argument.Type) ? IsPicked(argument) : IsFloatingPoint(argument.Type) && Repeatable.Is(argument)),
                   _                                                                                => false
               };

        /// <summary>A <c>decimal</c> <see cref="IsPicked"/> accepts, as the <c>numeric</c> memory loads.</summary>
        private SqlExpression Picked(SqlExpression value)
        {
            if (!IsKept(value)) return AsNumeric(value);

            switch (value)
            {
                case SqlConstantExpression constant:
                    return new SqlConstantExpression(constant.Value, constant.Type, Sql.Numeric);

                case SqlParameterExpression parameter:
                    Parameters.Add(parameter.Name);
                    return parameter;

                // (decimal)r.Weight beside a column kept as double precision, whose type EF Core gives it, so it writes no cast.
                case SqlUnaryExpression { OperatorType: ExpressionType.Convert } conversion:
                    return IsFloatingPoint(conversion.Operand.Type) ? Converted(conversion.Operand, conversion.Type, null)
                         : IsDecimal(conversion.Operand.Type)       ? Picked(conversion.Operand)
                                                                    : DecimalSql.Cast((SqlExpression)Visit(conversion.Operand), conversion.Type, Sql.Numeric);

                case ScalarSubqueryExpression { Subquery: { Projection: [var only] } subquery }:
                    return new ScalarSubqueryExpression(Projecting(subquery, Picked(only.Expression)));

                case CaseExpression choice:
                    return new CaseExpression(
                        (SqlExpression?)Visit(choice.Operand),
                        [.. choice.WhenClauses.Select(clause => new CaseWhenClause((SqlExpression)Visit(clause.Test), Picked(clause.Result)))],
                        choice.ElseResult is null ? null : Picked(choice.ElseResult));

                case SqlFunctionExpression { Arguments: { } arguments } function:
                    // Of two equal decimals Math.Min returns the second, which can have another scale, and LEAST the first.
                    var picked = arguments.Select(AsNumeric).ToList();
                    if (function.Name.Equals("least", StringComparison.OrdinalIgnoreCase)) picked.Reverse();
                    return function.Update(function.Instance, picked).ApplyTypeMapping(Sql.Numeric);

                case ColumnExpression or JsonScalarExpression or PgArrayIndexExpression:
                    return !DecimalSql.IsExact && Of(value) is not StoreKind.Real ? DecimalSql.Cast(value, value.Type, Sql.Numeric) : Sql.AsDotNet(value, Of(value) is StoreKind.Real, value.Type, Sql.Numeric)!;

                default:
                    throw new InvalidOperationException($"'{value.GetType().Name}' is not a decimal the database stores. This is a bug in CodoMetis.ValueRanges: please report it with the query.");
            }
        }

        /// <summary>
        /// A <c>double</c> or <c>float</c> converted as .NET converts it, or <paramref name="conversion"/>, PostgreSQL's cast, where it
        /// can't be written more than once. Always <c>numeric</c> without a scale: beside a <c>numeric(10,2)</c> column EF Core gives the cast
        /// the column's type, which would round it to two digits.
        /// </summary>
        private SqlExpression Converted(SqlExpression value, Type type, SqlUnaryExpression? conversion)
        {
            var cast = conversion ?? DecimalSql.Cast(value, type, Sql.Numeric);
            switch (value)
            {
                case SqlConstantExpression { Value: null }:
                    return cast;

                case SqlConstantExpression { Value: double or float } constant:
                    try { return new SqlConstantExpression(constant.Value is double wide ? (decimal)wide : (decimal)(float)constant.Value, type, Sql.Numeric); }
                    // It has no decimal: as before.
                    catch (OverflowException) { return cast; }

                // Once inside the subquery, not around it.
                case ScalarSubqueryExpression { Subquery: { Projection: [var only] } subquery } when CanProject(subquery) && Repeatable.Is(only.Expression):
                    return new ScalarSubqueryExpression(Projecting(subquery, Converted(only.Expression, type, null)));
            }

            // .NET 10 converts a double as PostgreSQL does, and a float kept as numeric has its seven digits already.
            if (!Repeatable.Is(value) || !IsChanged(value)) return cast;

            // PostgreSQL computes r."Small" + 0.1 in double precision, where .NET computes it in single, also where it is widened
            // first. Beside a float question FloatArithmetic has done so, except inside the question's own operand.
            var single = IsSingle(value);
            var alone  = FloatArithmetic.Alone(value, mappings);
            var held   = Of(alone);
            var visited = (SqlExpression)Visit(alone);

            // Kept as numeric or as text, or a conversion to float EF Core saw no need to write, (float)(r.Maybe ?? r.Price).
            if (held is not StoreKind.Real && (single || held is not StoreKind.Double)) visited = DecimalSql.Cast(visited, value.Type, single ? _float4 : _float8);
            return Sql.AsDotNet(visited, single || held is StoreKind.Real, type, Sql.Numeric) ?? cast;
        }

        /// <summary>Whether the running .NET converts a <c>double</c> or <c>float</c> to another <c>decimal</c> than PostgreSQL.</summary>
        public static bool IsChanged(SqlExpression value) => DecimalSql.IsExact || IsSingle(value) && Of(value) is StoreKind.Real or StoreKind.Double;

        /// <summary>
        /// Whether .NET computes a value as a <c>float</c>. EF Core gives <c>r.MaybeDouble ?? r.Single</c> the type of its right side, but it
        /// is a <c>double</c>. <c>Expression.Coalesce</c> builds it so, where the C# compiler converts that side first.
        /// </summary>
        public static bool IsSingle(SqlExpression value) => Underlying(value.Type) == typeof(float) && !HoldsWider(value);

        /// <summary>Whether .NET computes a value as a <c>double</c> that EF Core calls a <c>float</c>, see <see cref="IsSingle"/>.</summary>
        public static bool IsWider(SqlExpression value) => Underlying(value.Type) == typeof(float) && HoldsWider(value);

        /// <summary>Whether a <c>double</c> is among what a value EF Core calls a <c>float</c> is computed or picked from.</summary>
        private static bool HoldsWider(SqlExpression value)
        {
            return value switch
            {
                SqlBinaryExpression binary                                                  => Is(binary.Left) || Is(binary.Right),
                SqlUnaryExpression { OperatorType: ExpressionType.Negate } negated          => Is(negated.Operand),
                DistinctExpression distinct                                                 => Is(distinct.Operand),
                CaseExpression choice                                                       => choice.WhenClauses.Any(clause => Is(clause.Result)) || choice.ElseResult is { } otherwise && Is(otherwise),
                ScalarSubqueryExpression { Subquery.Projection: [var only] }                => Is(only.Expression),
                SqlFunctionExpression { IsBuiltIn: true, Arguments: { } arguments, Name: var name } when OfItsArguments.Contains(name) => arguments.Any(Is),
                // A derived table's column: of the pick's type, with the mapping of its left side.
                _                                                                           => value.TypeMapping?.ClrType == typeof(double)
            };

            static bool Is(SqlExpression value) => Underlying(value.Type) == typeof(double) || IsWider(value);
        }

        /// <summary>Whether a <c>double</c> or <c>float</c> cast to <c>decimal</c> is among what a value is computed from.</summary>
        private bool IsConverted(Expression value)
        {
            if (_computed.TryGetValue(value, out var known)) return known;
            var finder = new ConversionFinder(this);
            finder.Visit(value);
            return _computed[value] = finder.Found;
        }

        private sealed class ConversionFinder(AsDotNet rewriter) : ExpressionVisitor
        {
            public bool Found { get; private set; }

            protected override Expression VisitExtension(Expression node)
            {
                if (Found) return node;
                switch (node)
                {
                    case SqlUnaryExpression { OperatorType: ExpressionType.Convert } conversion
                        when IsDecimal(conversion.Type) && Held(conversion.TypeMapping) is StoreKind.Numeric && (IsFloatingPoint(conversion.Operand.Type) && IsChanged(conversion.Operand) || rewriter.Converts(conversion.Operand)):
                        Found = true;
                        return node;

                    case ColumnExpression column when rewriter.Sources(column) is { } sources && rewriter._followed.Add((column.TableAlias, column.Name)):
                        Found = sources.Any(rewriter.IsConverted);
                        rewriter._followed.Remove((column.TableAlias, column.Name));
                        return node;

                    default:
                        return base.VisitExtension(node);
                }
            }
        }

        /// <summary>What a column of a derived table is computed from; <see langword="null"/> for a mapped table's.</summary>
        private List<SqlExpression>? Sources(ColumnExpression column)
        {
            if (!tables.TryGetValue(column.TableAlias, out var sources)) return null;
            var found = sources.SelectMany(source => RowSources.Of(source, column.Name) ?? []).ToList();
            return found.Count == 0 ? null : found;
        }

        /// <summary>
        /// Whether a column holds what a mapped table stores on every path. What a derived table computes in <c>double precision</c>
        /// is not converted as one value: memory converts each <c>decimal</c> in it.
        /// </summary>
        private bool IsStored(ColumnExpression column, HashSet<(string, string)> seen)
            => !seen.Add((column.TableAlias, column.Name)) || Sources(column) is not { } sources || sources.All(source => source switch
               {
                   ColumnExpression inner                                                                            => IsStored(inner, seen),
                   JsonScalarExpression                                                                              => true,
                   SqlFunctionExpression { Name: "max" or "min", Arguments: [ColumnExpression inner] }               => IsStored(inner, seen),
                   // (decimal)r.Weight, which EF Core wrote without a cast.
                   SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var operand }                 => IsFloatingPoint(operand.Type),
                   _                                                                                                 => false
               });

        private static bool IsKept(SqlExpression value) => IsDecimal(value.Type) && IsBinary(value);

        private static bool IsBinary(SqlExpression value) => Of(value) is StoreKind.Double or StoreKind.Real;

        /// <summary>
        /// What PostgreSQL computes <paramref name="value"/> as. The mapping does not say so where it is computed or picked, which has
        /// its first operand's, nor for a conversion between two types the mappings call by one name, which is not written.
        /// </summary>
        public static StoreKind Of(SqlExpression value)
        {
            return value switch
            {
                SqlBinaryExpression binary                                                  => Any([binary.Left, binary.Right]),
                SqlUnaryExpression { OperatorType: ExpressionType.Negate } negated          => Of(negated.Operand),
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } conversion when IsNumber(conversion.Operand.Type) && conversion.Operand.TypeMapping?.StoreType == conversion.TypeMapping?.StoreType
                                                                                            => Of(conversion.Operand),
                DistinctExpression distinct                                                 => Of(distinct.Operand),
                CaseExpression choice                                                       => Any([.. choice.WhenClauses.Select(clause => clause.Result), .. choice.ElseResult is { } otherwise ? [otherwise] : Array.Empty<SqlExpression>()]),
                ScalarSubqueryExpression { Subquery.Projection: [var only] }                => Of(only.Expression),
                // r.Maybe ?? (long)r.Id built without the compiler's conversion is a long to EF Core, and only its mapping says real.
                SqlFunctionExpression { IsBuiltIn: true, Arguments: { } arguments, Name: var name } when OfItsArguments.Contains(name) && (arguments.Any(argument => IsNumber(argument.Type)) || Held(value.TypeMapping) is not (StoreKind.Double or StoreKind.Real))
                                                                                            => Any([.. arguments.Where(argument => IsNumber(argument.Type))]),
                _                                                                           => Held(value.TypeMapping)
            };

            static StoreKind Any(IReadOnlyList<SqlExpression> values)
            {
                // A constant is written bare, 2.0, and takes the type of what stands beside it.
                var typed = values.Where(value => value is not SqlConstantExpression).ToList();
                var kinds = (typed.Count > 0 ? typed : values.Where(value => value is not SqlConstantExpression { Value: null })).Select(Of).ToList();
                return kinds.Count == 0                                    ? StoreKind.Numeric
                     : kinds.All(kind => kind == kinds[0])                 ? kinds[0]
                     : kinds.Any(kind => kind is StoreKind.Double or StoreKind.Real) ? StoreKind.Double
                                                                           : StoreKind.Other;
            }

            static bool IsNumber(Type type) => IsDecimal(type) || IsFloatingPoint(type);
        }

        /// <summary>The functions whose result has the type of their arguments.</summary>
        private static readonly HashSet<string> OfItsArguments = new(StringComparer.OrdinalIgnoreCase)
            { "coalesce", "greatest", "least", "nullif", "min", "max", "sum", "avg", "abs", "round", "trunc", "floor", "ceiling", "ceil" };

        /// <summary>Whether a <c>decimal</c> is computed or picked, and not a column, a cast or a subquery.</summary>
        private static bool IsComputed(SqlExpression value)
            => value is SqlBinaryExpression or CaseExpression or DistinctExpression or SqlUnaryExpression { OperatorType: ExpressionType.Negate }
            || value is SqlFunctionExpression { IsBuiltIn: true } function && OfItsArguments.Contains(function.Name);

        /// <summary>One of its arguments, unchanged.</summary>
        private static bool IsPick(SqlFunctionExpression function)
            => function.IsBuiltIn && function.Name.ToUpperInvariant() is "COALESCE" or "GREATEST" or "LEAST" or "MIN" or "MAX";

        private static bool CanProject(SelectExpression subquery) => !(subquery.IsDistinct && subquery.Orderings.Count > 0);

        private SelectExpression Projecting(SelectExpression subquery, SqlExpression projected)
            => subquery.Update(
                [.. subquery.Tables.Select(table => (TableExpressionBase)Visit(table))],
                (SqlExpression?)Visit(subquery.Predicate),
                [.. subquery.GroupBy.Select(key => (SqlExpression)Visit(key))],
                (SqlExpression?)Visit(subquery.Having),
                [subquery.Projection[0].Update(projected)],
                [.. subquery.Orderings.Select(ordering => (OrderingExpression)Visit(ordering))],
                (SqlExpression?)Visit(subquery.Offset),
                (SqlExpression?)Visit(subquery.Limit));
    }

    /// <summary>Whether a cast is one <see cref="DecimalSql"/> replaces: of a <c>double</c> or <c>float</c> the running .NET converts to another <c>decimal</c>.</summary>
    public static bool IsConversion(SqlUnaryExpression cast)
        => IsDecimal(cast.Type) && Held(cast.TypeMapping) is StoreKind.Numeric && IsFloatingPoint(cast.Operand.Type) && AsDotNet.IsChanged(cast.Operand) && Repeatable.Is(cast.Operand);

    /// <summary>What PostgreSQL holds a <c>decimal</c>, <c>double</c> or <c>float</c> as.</summary>
    public static StoreKind StoreKindOf(SqlExpression value) => AsDotNet.Of(value);

    /// <summary>Whether .NET computes a value as a <c>double</c> that EF Core calls a <c>float</c>: <c>r.MaybeDouble ?? r.Single</c>, built without the conversion the C# compiler writes.</summary>
    public static bool IsWider(SqlExpression value) => AsDotNet.IsWider(value);

    /// <summary>
    /// Whether an expression is the same value wherever and however often it is written: built from columns, constants and
    /// parameters by operators and functions known to be so. Any other, <c>random()</c>, a function of the consumer's own, a window
    /// function or a node nobody has listed, is not taken for one.
    /// </summary>
    private sealed class Repeatable : ExpressionVisitor
    {
        private bool _is = true;

        public static bool Is(SqlExpression value)
        {
            var repeatable = new Repeatable();
            repeatable.Visit(value);
            return repeatable._is;
        }

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                case ColumnExpression or SqlConstantExpression or SqlParameterExpression or SqlFragmentExpression { Sql: "*" }:
                    return node;

                // Written as a whole, and its rows are its own.
                case ScalarSubqueryExpression or ExistsExpression:
                    return node;

                case SqlFunctionExpression { IsBuiltIn: true, Name: var name } when Functions.Contains(name) || name.StartsWith("valueranges_", StringComparison.Ordinal):
                case SqlBinaryExpression or SqlUnaryExpression or CaseExpression or DistinctExpression or InExpression or OrderingExpression or JsonScalarExpression or PgArrayIndexExpression
                  or PgBinaryExpression or PgNewArrayExpression or PgAnyExpression or LikeExpression:
                    return base.VisitExtension(node);

                default:
                    _is = false;
                    return node;
            }
        }

        private static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase)
        {
            "sum", "avg", "min", "max", "count", "coalesce", "greatest", "least", "nullif", "abs", "round", "trunc", "floor", "ceiling", "ceil", "sign", "sqrt", "cbrt", "power", "exp", "ln", "log",
            "sin", "cos", "tan", "asin", "acos", "atan", "atan2", "sinh", "cosh", "tanh", "asinh", "acosh", "atanh", "degrees", "radians", "mod", "date_part", "extract", "length", "cardinality",
            "scale", "numrange", "lower", "upper", "isempty", "lower_inc", "upper_inc", "lower_inf", "upper_inf"
        };
    }

    /// <summary>Whether a <c>decimal</c> kept as <c>numeric</c> is among what a value is picked from.</summary>
    private sealed class HoldsNumeric : ExpressionVisitor
    {
        private bool _found;

        public static bool Is(SqlExpression value)
        {
            var finder = new HoldsNumeric();
            finder.Visit(value);
            return finder._found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            _found |= node is ColumnExpression or JsonScalarExpression && node is SqlExpression leaf && IsDecimal(leaf.Type) && Held(leaf.TypeMapping) is StoreKind.Numeric;
            return _found ? node : base.VisitExtension(node);
        }
    }

    /// <summary>
    /// Whether a value holds a <c>double</c> or <c>float</c> cast to <c>decimal</c> that keeps PostgreSQL's cast, because it may
    /// answer anew each time it is written (<see cref="Repeatable"/>).
    /// </summary>
    private sealed class Unconverted : ExpressionVisitor
    {
        private bool _found;

        public static bool Is(SqlExpression value)
        {
            var finder = new Unconverted();
            finder.Visit(value);
            return finder._found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            _found |= node is SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast && IsDecimal(cast.Type) && IsFloatingPoint(cast.Operand.Type) && !Repeatable.Is(cast.Operand);
            return _found || node is ScalarSubqueryExpression or SelectExpression ? node : base.VisitExtension(node);
        }
    }

    /// <summary>Whether a <c>decimal</c> kept as <c>real</c> is among what a value is picked from.</summary>
    private sealed class HoldsReal : ExpressionVisitor
    {
        private bool _found;

        public static bool Is(SqlExpression value)
        {
            var finder = new HoldsReal();
            finder.Visit(value);
            return finder._found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            _found |= node is ColumnExpression or JsonScalarExpression or PgArrayIndexExpression && node is SqlExpression leaf && IsDecimal(leaf.Type) && Held(leaf.TypeMapping) is StoreKind.Real
                   || node is SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast && IsDecimal(cast.Type) && AsDotNet.IsSingle(cast.Operand);
            return _found ? node : base.VisitExtension(node);
        }
    }

    /// <summary>Whether a <c>numeric</c> is computed by a rounding that is not .NET's: <c>round</c>, or a cast to an integer.</summary>
    private sealed class RoundsAway : ExpressionVisitor
    {
        private bool _found;

        public static bool Is(SqlExpression value)
        {
            var finder = new RoundsAway();
            finder.Visit(value);
            return finder._found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            _found |= node is SqlFunctionExpression { Name: "round", IsBuiltIn: true }
                   || node is SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast && IsInteger(Underlying(cast.Type)) && !IsInteger(Underlying(cast.Operand.Type));
            return _found || node is ScalarSubqueryExpression ? node : base.VisitExtension(node);
        }
    }

    /// <summary>Binds the parameters a <c>numeric</c> is computed from as <c>numeric</c>, in every place they stand.</summary>
    private sealed class Retyper(HashSet<string> names, RelationalTypeMapping numeric) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node is SqlParameterExpression parameter ? names.Contains(parameter.Name) ? parameter.ApplyTypeMapping(numeric) : parameter : base.VisitExtension(node);
    }

    private static StoreKind Held(RelationalTypeMapping? mapping)
    {
        if (mapping is null) return StoreKind.Numeric;
        var held = Underlying(mapping.Converter?.ProviderClrType ?? mapping.ClrType);
        if (held != typeof(decimal) && held != typeof(double) && held != typeof(float)) return StoreKind.Other;
        return mapping.StoreTypeNameBase.ToUpperInvariant() switch
        {
            "NUMERIC" or "DECIMAL"         => StoreKind.Numeric,
            "DOUBLE PRECISION" or "FLOAT8" => StoreKind.Double,
            "REAL" or "FLOAT4"             => StoreKind.Real,
            // A domain, or float(53): what the converter writes.
            _                              => held == typeof(decimal) ? StoreKind.Numeric : held == typeof(double) ? StoreKind.Double : StoreKind.Real
        };
    }

    private static bool IsDecimalSet(SqlExpression value) => SetTypeRegistry.TryGetByClrType(value.Type, out var set) && set.ElementStoreType == "numeric";

    private static bool IsComparison(ExpressionType type)
        => type is ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual;

    private static bool IsDecimal(Type type) => Underlying(type) == typeof(decimal);

    private static bool IsInteger(Type type) => Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.UInt64;

    private static bool IsFloatingPoint(Type type) => Underlying(type) is var t && (t == typeof(float) || t == typeof(double));

    private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;
}
