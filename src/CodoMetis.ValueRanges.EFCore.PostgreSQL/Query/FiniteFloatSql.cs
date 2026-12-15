using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// PgArrayIndexExpression and PgUnnestExpression are Npgsql-internal (EF1001): they are the nodes Npgsql builds for an
// element of an array column, r."Arr"[1] and unnest(r."Arr"), which hold what the table stores (#853).
#pragma warning disable EF1001

/// <summary>
/// The finite-only rule of the float families where a converter cannot hold it: tested in SQL, at the place the
/// value is used (#827).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="FiniteFloat"/> refuses a <c>NaN</c> or an infinity when a value is bound or inlined, as the converter of
/// the float mappings. That reaches a bare parameter or constant only. An operand that is computed,
/// <c>r.Plain + @p</c>, <c>@values[r.Id % 2]</c>, <c>GREATEST(r.Plain, @p)</c>, already has a mapping of its own, and
/// the value inside it took that one: the query ran, PostgreSQL sorted the <c>NaN</c> above every number, and an
/// <c>ExecuteUpdate</c> stored it, after which no row of the table loaded.
/// </para>
/// <para>
/// So a computed operand is wrapped, <c>CASE WHEN abs(x) &gt;= 'Infinity' THEN concat(message, x)::float8 ELSE x
/// END</c>. <c>NaN</c> sorts above <c>Infinity</c>, so the one comparison finds all three values, and NULL passes.
/// The message holds <c>x</c>: PostgreSQL folds a constant cast while planning and would raise for every query. The
/// cast fails as <c>invalid input syntax</c> (<c>22P02</c>) and carries the message. Where the value came from is
/// not asked. A bare parameter or constant keeps its refusal before the query runs; one behind a conversion, a
/// <c>float</c> passed where a <c>double</c> is taken, is tested as a computed value (#851).
/// </para>
/// <para>
/// The one operand left as it is in a query is a column that holds what a mapped table stores: a row another tool
/// wrote answers in PostgreSQL's order, as documented (#232). A column of anything else is a computed value under
/// another name, the element of a list the query builds (<c>unnest(@values)</c>, <c>VALUES (@p), (r."Plain")</c>), a
/// grouping key, a derived table's <c>x."Plain" + @p</c>, or the column of a set operation with one computed arm. An
/// element of a mapped table's array column, <c>r."Arr"[1]</c> or <c>unnest(r."Arr")</c>, holds what the table stores,
/// and so does a column of an entity mapped to a table-valued function, and an arm of a set operation that adds a
/// NULL or a finite constant, as EF Core writes <c>NULL AS "Weight"</c> for a type of a TPC hierarchy that lacks the
/// property (#853). Which of the two a
/// column is cannot be told while the operator is translated: the tables are not known there, and EF Core gives a
/// set operation's column the first arm's <see cref="ColumnExpression.Column"/>. So the translator hands a column
/// operand over as <see cref="ColumnOperand"/>, a function PostgreSQL does not have, and <see cref="Columns"/>
/// decides it in the SQL processor, where every table is known by its alias: it follows the column through derived
/// tables and every arm of a set operation, and leaves it bare only if each path ends in a mapped table's column.
/// Without the processor the placeholder reaches PostgreSQL and the query fails, as for the canonical set
/// operations: the check cannot be dropped without a word.
/// </para>
/// <para>
/// A value <c>ExecuteUpdate</c> writes into a float range, range set or set column is tested as a whole as well,
/// with the expressions the guide gives for a CHECK constraint, a bare column included: there a <c>NaN</c> is not
/// an answer in PostgreSQL's order but a row that never loads again.
/// </para>
/// <para>
/// The operand is written twice, once in the test and once as the value, so a volatile function in it runs twice.
/// A condition PostgreSQL settles the row with first spares it the error, as for every raise in SQL (#807).
/// </para>
/// </remarks>
internal static class FiniteFloatSql
{
    /// <summary>
    /// <paramref name="operand"/>, an element of a float range or set operator, raising where it is computed and is
    /// not a finite number. Any other operand comes back as it is.
    /// </summary>
    public static SqlExpression Operand(
        SqlExpression                operand,
        string                       elementStoreType,
        ISqlExpressionFactory        sql,
        IRelationalTypeMappingSource typeMappingSource)
    {
        // Only a parameter or constant that is the operand itself carries the element mapping, whose converter refuses
        // the value. One of the other float type reaches it behind a conversion, @p::double precision, where that
        // mapping sits on the conversion and the parameter keeps the plain one (#851).
        if (Plain(elementStoreType, typeMappingSource) is not { } plain
         || operand is SqlParameterExpression or SqlConstantExpression
         || IsDecided(operand))
            return operand;

        // A column, or an element of an array column: decided by Columns, once the tables are known.
        if (Bare(operand) is ColumnExpression || Bare(operand) is PgArrayIndexExpression { Array: var array } && Bare(array) is ColumnExpression)
            return sql.Function(ColumnOperand, [operand], nullable: true, argumentsPropagateNullability: [true], operand.Type, operand.TypeMapping);

        return Tested(operand, plain, sql, typeMappingSource);
    }

    /// <summary>
    /// Whether <paramref name="operand"/> went through <see cref="Operand"/> already. The factories map a bound when
    /// they read it and again when they build the range, and a second pass would test the placeholder as a computed
    /// value, which tests a stored column after all, and would test a computed value twice.
    /// </summary>
    private static bool IsDecided(SqlExpression operand)
        => operand is SqlFunctionExpression { Name: ColumnOperand }
                   or CaseExpression
                      {
                          Operand: null,
                          WhenClauses: [{ Test: SqlBinaryExpression { OperatorType: ExpressionType.GreaterThanOrEqual, Left: SqlFunctionExpression { Name: "abs" }, Right: SqlFragmentExpression } }],
                          ElseResult: not null
                      };

    /// <summary>
    /// Stands for a column operand until <see cref="Columns"/> has decided it. No such function exists in PostgreSQL,
    /// so a query that reaches the server with it fails by name.
    /// </summary>
    internal const string ColumnOperand = "valueranges_float_column_without_sql_guard";

    /// <summary>
    /// <paramref name="expression"/> with every <see cref="ColumnOperand"/> replaced: by the column itself where it
    /// holds what a mapped table stores, and by the column tested as a computed operand is everywhere else.
    /// </summary>
    public static Expression Columns(Expression expression, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        var tables = TablesOf(expression);

        // A float constant an operand reads from a row source is real there, as it is in the operand itself (#1016).
        var operands = new OperandColumns(tables);
        operands.Visit(expression);
        var typed = operands.Read.Count == 0 ? expression : new RealSources(operands.Read, new RealConstants(Float4(typeMappingSource))).Visit(expression);

        return new ColumnDecider(tables, sql, typeMappingSource).Visit(typed);
    }

    /// <summary>
    /// The row sources of the command <paramref name="expression"/> by alias, the target of an <c>UPDATE</c> or a
    /// <c>DELETE</c> included, so a column of a derived table can be followed to what it projects.
    /// </summary>
    internal static Dictionary<string, List<TableExpressionBase>> TablesOf(Expression expression)
        => RowSources.ByAlias(expression);

    private sealed class ColumnDecider(
        Dictionary<string, List<TableExpressionBase>> tables, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            if (node is not SqlFunctionExpression { Name: ColumnOperand, Arguments: [var operand] })
                return base.VisitExtension(node);

            // An operand holds operands of its own, r."Values"[CASE WHEN r."Score" @> … THEN 1 ELSE 0 END + 1] (#1018).
            operand = (SqlExpression)Visit(operand);

            if (Bare(operand) is ColumnExpression column && Stored(column, []))
                return operand;

            if (Bare(operand) is PgArrayIndexExpression { Array: var array } && Bare(array) is ColumnExpression arrayColumn && Stored(arrayColumn, []))
                return operand;

            // A wrapper's CLR type does not say which float it wraps; the store type of its column does.
            var real = (Nullable.GetUnderlyingType(operand.Type) ?? operand.Type) == typeof(float) || operand.TypeMapping?.StoreType is "real" or "float4";
            return Tested(operand, Plain(real ? "real" : "double precision", typeMappingSource)!, sql, typeMappingSource);
        }

        /// <summary>
        /// Whether <paramref name="column"/> holds what a mapped table stores on every path: the table's own column, or
        /// one that only passes it on, through a derived table and through every arm of a set operation. A source that
        /// is not known here, or a column it does not show, is not taken for stored.
        /// </summary>
        /// <remarks>
        /// A column already being followed adds nothing: every path has to hold, and the others are still asked. EF Core
        /// wraps the union of a TPC hierarchy in a select of the same alias, so its columns name themselves once.
        /// </remarks>
        private bool Stored(ColumnExpression column, HashSet<(string, string)> seen)
        {
            if (!seen.Add((column.TableAlias, column.Name))) return true;
            if (!tables.TryGetValue(column.TableAlias, out var sources) || sources.Count == 0) return false;

            return sources.All(source => source switch
            {
                TableExpression or FromSqlExpression => true,
                // The element of an array column; unnest of a parameter or of an array the query builds is a list.
                PgUnnestExpression { Array: var array } unnest
                    => column.Name == unnest.ColumnName && Bare(array) is ColumnExpression arrayColumn && Stored(arrayColumn, seen),
                // An entity mapped to a table-valued function; a built-in one, such as generate_series, is computed.
                TableValuedFunctionExpression { StoreFunction: not null } => true,
                // A nested set operation is among its arm's own tables and is followed from there.
                SelectExpression or SetOperationBase => RowSources.Of(source, column.Name) is { } projected && projected.All(value => Passes(value, seen)),
                _                                    => false
            });
        }

        /// <summary>
        /// Whether <paramref name="projected"/> passes on a stored value, or is one that is not a value the guard is for: a
        /// NULL, as in the arm of a TPC type that lacks the property, or a finite constant.
        /// </summary>
        private bool Passes(SqlExpression projected, HashSet<(string, string)> seen)
            => Bare(projected) switch
               {
                   ColumnExpression inner                       => Stored(inner, seen),
                   SqlConstantExpression { Value: null }        => true,
                   SqlConstantExpression { Value: double value } => double.IsFinite(value),
                   SqlConstantExpression { Value: float value }  => float.IsFinite(value),
                   _                                            => false
               };
    }

    /// <summary>
    /// The test around a computed operand. An element of a wrapper arity (<c>Float64Set&lt;T&gt;</c>) keeps its own
    /// type and mapping in the branch that raises, so both branches of the <c>CASE</c> are one type.
    /// </summary>
    /// <remarks>
    /// The test reads the value as a number, so it goes by what the operand's mapping holds, not by its CLR type: a
    /// <c>double</c> property with a value converter to text holds a string, and <c>abs</c> does not take
    /// <c>character varying</c> (#850). A string is cast to the float type first, and the cast value is the operand,
    /// as the operator would cast it; a number is tested as it is; anything else is refused, naming its store type (#871). Not by the store
    /// type's name: Npgsql keeps the name a column declares, so a <c>double</c> stored as <c>float</c>,
    /// <c>float(53)</c> or a domain over <c>double precision</c> holds a number under a name no list foresees.
    /// </remarks>
    private static SqlExpression Tested(SqlExpression operand, RelationalTypeMapping plain, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        switch (Holds(operand.TypeMapping))
        {
            case Kind.Text:  operand = sql.Convert(operand, plain.ClrType, plain); break;
            // Neither a number nor text: the test can't read it, and PostgreSQL's range operators take no coercion,
            // so the query would fail on the server anyway (#881). Refused here by what was not recognized (#871).
            case Kind.Other:
                throw new InvalidOperationException(
                    "A " + (plain.ClrType == typeof(float) ? "Float32Range" : "Float64Range") + " or float set operand is held as '"
                  + (operand.TypeMapping?.StoreType ?? "?") + "' (" + (operand.TypeMapping?.Converter?.ProviderClrType ?? operand.Type).Name
                  + "), which is neither a number nor text, so whether it is finite can't be tested. Compare a value stored as a "
                  + "number: map the property to double precision or real, or convert it to double in the query.");

            // A float computed with a constant, r."Small" + 0, is double precision in PostgreSQL, which computes
            // real + integer as one; the range operators and constructors take no implicit coercion, so float4range
            // @> double precision does not exist (#884). Cast, so both branches of the CASE are real. The mapping is
            // named float4: the SQL generator drops a cast to the store type the operand's mapping names already, and
            // the operand's says real, which is what EF Core believes and PostgreSQL does not compute.
            // A float computed inside a double operand is typed the same way before it widens (#927).
            case Kind.Number:
                var float4 = Float4(typeMappingSource);
                operand = new RealConstants(float4).Visit(operand) as SqlExpression ?? operand;
                if (plain.ClrType == typeof(float)) operand = new SqlUnaryExpression(ExpressionType.Convert, operand, plain.ClrType, float4);
                break;
        }

        return sql.Case(
            [new CaseWhenClause(NotFinite(operand, plain, sql), Raise(FiniteFloat.OperandsAre(plain.ClrType), operand, plain, sql, typeMappingSource))],
            operand);
    }

    /// <summary>
    /// Types every <c>float</c> constant in a <c>real</c> operand as <c>real</c>. Npgsql writes <c>0.1f</c> as a bare
    /// <c>0.1</c>, which PostgreSQL types <c>numeric</c>, so <c>r."Small" + 0.1</c> was computed in <c>double
    /// precision</c> and rounded once to <c>real</c>, where .NET adds in <c>float</c>: one ulp apart for some values,
    /// and a bound at the value memory computes answered the other way (#894). Typed, PostgreSQL computes <c>real +
    /// real</c> in <c>float4</c>, as .NET does. The mapping is named <c>float4</c> so the cast is written (see
    /// <see cref="Tested"/>). So is a <c>float</c> parameter EF Core inlines after translation, <c>EF.Constant(k)</c>,
    /// and a <c>float</c> a <c>double</c> operand computes before it widens, <c>(double)(r.Small + 0.1f)</c> (#927).
    /// Nothing below a conversion to a type that is not a float is typed, <c>(decimal)(EF.Constant(k) + r.Small)</c>:
    /// there the value is EF Core's, which writes the constant as its shortest round-trip text, and <c>real</c> to
    /// <c>numeric</c> keeps six digits of it.
    /// </summary>
    private sealed class RealConstants(RelationalTypeMapping float4) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node switch
            {
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } when !FloatType(node.Type) => node,
                // Typed already: by this step, or by Npgsql in the first row of a VALUES, (0.25::real), (0.5).
                SqlUnaryExpression { OperatorType: ExpressionType.Convert, TypeMapping.StoreType: "real" or "float4", Operand: var typed } when IsFloat(typed) => node,
                _ when IsFloat(node) => new SqlUnaryExpression(ExpressionType.Convert, (SqlExpression)node, typeof(float), float4),
                _                    => base.VisitExtension(node)
            };

        /// <summary>
        /// Whether EF Core writes <paramref name="node"/> as a bare number .NET holds as a <c>float</c>. One that took the
        /// mapping of a property stored as text is written as text, beside values that are text (#1016).
        /// </summary>
        public static bool IsFloat(Expression node)
            => node is SqlConstantExpression { Value: float }
                    or SqlParameterExpression { TranslationMode: Microsoft.EntityFrameworkCore.ParameterTranslationMode.Constant }
            && (Nullable.GetUnderlyingType(node.Type) ?? node.Type) == typeof(float)
            && Holds(((SqlExpression)node).TypeMapping) is Kind.Number;

        public static bool FloatType(Type type) => (Nullable.GetUnderlyingType(type) ?? type) is var t && (t == typeof(float) || t == typeof(double));
    }

    /// <summary>The mapping a cast to <c>real</c> is written with (see <see cref="Tested"/>).</summary>
    private static RelationalTypeMapping Float4(IRelationalTypeMappingSource typeMappingSource) => typeMappingSource.FindMapping(typeof(float), "float4")!;

    /// <summary>
    /// The columns the operands of the float ranges and sets read, directly or through the row source of another one
    /// (#1016): <c>v."Value"</c> over <c>VALUES (r."Small" + 0.1)</c>. One of a mapped table is among them and computes nothing.
    /// </summary>
    private sealed class OperandColumns(Dictionary<string, List<TableExpressionBase>> tables) : ExpressionVisitor
    {
        private bool _inOperand;

        public HashSet<(string Table, string Column)> Read { get; } = [];

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                // What is below it is not typed inside the operand either (see RealConstants).
                case SqlUnaryExpression { OperatorType: ExpressionType.Convert } when _inOperand && !RealConstants.FloatType(node.Type):
                    _inOperand = false;
                    base.VisitExtension(node);
                    _inOperand = true;
                    return node;

                case SqlFunctionExpression or CaseExpression when !_inOperand && IsDecided((SqlExpression)node):
                    _inOperand = true;
                    base.VisitExtension(node);
                    _inOperand = false;
                    return node;

                case ColumnExpression column when _inOperand:
                    if (Read.Add((column.TableAlias, column.Name)) && tables.TryGetValue(column.TableAlias, out var sources))
                        foreach (var source in sources)
                            foreach (var value in RowSources.Of(source, column.Name) ?? []) Visit(value);
                    return node;

                default:
                    return base.VisitExtension(node);
            }
        }
    }

    /// <summary>
    /// Types the <c>float</c> constants of every column in <paramref name="read"/> as <c>real</c>, in the row source that
    /// computes it.
    /// </summary>
    private sealed class RealSources(HashSet<(string Table, string Column)> read, RealConstants real) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => base.VisitExtension(node) switch
            {
                SelectExpression { Alias: { } alias } select => Projected(select, at => Read(alias, select, at) ? Real([Value(select, at)])[0] : Value(select, at)),
                SetOperationBase operation                   => Arms(operation),
                ValuesExpression { RowValues: { } rows } values => Rows(values, rows),
                var other => other
            };

        private SetOperationBase Arms(SetOperationBase operation)
        {
            var columns = operation.Source1.Projection
                                   .Select((_, at) => (IReadOnlyList<SqlExpression>)[Value(operation.Source1, at), Value(operation.Source2, at)])
                                   .Select((arms, at) => Read(operation.Alias, operation.Source1, at) ? Real(arms) : arms).ToList();
            return operation.Update(Projected(operation.Source1, at => columns[at][0]), Projected(operation.Source2, at => columns[at][1]));
        }

        private ValuesExpression Rows(ValuesExpression values, IReadOnlyList<RowValueExpression> rows)
        {
            var columns = values.ColumnNames
                                .Select((name, at) => (Read: read.Contains((values.Alias, name)), Values: (IReadOnlyList<SqlExpression>)[.. rows.Select(row => row.Values[at])]))
                                .Select(column => column.Read ? Real(column.Values) : column.Values).ToList();
            return values.Update([.. rows.Select((row, index) => row.Update([.. columns.Select(column => column[index])]))]);
        }

        /// <summary>
        /// The values one column takes. A constant alone beside a value that has a type of its own takes that one,
        /// <c>real</c> beside a <c>real</c> column, so it is left as it is; a column of constants only would be <c>numeric</c>.
        /// </summary>
        private IReadOnlyList<SqlExpression> Real(IReadOnlyList<SqlExpression> values)
        {
            var typed = values.Any(value => !RealConstants.IsFloat(value) && value is not SqlConstantExpression { Value: null });
            return [.. values.Select(value => typed && RealConstants.IsFloat(value) ? value : (SqlExpression)real.Visit(value))];
        }

        private bool Read(string alias, SelectExpression names, int at) => read.Contains((alias, names.Projection[at].Alias));

        private static SqlExpression Value(SelectExpression select, int at) => select.Projection[at].Expression;

        private static SelectExpression Projected(SelectExpression select, Func<int, SqlExpression> value)
        {
            var projections = select.Projection.Select((projection, at) => projection.Update(value(at))).ToList();
            return projections.SequenceEqual(select.Projection)
                       ? select
                       : select.Update(select.Tables, select.Predicate, select.GroupBy, select.Having, projections, select.Orderings, select.Offset, select.Limit);
        }
    }

    private enum Kind { Number, Text, Other }

    /// <summary>
    /// What a mapping holds in the database, by the CLR type its converter writes or its own: an operand without a
    /// mapping is taken for a number.
    /// </summary>
    private static Kind Holds(RelationalTypeMapping? mapping)
    {
        if (mapping is null) return Kind.Number;
        var held = mapping.Converter?.ProviderClrType ?? mapping.ClrType;
        held = Nullable.GetUnderlyingType(held) ?? held;
        if (held == typeof(string)) return Kind.Text;
        return Numbers.Contains(held) ? Kind.Number : Kind.Other;
    }

    private static readonly HashSet<Type> Numbers =
    [
        typeof(double), typeof(float), typeof(decimal), typeof(long), typeof(int), typeof(short),
        typeof(sbyte), typeof(byte), typeof(ulong), typeof(uint), typeof(ushort)
    ];

    /// <summary>
    /// <paramref name="expression"/> with every value an <c>UPDATE</c> writes into a float range, range set or set
    /// column raising where it holds a <c>NaN</c> or an infinity.
    /// </summary>
    public static Expression Setters(Expression expression, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        if (expression is not UpdateExpression update) return expression;

        var tables  = TablesOf(update);
        var setters = update.ColumnValueSetters
                            .Select(setter => setter.Value is { } value && (SqlExpression)new Serialized(setter.Column, tables, sql, typeMappingSource).Visit(value) is var visited
                                                  ? setter with { Value = JsonDocumentCopy.Whole(setter.Column, visited, document => Documented(setter.Column, [], document, sql, typeMappingSource))
                                                                       ?? Written(visited, sql, typeMappingSource) }
                                                  : setter)
                            .ToList();
        return setters.SequenceEqual(update.ColumnValueSetters) ? update : update.Update(update.SelectExpression, setters);
    }

    /// <summary>
    /// Tests the float range, range set or set a setter serializes into a JSON document, <c>to_jsonb(value)</c>, as
    /// one written to a column: <c>Float64Range.CreateUnboundedStart(r.Plain)</c> over a column that holds a
    /// <c>NaN</c> would put it into the document, and the row would never load again.
    /// </summary>
    private sealed class Serialized(
        ColumnExpression target, IReadOnlyDictionary<string, List<TableExpressionBase>> tables, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
        : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node switch
            {
                SqlFunctionExpression { Name: "to_jsonb" or "to_json", Arguments: [var value] } function
                    when Written(value, sql, typeMappingSource) is var tested && !ReferenceEquals(tested, value)
                    => function.Update(function.Instance, [tested]),
                JsonScalarExpression element when Copied(element, tables, sql, typeMappingSource) is { } tested => tested,
                _ => Part(node, base.VisitExtension(node))
            };

        /// <summary>
        /// A complex property or collection a <c>jsonb_set</c> writes, tested where it holds a float (#920). The setter's
        /// target decides the paths, whatever document the chain starts from. The test is asked only where the part
        /// reaches the row, which the base as EF Core built it decides (#1002).
        /// </summary>
        private Expression Part(Expression original, Expression node)
            => node is SqlFunctionExpression { Arguments: [_, _, var value, ..] } function
            && JsonDocumentCopy.Into(function) is var (_, path)
            && original is SqlFunctionExpression built && JsonDocumentCopy.Into(built) is var (into, _)
            && Documented(target, path, value, sql, typeMappingSource, into) is { } tested
                ? function.Update(function.Instance, [.. function.Arguments.Select((argument, index) => index == 2 ? tested : argument)])
                : node;
    }

    /// <summary>
    /// A JSON document, or a complex property or collection inside one, that a setter copies whole, <c>r.Doc =
    /// o.Doc</c> or <c>r.Doc.Items = o.Doc.Items</c> (#920): every element of every float range, range set and set it
    /// holds is looked at by its JSON path, each item of a collection included, and one whose text the library would
    /// not read (<see cref="Refused"/>) raises, as a copy of the property alone does (#880, #972). The value is written
    /// as it is when it passes. The message names the property's type and quotes the element, as that copy's does.
    /// </summary>
    private static SqlExpression? Documented(
        ColumnExpression target, IReadOnlyList<string> keys, SqlExpression value, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource, SqlExpression? into = null)
    {
        var plain = Plain("double precision", typeMappingSource)!;
        return JsonDocumentCopy.Refused(
            target, keys, value,
            (type, property) => StoreTypeOf(type, typeMappingSource) is { } storeType
                ? (json, text) => Refused(json, "jsonb_typeof", text, storeType, SetTypeRegistry.TryGetByClrType(type, out _), property.IsNullable)
                : null,
            Refusal,
            message => new SqlUnaryExpression(ExpressionType.Convert, message, typeof(double), plain),
            "vrf",
            into);
    }

    private const string Refusal = "holds finite numbers only; ExecuteUpdate would store ";

    /// <summary>
    /// Whether a float range, range set or set in a JSON document, <paramref name="json"/> with its text
    /// <paramref name="text"/>, is one the library refuses to read, so a row that holds it no longer loads (#972). In
    /// order, so no cast meets text it cannot read:
    /// <list type="bullet">
    /// <item>no element at all is not refused;</item>
    /// <item>a JSON <c>null</c> is refused unless the property is <paramref name="nullable"/>;</item>
    /// <item>any other element that is not a string (an array, a number, an object) is refused: the library reads the
    /// literal as a string only;</item>
    /// <item>text that spells <c>NaN</c>, an infinity or C's hexadecimal form (<c>0x1p4</c>) is refused, which
    /// PostgreSQL reads and the library does not;</item>
    /// <item>text PostgreSQL does not read as <paramref name="storeType"/> is refused: a number that overflows the
    /// element type or rounds to zero from non-zero digits (<c>1E+400</c>, <c>1e-400</c>, <c>1e39</c> in a
    /// <c>real</c>), a word, an inverted range;</item>
    /// <item>for a set, an array of more than one dimension or one that holds a NULL is refused, which PostgreSQL reads
    /// and a set never holds.</item>
    /// </list>
    /// The library's float grammar refuses exactly these and reads the rest as PostgreSQL does (<c>FloatLiteral</c>),
    /// measured on PostgreSQL 16. A finite float never prints the three letter pairs.
    /// </summary>
    private static SqlExpression Refused(SqlExpression json, string typeOf, SqlExpression text, string storeType, bool isValueSet, bool nullable)
    {
        var boolean = new BoolTypeMapping("boolean");
        var textMapping = new StringTypeMapping("text", System.Data.DbType.String);
        SqlExpression True()  => new SqlFragmentExpression("TRUE", typeof(bool), boolean);
        SqlExpression False() => new SqlFragmentExpression("FALSE", typeof(bool), boolean);
        SqlExpression Kind(string kind, ExpressionType test = ExpressionType.Equal)
            => new SqlBinaryExpression(
                test,
                new SqlFunctionExpression(typeOf, [json], nullable: true, argumentsPropagateNullability: [true], typeof(string), textMapping),
                new SqlFragmentExpression($"'{kind}'", typeof(string), textMapping),
                typeof(bool), boolean);

        var clauses = new List<CaseWhenClause>
        {
            new(new SqlUnaryExpression(ExpressionType.Equal, json, typeof(bool), boolean), False()),
            new(Kind("null"), nullable ? False() : True()),
            new(Kind("string", ExpressionType.NotEqual), True()),
            new(JsonDocumentCopy.Matches(text, "nan|inf|0x"), True()),
            new(JsonDocumentCopy.Unreadable(text, storeType), True())
        };
        if (isValueSet)
        {
            var array = new SqlUnaryExpression(ExpressionType.Convert, text, typeof(string), new StringTypeMapping(storeType, null));
            clauses.Add(new(
                new SqlBinaryExpression(
                    ExpressionType.GreaterThan,
                    new SqlFunctionExpression("array_ndims", [array], nullable: true, argumentsPropagateNullability: [true], typeof(int), null),
                    new SqlFragmentExpression("1", typeof(int), null),
                    typeof(bool), boolean),
                True()));
            clauses.Add(new(
                new SqlUnaryExpression(
                    ExpressionType.NotEqual,
                    new SqlFunctionExpression("array_position", [array, new SqlFragmentExpression("NULL", typeof(object), null)],
                                              nullable: true, argumentsPropagateNullability: [true, false], typeof(int), null),
                    typeof(bool), boolean),
                True()));
        }

        return new CaseExpression(clauses, False());
    }

    /// <summary>
    /// The store type of a float range (its range type), range set (its multirange type) or set (its array type), as
    /// <c>pg_input_is_valid</c> takes it; <see langword="null"/> for any other type.
    /// </summary>
    private static string? StoreTypeOf(Type type, IRelationalTypeMappingSource typeMappingSource)
        => RangeTypeRegistry.TryGetByClrType(type, out var ranges, out var isSet) && Plain(ranges.ElementStoreType, typeMappingSource) is not null
               ? isSet ? ranges.MultirangeStoreType : ranges.RangeStoreType
         : SetTypeRegistry.TryGetByClrType(type, out var sets) && Plain(sets.ElementStoreType, typeMappingSource) is not null
               ? sets.ArrayStoreType
               : null;

    /// <summary>
    /// A float range, range set or set a setter copies from a JSON document into another, <c>o."Doc" -&gt; 'Range'</c>:
    /// EF Core writes the element as it is, so there is no value to hand to <see cref="Written"/>, and a <c>NaN</c>
    /// another tool stored in the document was copied into a row that no longer loads (#880). The element's text
    /// (<c>-&gt;&gt;</c>) is tested as a whole document's elements are (<see cref="Refused"/>, #972), so a copy of one
    /// property and of the document around it refuse the same texts with the same message. The element is written as
    /// it is when it passes. A property whose mapping writes no float literal into the document, as one with a value
    /// converter to text, holds the converter's text there and is copied as it is, as inside a whole document (#1007),
    /// a column of a derived table followed to the table column it reads (#1024).
    /// </summary>
    private static SqlExpression? Copied(
        JsonScalarExpression element, IReadOnlyDictionary<string, List<TableExpressionBase>> tables, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        if (element.TypeMapping?.StoreType is not ("jsonb" or "json")
         || StoreTypeOf(element.Type, typeMappingSource) is not { } storeType
         || JsonDocumentCopy.WritesNoLiteral(element, tables))
            return null;

        var text    = typeMappingSource.FindMapping(typeof(string), "text")!;
        var copied  = new JsonScalarExpression(element.Json, element.Path, typeof(string), text, element.IsNullable);
        var typeOf = element.TypeMapping.StoreType == "json" ? "json_typeof" : "jsonb_typeof";
        var whole  = new JsonScalarExpression(element.Json, element.Path, element.Type, element.TypeMapping, element.IsNullable);
        var quoted = sql.Function(
            "COALESCE", [copied, sql.Convert(whole, typeof(string), text)], nullable: true, argumentsPropagateNullability: [false, false], typeof(string), text);
        var message = sql.Function(
            "concat", [sql.Constant($"{element.Type.Name} {Refusal}", text), quoted], nullable: false, argumentsPropagateNullability: [false, false], typeof(string), text);
        var raise = sql.Function(
            "to_jsonb", [sql.Convert(message, typeof(double), Plain("double precision", typeMappingSource))],
            nullable: true, argumentsPropagateNullability: [true], element.Type, element.TypeMapping);
        return sql.Case(
            [new CaseWhenClause(Refused(whole, typeOf, copied, storeType, SetTypeRegistry.TryGetByClrType(element.Type, out _), element.IsNullable), raise)], element);
    }

    private static SqlExpression Written(SqlExpression value, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        // A bare parameter or constant passes the mapping's converter, which refuses it before the statement runs.
        if (Bare(value) is SqlParameterExpression or SqlConstantExpression)
            return value;

        var text = typeMappingSource.FindMapping(typeof(string), "text")!;
        SqlExpression Text(SqlExpression of) => sql.Convert(of, typeof(string), text);

        // Only a value held as the family's own range, multirange or array type is a float range, range set or set in
        // SQL. A property with a value converter to text holds text there, which lower, upper and && do not take (#850).
        SqlExpression? holdsOne = null;
        var type = RegisteredType(value);
        if (RangeTypeRegistry.TryGetByClrType(type, out var ranges, out var isSet)
         && HeldAs(value, isSet ? ranges.MultirangeStoreType : ranges.RangeStoreType)
         && Plain(ranges.ElementStoreType, typeMappingSource) is { } bound)
        {
            // A range: both bounds; lower and upper are NULL for an absent side and for the empty range. A range
            // set: its text, because lower and upper are its outer bounds only, and a finite float never prints
            // these letters.
            holdsOne = isSet
                ? sql.Function(
                    "regexp_like", [Text(value), sql.Constant("(nan|inf)", text), sql.Constant("i", text)],
                    nullable: true, argumentsPropagateNullability: [true, false, false], typeof(bool))
                : sql.OrElse(
                    NotFinite(Bound("lower"), bound, sql),
                    NotFinite(Bound("upper"), bound, sql));

            SqlExpression Bound(string of)
                => sql.Function(of, [value], nullable: true, argumentsPropagateNullability: [true], bound.ClrType, bound);
        }
        else if (SetTypeRegistry.TryGetByClrType(type, out var sets)
              && HeldAs(value, sets.ArrayStoreType)
              && Plain(sets.ElementStoreType, typeMappingSource) is not null)
        {
            // An array: no element in common with the three values.
            holdsOne = sql.Function(
                "arrayoverlap",
                [value, new SqlFragmentExpression($"'{{NaN,Infinity,-Infinity}}'::{sets.ArrayStoreType}", value.Type, value.TypeMapping)],
                nullable: true, argumentsPropagateNullability: [true, false], typeof(bool));
        }

        if (holdsOne is null) return value;

        var message = sql.Add(
            sql.Constant($"{type.Name} holds finite numbers only; ExecuteUpdate would store ", text), Text(value), text);
        return sql.Case([new CaseWhenClause(holdsOne, sql.Convert(message, value.Type, value.TypeMapping))], value);
    }

    /// <summary>
    /// The range, range set or set type <paramref name="value"/> is in SQL: its own CLR type where that is registered,
    /// and otherwise the type its mapping stores, as for a type of the consumer's own that a value converter turns into
    /// a <c>Float64Range</c> (#867). That is not the converter's provider type, which EF Core composes with the
    /// mapping's own (<c>Interval</c> to <c>NpgsqlRange&lt;double&gt;</c>), but the type the library's mapping is for,
    /// <see cref="IStoreTextMapping{T}"/>, where the converter goes through it. A type neither is comes back as the value's
    /// own.
    /// </summary>
    internal static Type RegisteredType(SqlExpression value)
    {
        if (Registered(value.Type)) return value.Type;
        var stored = StoredType(value.TypeMapping);
        return stored is not null && PassesThrough(value.TypeMapping!.Converter, stored) ? stored : value.Type;
    }

    /// <summary>
    /// The registered range, range set or set type the library's mapping <paramref name="mapping"/> is for
    /// (<see cref="IStoreTextMapping{T}"/>); <see langword="null"/> for any other mapping.
    /// </summary>
    internal static Type? StoredType(RelationalTypeMapping? mapping)
    {
        var stored = mapping?.GetType().GetInterfaces()
                            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IStoreTextMapping<>))
                            ?.GetGenericArguments()[0];
        return stored is not null && Registered(stored) ? stored : null;
    }

    private static bool Registered(Type type)
        => RangeTypeRegistry.TryGetByClrType(type, out _, out _) || SetTypeRegistry.TryGetByClrType(type, out _);

    /// <summary>
    /// Whether <paramref name="converter"/> is EF Core's composition of a consumer's converter to
    /// <paramref name="stored"/> with the library mapping's own, <c>TModel -&gt; Float64Range -&gt; NpgsqlRange&lt;double&gt;</c>.
    /// </summary>
    /// <remarks>
    /// The library's mapping also serves a converter straight to Npgsql's <c>NpgsqlRange&lt;double&gt;</c> on a
    /// <c>float8range</c> column; that type never passes through a <c>Float64Range</c>, loads a <c>NaN</c>, and is not the
    /// library's to refuse (#883). The composed type is internal to EF Core (EF1001), so it is recognized by its name,
    /// and its middle type argument read, without naming it in code.
    /// </remarks>
    internal static bool PassesThrough(Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter? converter, Type stored)
        => IsComposed(converter) && converter!.GetType().GetGenericArguments() is [_, var middle, _] && middle == stored;

    /// <summary>Whether EF Core built <paramref name="converter"/> from a property's converter and its mapping's own.</summary>
    internal static bool IsComposed(Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter? converter)
        => converter?.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition().FullName == ComposedConverter;

    /// <summary>The converter EF Core builds when it composes a property's converter with its mapping's own.</summary>
    private const string ComposedConverter = "Microsoft.EntityFrameworkCore.Storage.ValueConversion.Internal.CompositeValueConverter`3";

    /// <summary>Whether <paramref name="value"/> is held as <paramref name="storeType"/>; one without a mapping is taken to be.</summary>
    internal static bool HeldAs(SqlExpression value, string storeType)
        => value.TypeMapping?.StoreType is not { } held || string.Equals(held, storeType, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>abs(x) &gt;= 'Infinity'</c>: true for both infinities and for <c>NaN</c>, which sorts above them.</summary>
    private static SqlExpression NotFinite(SqlExpression value, RelationalTypeMapping plain, ISqlExpressionFactory sql)
        => sql.GreaterThanOrEqual(
            sql.Function("abs", [value], nullable: true, argumentsPropagateNullability: [true], plain.ClrType, plain),
            new SqlFragmentExpression($"'Infinity'::{plain.StoreType}", plain.ClrType, plain));

    /// <summary>The message and the value, cast to the value's type: the cast fails and carries both.</summary>
    /// <remarks>
    /// <c>concat</c> rather than <c>message || x::text</c>: Npgsql writes a negative constant behind a conversion as
    /// <c>-2.5::double precision</c>, and a further <c>::text</c> would bind to the <c>2.5</c> alone, which fails as
    /// <c>operator does not exist: - text</c> (#851).
    /// </remarks>
    private static SqlExpression Raise(
        string message, SqlExpression value, RelationalTypeMapping plain, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        var text = typeMappingSource.FindMapping(typeof(string), "text")!;
        var (type, mapping) = (Nullable.GetUnderlyingType(value.Type) ?? value.Type) == plain.ClrType ? (plain.ClrType, plain) : (value.Type, value.TypeMapping ?? plain);
        var both = sql.Function(
            "concat", [sql.Constant(message, text), value], nullable: false, argumentsPropagateNullability: [false, false], typeof(string), text);
        return sql.Convert(both, type, mapping);
    }

    /// <summary>The provider's own mapping for a float element store type, and none for any other.</summary>
    private static RelationalTypeMapping? Plain(string elementStoreType, IRelationalTypeMappingSource typeMappingSource)
        => elementStoreType switch
        {
            "double precision" => typeMappingSource.FindMapping(typeof(double), "double precision"),
            "real"             => typeMappingSource.FindMapping(typeof(float), "real"),
            _                  => null
        };

    private static SqlExpression Bare(SqlExpression expression)
    {
        while (expression is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var operand }) expression = operand;
        return expression;
    }
}
