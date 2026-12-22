using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// PgNewArrayExpression, PgFunctionExpression and PgArrayIndexExpression are Npgsql-internal (EF1001): the nodes Npgsql
// builds for an array, an aggregate and an element of an array column.
#pragma warning disable EF1001

/// <summary>
/// Converts a <c>double</c> or <c>float</c> to <c>decimal</c> as .NET does, in the whole of a statement that asks a decimal or
/// float range or set (#1078).
/// </summary>
/// <remarks>
/// <para>
/// .NET 11 converts the exact binary value, <c>(decimal)0.1</c> is <c>0.1000000000000000055511151231</c>, where PostgreSQL keeps 15
/// digits of a <c>double precision</c> and six of a <c>real</c>. So <c>r.Prices.Contains((decimal)r.Weight)</c> missed a range that
/// starts at the value memory computes. <see cref="DecimalSql.Exact"/> is written instead of the cast, wherever a statement holds
/// one, and wherever PostgreSQL converts without one:
/// </para>
/// <list type="bullet">
/// <item>a <c>decimal</c> kept as <c>double precision</c> or <c>real</c> (<c>HasConversion&lt;double&gt;()</c>) that reaches a range, a
/// set's array, a <c>decimal</c> kept as <c>numeric</c>, or a column of one;</item>
/// <item>a <c>double</c> or <c>float</c> written into a column that keeps it as <c>numeric</c>.</item>
/// </list>
/// <para>
/// <b>Such a <c>decimal</c> is converted before anything is computed with it</b>, constants and parameters included:
/// <c>r.Amount + 0.5m</c> over 0.1 is <c>0.6000000000000000055511151231</c> in memory, and its sum in <c>double precision</c>,
/// converted afterwards, is below 0.6. What is computed from a converted value is rounded to the digits a <c>decimal</c> holds
/// (<see cref="DecimalSql.Fitted"/>), which <c>numeric</c> does not do and Npgsql refuses to read.
/// </para>
/// <para>
/// A column kept as <c>double precision</c> stays as it is where nothing asks for a <c>numeric</c>: selected, grouped, compared with a
/// constant, a parameter or another such column, where its index is used. So does what a derived table computed from one, and the
/// range and the step of a <c>Split</c>: their SQL is the cast of 11.0.0. A statement that asks no such range or set is EF Core's alone.
/// </para>
/// </remarks>
internal static class DecimalConversion
{
    public static Expression Rewrite(Expression statement, IRelationalTypeMappingSource mappings)
    {
        var question = new Question();
        question.Visit(statement);
        if (!question.Asked) return statement;

        var rewriter  = new AsDotNet(mappings, RowSources.ByAlias(statement));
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

    /// <summary>What PostgreSQL holds a value as, whatever its CLR type.</summary>
    private enum Kind { Numeric, Double, Real, Other }

    private sealed class AsDotNet(IRelationalTypeMappingSource mappings, Dictionary<string, List<TableExpressionBase>> tables) : ExpressionVisitor
    {
        private readonly RelationalTypeMapping _double = mappings.FindMapping(typeof(double), "double precision")!;
        // Named float4, so the SQL generator writes the cast (see FiniteFloatSql.Tested).
        private readonly RelationalTypeMapping _float4 = mappings.FindMapping(typeof(float), "float4")!;

        private readonly Dictionary<Expression, bool>         _computed = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<(string Table, string Name)> _followed = [];

        /// <summary>The column the setter being visited writes.</summary>
        private ColumnExpression? _target;

        public DecimalSql Sql { get; } = new(mappings);

        /// <summary>
        /// The parameters bound as <c>double precision</c> that have to be <c>numeric</c>, by name: a command binds a name once, so
        /// each place it stands in is retyped (<see cref="Retyper"/>).
        /// </summary>
        public HashSet<string> Parameters { get; } = new(StringComparer.Ordinal);

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                case UpdateExpression update:
                    return update.Update((SelectExpression)Visit(update.SelectExpression), [.. update.ColumnValueSetters.Select(setter => setter with { Value = Written(setter.Column, setter.Value) })]);

                // (decimal)r.Weight, and a double or float cast to the numeric a column keeps it as.
                case SqlUnaryExpression { OperatorType: ExpressionType.Convert } conversion when Held(conversion.TypeMapping) is Kind.Numeric:
                    return IsDecimal(conversion.Type) && IsFloatingPoint(conversion.Operand.Type) || IsFloatingPoint(conversion.Type) && IsBinary(conversion.Operand)
                               ? Converted(conversion.Operand, conversion.Type, conversion.TypeMapping, conversion)
                         : IsDecimal(conversion.Type) && IsDecimal(conversion.Operand.Type) && IsBinary(conversion.Operand)
                               ? Numeric(conversion.Operand)
                               : base.VisitExtension(node);

                // A decimal kept as double precision written into a decimal of a JSON document: to_jsonb would print the double.
                case SqlFunctionExpression { Arguments: { Count: > 2 } parts } part
                    when _target is not null && parts[2] is SqlFunctionExpression { Name: "to_jsonb", Arguments: [var written] } json && IsBinaryDecimal(written) && Convertible(written)
                      && JsonDocumentCopy.Into(part) is not null && JsonDocumentCopy.WrittenTo(_target, part) is { } property && Held(property.FindTypeMapping() as RelationalTypeMapping) is Kind.Numeric:
                    return part.Update(part.Instance, [.. parts.Select((argument, index) => index == 2 ? json.Update(json.Instance, [Numeric(written)]) : (SqlExpression)Visit(argument))]);

                case SqlBinaryExpression comparison when IsComparison(comparison.OperatorType) && Differ(comparison.Left, comparison.Right):
                    return comparison.Update(Numeric(comparison.Left), Numeric(comparison.Right));

                case InExpression { Values: { } values } membership when Differ([membership.Item, .. values]):
                    return membership.Update(Numeric(membership.Item), [.. values.Select(Numeric)]);

                case InExpression { Subquery: { Projection: [var only] } subquery } membership when Differ(membership.Item, only.Expression):
                    return membership.Update(Numeric(membership.Item), Projecting(subquery, Numeric(only.Expression)));

                // The array an element is compared as, ARRAY[r."Amount"]::numeric[]: PostgreSQL would convert it in the cast.
                case PgNewArrayExpression array when array.TypeMapping?.StoreType is "numeric[]" && array.Expressions.Any(IsBinaryDecimal):
                    return array.Update([.. array.Expressions.Select(Numeric)]);

                // An element beside a set, which array_remove takes, and which the guard puts into an array of its own.
                case SqlFunctionExpression { Arguments: { } arguments } function when arguments.Any(IsDecimalSet) && arguments.Any(IsBinaryDecimal):
                    return function.Update((SqlExpression?)Visit(function.Instance), [.. arguments.Select(argument => IsBinaryDecimal(argument) ? Numeric(argument) : (SqlExpression)Visit(argument))]);

                // The pieces of a Split start a whole number of steps from the range's start, and the database raises where decimal
                // can't hold a boundary exactly (RangeSplit). With every digit of a double in the step or a bound almost none could
                // be held, so both keep PostgreSQL's cast, whose pieces 11.0.0 counted as memory does.
                case SqlFunctionExpression { Name: SetElementSubquery.PiecesPlaceholder }:
                    return node;

                // A Length writes its range dozens of times, and each conversion in it takes 1,600 characters: the range is named once.
                case CaseExpression length when IsLength(length, out var measured) && IsConverted(measured):
                    return Sql.Named((SqlExpression)Visit(measured), x => (SqlExpression)new Replacing(measured, x).Visit(length)!);

                // Declared numeric by its first operand, r.Exact + r.Amount, which PostgreSQL computes in double precision, or
                // computed from a converted value.
                case SqlExpression value when IsDecimal(value.Type) && Held(value.TypeMapping) is Kind.Numeric && (IsArithmetic(value) || IsPicked(value))
                                           && (IsBinary(value) || IsArithmetic(value) && IsConverted(value)):
                    return Computed(value);

                default:
                    return base.VisitExtension(node);
            }
        }

        private SqlExpression Written(ColumnExpression column, SqlExpression value)
        {
            _target = column;
            var written = Held(column.TypeMapping) is Kind.Numeric && IsBinary(value) && value is not (SqlConstantExpression or SqlParameterExpression) ? Numeric(value) : (SqlExpression)Visit(value);
            _target = null;
            return written;
        }

        /// <summary>A <c>decimal</c> as the <c>numeric</c> memory computes, whatever it is kept as.</summary>
        private SqlExpression Numeric(SqlExpression value)
        {
            if (IsFloatingPoint(value.Type)) return Converted(value, value.Type, Sql.Numeric, null);
            if (!IsBinary(value)) return (SqlExpression)Visit(value);

            // What a derived table or a function computed in double precision: the cast of 11.0.0, over the whole.
            if (!Convertible(value)) return DecimalSql.Cast((SqlExpression)Visit(value), value.Type, Sql.Numeric);

            switch (value)
            {
                case SqlConstantExpression constant:
                    return new SqlConstantExpression(constant.Value, constant.Type, Sql.Numeric);

                case SqlParameterExpression parameter:
                    Parameters.Add(parameter.Name);
                    return parameter;

                case ColumnExpression or JsonScalarExpression or PgArrayIndexExpression:
                    return Converted(value, value.Type, Sql.Numeric, null);

                // (decimal)r.Weight beside a column kept as double precision, whose type EF Core gives it, so it writes no cast.
                case SqlUnaryExpression { OperatorType: ExpressionType.Convert } conversion:
                    return IsFloatingPoint(conversion.Operand.Type) ? Converted(conversion.Operand, conversion.Type, Sql.Numeric, null)
                         : IsDecimal(conversion.Operand.Type)       ? Numeric(conversion.Operand)
                                                                    : DecimalSql.Cast((SqlExpression)Visit(conversion.Operand), conversion.Type, Sql.Numeric);

                case ScalarSubqueryExpression { Subquery: { Projection: [var only] } subquery }:
                    return new ScalarSubqueryExpression(Projecting(subquery, Numeric(only.Expression)));

                default:
                    return Computed(value);
            }
        }

        /// <summary>
        /// Whether each value a <c>decimal</c> computed in <c>double precision</c> is computed from can be converted by itself. A
        /// column of a derived table that computed one can't, nor what a function returned.
        /// </summary>
        private bool Convertible(SqlExpression value)
            => value switch
               {
                   _ when !IsBinaryDecimal(value)                                                       => true,
                   SqlConstantExpression or SqlParameterExpression or JsonScalarExpression or PgArrayIndexExpression => true,
                   ColumnExpression column                                                              => IsStored(column, []),
                   SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var operand }    => Convertible(operand),
                   SqlUnaryExpression { OperatorType: ExpressionType.Negate, Operand: var operand }     => Convertible(operand),
                   ScalarSubqueryExpression { Subquery: { Projection: [var only] } subquery }           => CanProject(subquery) && Convertible(only.Expression),
                   SqlBinaryExpression binary when IsArithmetic(binary)                                 => Convertible(binary.Left) && Convertible(binary.Right),
                   CaseExpression choice                                                                => choice.WhenClauses.All(clause => Convertible(clause.Result)) && (choice.ElseResult is null || Convertible(choice.ElseResult)),
                   DistinctExpression distinct                                                          => Convertible(distinct.Operand),
                   SqlFunctionExpression { Arguments: { } arguments } when IsArithmetic(value) || IsPicked(value) => arguments.All(Convertible),
                   _                                                                                    => false
               };

        /// <summary>A <c>decimal</c> computed or picked from others, each converted first, and rounded as <c>decimal</c> rounds it.</summary>
        private SqlExpression Computed(SqlExpression value)
        {
            switch (value)
            {
                case SqlBinaryExpression binary:
                    var left = Numeric(binary.Left);
                    if (binary.OperatorType is ExpressionType.Divide) left = Sql.Dividend(left);
                    var result = new SqlBinaryExpression(binary.OperatorType, left, Numeric(binary.Right), binary.Type, Sql.Numeric);
                    return binary.OperatorType is ExpressionType.Modulo ? result : Sql.Fitted(result);

                case SqlUnaryExpression negated:
                    return new SqlUnaryExpression(negated.OperatorType, Numeric(negated.Operand), negated.Type, Sql.Numeric);

                case CaseExpression choice:
                    return new CaseExpression(
                        (SqlExpression?)Visit(choice.Operand),
                        [.. choice.WhenClauses.Select(clause => new CaseWhenClause((SqlExpression)Visit(clause.Test), Numeric(clause.Result)))],
                        choice.ElseResult is null ? null : Numeric(choice.ElseResult));

                case DistinctExpression distinct:
                    return new DistinctExpression(Numeric(distinct.Operand));

                case SqlFunctionExpression { Arguments: { } arguments } function:
                    if (function is PgFunctionExpression { AggregatePredicate: var filter, AggregateOrderings: { } orderings } aggregate && (filter is not null || orderings.Count > 0))
                        function = aggregate.UpdateAggregateComponents(
                            (SqlExpression?)Visit(filter), [.. orderings.Select(ordering => ordering.Update((SqlExpression)Visit(ordering.Expression)))]);
                    var called = function.Update(function.Instance, [.. arguments.Select(argument => IsDecimal(argument.Type) || IsFloatingPoint(argument.Type) ? Numeric(argument) : (SqlExpression)Visit(argument))])
                                         .ApplyTypeMapping(Sql.Numeric);
                    return function.Name is "sum" or "avg" ? Sql.Fitted(called) : called;

                default:
                    throw new InvalidOperationException($"'{value.GetType().Name}' is not a decimal the database computes. This is a bug in CodoMetis.ValueRanges: please report it with the query.");
            }
        }

        /// <summary>A <c>double</c> or <c>float</c>, or a <c>decimal</c> kept as one, converted as .NET converts it.</summary>
        private SqlExpression Converted(SqlExpression value, Type type, RelationalTypeMapping? mapping, SqlUnaryExpression? conversion)
        {
            switch (value)
            {
                case SqlConstantExpression { Value: null }:
                    return conversion ?? value;

                case SqlConstantExpression { Value: double or float } constant:
                    try { return new SqlConstantExpression(constant.Value is double wide ? (decimal)wide : (decimal)(float)constant.Value, type, Sql.Numeric); }
                    // It has no decimal: as before.
                    catch (OverflowException) { return conversion ?? DecimalSql.Cast(value, type, mapping ?? Sql.Numeric); }

                // Once inside the subquery, not four times around it.
                case ScalarSubqueryExpression { Subquery: { Projection: [var only] } subquery } when CanProject(subquery):
                    return new ScalarSubqueryExpression(Projecting(subquery, Converted(only.Expression, type, mapping, null)));
            }

            // PostgreSQL computes r."Small" + 0.1 in double precision, where .NET computes it in single, also where it is widened
            // first. Beside a float question FloatArithmetic has done so, except inside the question's own operand.
            if (!IsDecimal(value.Type)) value = FloatArithmetic.Alone(value, mappings);
            var visited = (SqlExpression)Visit(value);

            // A double kept as numeric or as text is the double memory loads.
            if (!IsDecimal(value.Type) && !IsBinary(value)) visited = DecimalSql.Cast(visited, value.Type, IsFloat(value.Type) ? _float4 : _double);
            return Sql.Exact(visited, type, mapping);
        }

        /// <summary>The <c>Length</c> of a decimal range as <see cref="ValueRangesMemberTranslator"/> writes it, zero for an empty one.</summary>
        private static bool IsLength(CaseExpression choice, [NotNullWhen(true)] out SqlExpression? range)
        {
            range = IsDecimal(choice.Type)
                 && choice.WhenClauses[0] is { Test: SqlFunctionExpression { Name: "isempty", Arguments: [var measured] }, Result: SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: SqlConstantExpression { Value: 0 } } }
                        ? measured
                        : null;
            return range is not null;
        }

        /// <summary>Whether a value is computed from a converted one, so <c>numeric</c> can hold more digits of it than <c>decimal</c>.</summary>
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
                    case SqlUnaryExpression { OperatorType: ExpressionType.Convert } conversion when IsDecimal(conversion.Type) && IsFloatingPoint(conversion.Operand.Type):
                    case SqlExpression held when rewriter.IsBinaryDecimal(held) && held is not (SqlConstantExpression or SqlParameterExpression):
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

        /// <summary>Whether values that meet are held as different types, so PostgreSQL would convert one: a constant or a parameter takes the other's.</summary>
        private bool Differ(params IReadOnlyList<SqlExpression> values)
        {
            if (!values.Any(value => IsDecimal(value.Type))) return false;
            var held = values.Where(value => value is not (SqlConstantExpression or SqlParameterExpression)).ToList();
            // PostgreSQL compares in double precision what can't be converted, as before.
            if (!held.All(Convertible)) return false;
            // A float kept as numeric beside a decimal: EF Core dropped its conversion.
            return held.Any(IsBinaryDecimal) && held.Any(value => IsDecimal(value.Type) && !IsBinary(value))
                || held.Any(value => IsFloatingPoint(value.Type)) && held.Any(value => IsDecimal(value.Type));
        }

        private bool IsBinaryDecimal(SqlExpression value) => IsDecimal(value.Type) && IsBinary(value);

        private bool IsBinary(SqlExpression value) => Of(value) is Kind.Double or Kind.Real;

        /// <summary>What PostgreSQL computes <paramref name="value"/> as. The mapping of a computed value is its first operand's, which does not say.</summary>
        private static Kind Of(SqlExpression value)
        {
            return value switch
            {
                SqlBinaryExpression binary                                                           => Any(binary.Left, binary.Right),
                SqlUnaryExpression { OperatorType: ExpressionType.Negate } negated                   => Of(negated.Operand),
                DistinctExpression distinct                                                          => Of(distinct.Operand),
                CaseExpression choice                                                                => Any([.. choice.WhenClauses.Select(clause => clause.Result), .. choice.ElseResult is { } otherwise ? [otherwise] : Array.Empty<SqlExpression>()]),
                ScalarSubqueryExpression { Subquery.Projection: [var only] }                         => Of(only.Expression),
                SqlFunctionExpression { Arguments: { } arguments } when IsPicked(value) || IsArithmetic(value) => Any([.. arguments.Where(argument => IsDecimal(argument.Type) || IsFloatingPoint(argument.Type))]),
                _                                                                                    => Held(value.TypeMapping)
            };

            static Kind Any(params IReadOnlyList<SqlExpression> values)
            {
                var kinds = values.Where(value => value is not SqlConstantExpression { Value: null }).Select(Of).ToList();
                return kinds.Count == 0                                ? Kind.Numeric
                     : kinds.All(kind => kind == kinds[0])             ? kinds[0]
                     : kinds.Any(kind => kind is Kind.Double or Kind.Real) ? Kind.Double
                                                                       : Kind.Other;
            }
        }

        private static bool IsArithmetic(SqlExpression value)
            => value is SqlBinaryExpression { OperatorType: ExpressionType.Add or ExpressionType.Subtract or ExpressionType.Multiply or ExpressionType.Divide or ExpressionType.Modulo }
                     or SqlFunctionExpression { Name: "sum" or "avg", IsBuiltIn: true, Arguments: not null };

        /// <summary>One of its operands, or a function of them that <c>numeric</c> has as well.</summary>
        private static bool IsPicked(SqlExpression value)
            => value is CaseExpression or DistinctExpression or SqlUnaryExpression { OperatorType: ExpressionType.Negate }
            || value is SqlFunctionExpression { IsBuiltIn: true, Arguments: not null, Name: var name } && Picking.Contains(name);

        private static readonly HashSet<string> Picking = new(StringComparer.OrdinalIgnoreCase)
            { "coalesce", "greatest", "least", "nullif", "min", "max", "abs", "round", "trunc", "floor", "ceiling", "ceil" };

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

    private sealed class Replacing(SqlExpression value, SqlExpression by) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) => value.Equals(node) ? by : base.Visit(node);
    }

    /// <summary>Binds the parameters a <c>numeric</c> is computed from as <c>numeric</c>, in every place they stand.</summary>
    private sealed class Retyper(HashSet<string> names, RelationalTypeMapping numeric) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node is SqlParameterExpression parameter ? names.Contains(parameter.Name) ? parameter.ApplyTypeMapping(numeric) : parameter : base.VisitExtension(node);
    }

    private static Kind Held(RelationalTypeMapping? mapping)
    {
        if (mapping is null) return Kind.Numeric;
        var held = Underlying(mapping.Converter?.ProviderClrType ?? mapping.ClrType);
        if (held != typeof(decimal) && held != typeof(double) && held != typeof(float)) return Kind.Other;
        return mapping.StoreTypeNameBase.ToUpperInvariant() switch
        {
            "NUMERIC" or "DECIMAL"         => Kind.Numeric,
            "DOUBLE PRECISION" or "FLOAT8" => Kind.Double,
            "REAL" or "FLOAT4"             => Kind.Real,
            // A domain, or float(53): what the converter writes.
            _                              => held == typeof(decimal) ? Kind.Numeric : held == typeof(double) ? Kind.Double : Kind.Real
        };
    }

    private static bool IsDecimalSet(SqlExpression value) => SetTypeRegistry.TryGetByClrType(value.Type, out var set) && set.ElementStoreType == "numeric";

    private static bool IsComparison(ExpressionType type)
        => type is ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual;

    private static bool IsDecimal(Type type) => Underlying(type) == typeof(decimal);

    private static bool IsFloat(Type type) => Underlying(type) == typeof(float);

    private static bool IsFloatingPoint(Type type) => Underlying(type) is var t && (t == typeof(float) || t == typeof(double));

    private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;
}
