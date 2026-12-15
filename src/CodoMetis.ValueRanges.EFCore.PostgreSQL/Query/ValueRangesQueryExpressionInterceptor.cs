using CodoMetis.ValueRanges.Core;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Pre-translation rewrites of the query.
/// </summary>
/// <remarks>
/// <para>
/// The rewrite turns the range set operators (<c>|</c>, <c>&amp;</c>,
/// <c>-</c>) into their <c>Union</c> / <c>Intersect</c> / <c>Except</c> method-call equivalents.
/// EF Core translates user-defined operators as plain SQL binary operators without consulting
/// method call translators; the rewrite routes them through
/// <see cref="ValueRangesMethodCallTranslator"/> instead, producing valid multirange SQL. A second
/// rewrite gives a range constant EF Core inlined its union type — see
/// <see cref="RangeVariantConstantRetyper"/>. A third sends a captured collection of value sets or ranges
/// one parameter per element, because neither can be bound as one array parameter — see
/// <see cref="CollectionParameterExpander"/>. A fourth makes <c>CompareTo</c> with a null range on
/// either side answer in SQL as <c>Comparer&lt;T&gt;.Default</c> does — see <see cref="NullOperandCompareToRewriter"/>.
/// A fifth keeps a range set's <c>Contains</c> out of EF Core's own rewrite of <c>Contains</c> on a
/// read-only collection — see <see cref="RangeSetContainsRewriter"/>.
/// </para>
/// <para>
/// A sixth keeps a <c>Compare(x, y)</c> over ranges or sets, an <see cref="IComparer{T}"/>'s and
/// <see cref="RangeLowerBoundComparer{TRange,T}"/>'s among them, out of SQL, where EF Core would read it as
/// the natural order — see <see cref="RangeComparerRewriter"/>.
/// </para>
/// <para>
/// A seventh turns a set built inline from an array, <c>Int32Set.From(new[] { 1, 2 })</c>, which C# 14
/// binds to the span overload, into the set it builds — see <see cref="SpanFromRewriter"/>.
/// </para>
/// <para>
/// An eighth keeps a range set converted to an interface it implements, <c>IReadOnlyList&lt;DateRange&gt;</c>
/// among them, from becoming a cast in SQL — see <see cref="RangeSetConversionRewriter"/>.
/// </para>
/// <para>
/// A ninth answers a part of a temporal value read out of a range, range set or value set at an extreme Npgsql
/// stores as an infinity as memory does — see <see cref="StoredInfinityPartRewriter"/>. It runs here only where the
/// preprocessor that runs it later, <see cref="ValueRangesQueryTranslationPreprocessorFactory"/>, was replaced.
/// </para>
/// <para>
/// The value set refusals — a server-computed <c>Union</c> consumed by an order- or
/// multiplicity-sensitive operation, and <c>ExecuteUpdate</c> writing a value set into a JSON
/// column — are not made here but on the translated SQL, by <see cref="ValueSetSqlGuard"/>: at the
/// LINQ level they can only be recognized by how the query is written, and every pattern list
/// missed a shape that translated to the same SQL.
/// </para>
/// </remarks>
public sealed class ValueRangesQueryExpressionInterceptor : IQueryExpressionInterceptor
{
    /// <inheritdoc />
    public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData)
        => CollectionParameterExpander.Expand(
            RangeVariantConstantRetyper.Instance.Visit(
                NullOperandCompareToRewriter.Instance.Visit(
                    RangeComparerRewriter.Instance.Visit(
                        RangeSetConversionRewriter.Instance.Visit(
                            RangeSetContainsRewriter.Instance.Visit(
                                RangeSetOperatorRewriter.Instance.Visit(SpanFromRewriter.Instance.Visit(Parts(SetElementQueryRewriter.Rewrite(queryExpression), eventData.Context)))))))),
            DefaultCollectionMode(eventData.Context));

    /// <summary>The step <see cref="ValueRangesQueryTranslationPreprocessorFactory"/> runs, where another package replaced that factory.</summary>
    private static Expression Parts(Expression query, DbContext? context)
        => ValueRangesQueryTranslationPreprocessorFactory.RunsIn(context) ? query : StoredInfinityPartRewriter.Rewrite(query);

    private static ParameterTranslationMode DefaultCollectionMode(DbContext? context)
        => context is null
               ? ParameterTranslationMode.Parameter
               : RelationalOptionsExtension.Extract(context.GetService<IDbContextOptions>()).ParameterizedCollectionMode;

    /// <summary>
    /// Binds a captured collection of value sets or ranges one parameter per element —
    /// <c>IN (@p1, @p2, …)</c> — where EF Core would bind it as a single array parameter.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Neither collection can go out as one parameter. A value set is itself a PostgreSQL array, so a
    /// collection of them is an array of arrays (<c>text[][]</c>), which PostgreSQL does not have:
    /// Npgsql refused to write it (<c>InvalidCastException</c>). A collection of ranges reaches Npgsql
    /// as an untyped <c>NpgsqlRange&lt;T&gt;[]</c>, which Npgsql infers as a <em>multirange</em>, so
    /// <c>r.Seats = ANY (@p)</c> failed on the server (<c>42809</c>), and with an
    /// <c>InvalidCastException</c> for the custom <c>timerange</c>, which has no inferred type at all.
    /// Typing that one parameter <c>int4range[]</c> would need Npgsql's internal array mapping, and
    /// still could not name the custom type.
    /// </para>
    /// <para>
    /// EF Core's <see cref="ParameterTranslationMode.MultipleParameters"/> mode binds each element as
    /// its own parameter, through the element's own mapping, which names the store type. So
    /// <c>Contains</c> becomes <c>IN</c> — equality against each — and <c>Any</c> or <c>Count</c> over
    /// the collection read it from <c>VALUES</c>. This is the SQL a constant or inline collection
    /// already produced. Equality of two canonical arrays is set equality, and range equality is the
    /// range <c>==</c> translation, so the answer is the one the same expression gives in memory. A
    /// collection of range sets is left alone: <c>NpgsqlRange&lt;T&gt;[][]</c>
    /// infers as a multirange array, which is what it is.
    /// </para>
    /// <para>
    /// Both collections are switched wherever they are used. Until 10.0.0 a range collection was
    /// switched only when a <c>Contains</c> in the query read it, because <c>Contains</c> is what had
    /// failed: on its own, <c>Any</c> or <c>Count</c> over it ran, as <c>unnest</c> of the parameter
    /// Npgsql had typed as a multirange — which merged overlapping and adjacent ranges and dropped
    /// empty ones, so <c>Count(w =&gt; w.Overlaps(c))</c> over <c>[1,5]</c> and <c>[3,8]</c> was 1
    /// where memory says 2, without an error (issue #76). Read from <c>VALUES</c> the list is the
    /// list. An empty collection then reads no rows (<see cref="EmptyCollectionRewriter"/>).
    /// </para>
    /// <para>
    /// Only a collection that would have gone out as one array parameter is changed. A context
    /// configured with <see cref="ParameterTranslationMode.Constant"/> or
    /// <see cref="ParameterTranslationMode.MultipleParameters"/>, and a collection wrapped in
    /// <see cref="EF.Constant{T}"/>, already translate, so they keep their mode. A collection wrapped
    /// in <see cref="EF.Parameter{T}"/> asks for the one array parameter that cannot be bound, so it is
    /// refused here, with what to write instead.
    /// </para>
    /// <para>
    /// A value set <c>Union</c> computed on the server stays refused under <c>IN</c>: that is decided on
    /// the SQL tree, by <see cref="ValueSetSqlGuard"/>.
    /// </para>
    /// </remarks>
    private sealed class CollectionParameterExpander(ParameterTranslationMode defaultMode) : ExpressionVisitor
    {
        public static Expression Expand(Expression query, ParameterTranslationMode defaultMode)
            => new CollectionParameterExpander(defaultMode).Visit(query);

        protected override Expression VisitExtension(Expression node)
            => node is QueryParameterExpression parameter
               && (parameter.TranslationMode ?? defaultMode) == ParameterTranslationMode.Parameter
               && Element(parameter.Type) is not null
                   ? new QueryParameterExpression(parameter.Name, parameter.Type, ParameterTranslationMode.MultipleParameters)
                   : base.VisitExtension(node);

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            // Every use of either collection as one parameter is wrong: a value set collection cannot be
            // bound, and a range collection binds as a multirange, which is not the list.
            if (EFParameterOf(node) is var (type, isSet)) throw EFParameterRefused(type, isSet);

            return base.VisitMethodCall(node);
        }

        private static InvalidOperationException EFParameterRefused(Type type, bool isSet)
            => new($"A collection of {type.Name} cannot be sent as a single parameter ('EF.Parameter'). "
                 + (isSet
                        ? $"Each {type.Name} is a PostgreSQL array, and PostgreSQL has no array of arrays, so there is "
                        + "no type to bind the collection as. "
                        : "Npgsql would send it as an array it reads as a multirange rather than an array of ranges, "
                        + "which merges overlapping and adjacent ranges and drops empty ones. ")
                 + $"Remove 'EF.Parameter': without it the collection is sent one parameter per {(isSet ? "set" : "range")}, "
                 + "Contains translates to IN (@p1, @p2, …), and Any or Count read it from VALUES.");

        /// <summary>The value set or range type of an <c>EF.Parameter(collection)</c> call.</summary>
        private static (Type Type, bool IsSet)? EFParameterOf(Expression? node)
            => node is MethodCallExpression { Method: { Name: nameof(EF.Parameter), IsGenericMethod: true } method } call
               && method.DeclaringType == typeof(EF)
                   ? Element(call.Type)
                   : null;

        /// <summary>
        /// The registered value set or range type a collection type holds, or <see langword="null"/>.
        /// </summary>
        private static (Type Type, bool IsSet)? Element(Type type)
        {
            var enumerable = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
                                 ? type
                                 : type.GetInterfaces().FirstOrDefault(
                                     i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));

            if (enumerable?.GetGenericArguments()[0] is not { } element) return null;
            if (SetTypeRegistry.TryGetByClrType(element, out _)) return (element, true);

            return RangeTypeRegistry.TryGetByClrType(element, out _, out var isRangeSet) && !isRangeSet
                       ? (element, false)
                       : null;
        }
    }

    /// <summary>
    /// Retypes a range constant that EF Core inlined from the runtime type of its value — the sealed
    /// variant — to the range type itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// EF Core evaluates an expression that depends on nothing in the query — a range built inline,
    /// <c>r.Period == DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1))</c>,
    /// <c>Int32Range.Parse("[1,5]", null)</c> — on the client before translation, and inlines the
    /// result as a constant typed by its value: <c>DateRange.Finite</c>, under a conversion back to
    /// <c>DateRange</c>. No type mapping exists for a variant, and EF Core does not carry the column's
    /// mapping across to an operand of another CLR type, so <c>==</c>, <c>!=</c>, <c>Equals</c> and a
    /// conditional failed with "does not have a type mapping assigned". The method translators
    /// (<c>Contains</c>, <c>Overlaps</c>, …) were unaffected — they type their operands themselves —
    /// and so were a captured variable and <c>EF.Constant</c>, which EF types by the declared type.
    /// </para>
    /// <para>
    /// A factory call that depends on a column never reaches here as a constant; the method call
    /// translator turns it into the range constructor function.
    /// </para>
    /// </remarks>
    private sealed class RangeVariantConstantRetyper : ExpressionVisitor
    {
        public static readonly RangeVariantConstantRetyper Instance = new();

        protected override Expression VisitConstant(ConstantExpression node)
            => node.Value is not null
               && node.Type.IsSealed
               && node.Type.BaseType is { IsAbstract: true } union
               && RangeTypeRegistry.TryGetByClrType(union, out _, out var isSet) && !isSet
                   ? Expression.Constant(node.Value, union)
                   : node;
    }

    /// <summary>
    /// Gives a range or multirange <c>a.CompareTo(b)</c> compared with a number the answer
    /// <see cref="Comparer{T}.Default"/> gives when <c>a</c> or <c>b</c> is <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// EF Core rewrites <c>a.CompareTo(b) &gt; 0</c> to <c>a &gt; b</c>, and likewise <c>== 1</c>,
    /// <c>&gt;= 1</c>, <c>&gt; -1</c>, <c>!= -1</c> and the other forms whose answer it can read off
    /// the three results. In SQL, <c>a &gt; NULL</c> is <c>NULL</c>, so a null operand returned no
    /// rows for any of them where memory, in which <c>null</c> sorts first, returns every row for
    /// <c>&gt; 0</c> (#220, #256). A NULL column has no answer in memory at all: the call throws.
    /// The order here is <see cref="Comparer{T}.Default"/>'s (#261): two nulls compare equal, a null
    /// before any range.
    /// </para>
    /// <para>
    /// So the comparison <c>a.CompareTo(b) op k</c> is split by nullness, each case decided as
    /// <see cref="Comparer{T}.Default"/> decides it: both null, <c>0 op k</c>; only <c>a</c>,
    /// <c>-1 op k</c>; only <c>b</c>, <c>1 op k</c>; neither, the comparison itself, which EF Core still
    /// turns into the btree operator. <c>CompareTo</c> answers -1, 0 or 1, so the three constants are
    /// exact for any <c>k</c>. The null tests are reference comparisons, since a range record's
    /// <c>==</c> is value equality; a constant's is decided here, and EF Core folds a parameter's by
    /// its value and a non-nullable column's away, so the SQL for two non-null operands is the bare
    /// operator.
    /// </para>
    /// </remarks>
    private sealed class NullOperandCompareToRewriter : ExpressionVisitor
    {
        public static readonly NullOperandCompareToRewriter Instance = new();

        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (!IsComparison(node.NodeType)) return base.VisitBinary(node);

            var (call, onLeft) = (CompareToCall(node.Left), CompareToCall(node.Right)) switch
                                 {
                                     ({ } left, _)  => (left, true),
                                     (_, { } right) => (right, false),
                                     _              => (null, false)
                                 };

            if (call is null) return base.VisitBinary(node);

            var receiver = Visit(call.Object)!;
            var operand  = Visit(call.Arguments[0]);
            var other    = Visit(onLeft ? node.Right : node.Left);

            Expression Compare(Expression result)
                => onLeft
                       ? Expression.MakeBinary(node.NodeType, result, other)
                       : Expression.MakeBinary(node.NodeType, other, result);

            var comparison = Compare(call.Update(receiver, [operand]));

            var receiverNull = IsNull(receiver);
            var operandNull  = IsNull(operand);

            // Comparer<T>.Default: (null, null) is 0, (null, x) is -1, (x, null) is 1.
            return Or(Or(And(And(receiverNull, operandNull), Decide(Compare(Expression.Constant(0)))),
                         And(And(receiverNull, Not(operandNull)), Decide(Compare(Expression.Constant(-1))))),
                      Or(And(And(Not(receiverNull), operandNull), Decide(Compare(Expression.Constant(1)))),
                         And(And(Not(receiverNull), Not(operandNull)), comparison)));
        }

        /// <summary>
        /// A <c>CompareTo</c> that is not compared with a number — projected, ordered by, added to —
        /// answers the number itself. EF Core writes it as <c>CASE WHEN a = b THEN 0 WHEN a &gt; b THEN 1
        /// WHEN a &lt; b THEN -1 END</c>, which is <c>NULL</c> for a null operand, and reading that NULL into
        /// an <see cref="int"/> threw where memory answers 1 (#253). So it becomes the same split by
        /// nullness as a comparison, as one conditional: EF Core writes that as one <c>CASE</c>, and the
        /// branches a constant or a non-nullable column rules out fold away.
        /// </summary>
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (CompareToCall(node) is not { } call) return base.VisitMethodCall(node);

            var receiver = Visit(call.Object)!;
            var operand  = Visit(call.Arguments[0]);
            var compared = call.Update(receiver, [operand]);

            var receiverNull = IsNull(receiver);
            var operandNull  = IsNull(operand);

            // Comparer<T>.Default: (null, null) is 0, (null, x) is -1, (x, null) is 1.
            return Choose(receiverNull,
                          Choose(operandNull, Expression.Constant(0), Expression.Constant(-1)),
                          Choose(operandNull, Expression.Constant(1), compared));
        }

        private static Expression Choose(Expression test, Expression whenTrue, Expression whenFalse)
            => test is ConstantExpression { Value: bool value }
                   ? value ? whenTrue : whenFalse
                   : Expression.Condition(test, whenTrue, whenFalse);

        private static bool IsComparison(ExpressionType type)
            => type is ExpressionType.Equal or ExpressionType.NotEqual
                    or ExpressionType.LessThan or ExpressionType.LessThanOrEqual
                    or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual;

        private static MethodCallExpression? CompareToCall(Expression expression)
            => expression is MethodCallExpression
               {
                   Method: { Name: nameof(IComparable<int>.CompareTo), IsStatic: false, DeclaringType: { } declaringType } method,
                   Object: not null,
                   Arguments: [{ Type.IsValueType: false } argument]
               } call
               && method.ReturnType == typeof(int)
               && argument.Type != typeof(object)
               && RangeTypeRegistry.TryGetByClrType(declaringType, out _, out _)
                   ? call
                   : null;

        private static Expression IsNull(Expression expression)
            => expression is ConstantExpression constant
                   ? Expression.Constant(constant.Value is null)
                   : Expression.ReferenceEqual(expression, Expression.Constant(null, expression.Type));

        // A comparison of two constants (-1 op 0) is decided now; one with a parameter or a column
        // as the number is left for EF Core.
        private static Expression Decide(Expression comparison)
            => comparison is BinaryExpression { Left: ConstantExpression, Right: ConstantExpression }
                   ? Expression.Constant(Expression.Lambda<Func<bool>>(comparison).Compile(preferInterpretation: true)())
                   : comparison;

        private static Expression Not(Expression expression)
            => expression is ConstantExpression { Value: bool value } ? Expression.Constant(!value) : Expression.Not(expression);

        private static Expression And(Expression left, Expression right)
            => (left, right) switch
               {
                   (ConstantExpression { Value: false }, _) or (_, ConstantExpression { Value: false }) => Expression.Constant(false),
                   (ConstantExpression { Value: true }, _) => right,
                   (_, ConstantExpression { Value: true }) => left,
                   _                                       => Expression.AndAlso(left, right)
               };

        private static Expression Or(Expression left, Expression right)
            => (left, right) switch
               {
                   (ConstantExpression { Value: true }, _) or (_, ConstantExpression { Value: true }) => Expression.Constant(true),
                   (ConstantExpression { Value: false }, _) => right,
                   (_, ConstantExpression { Value: false }) => left,
                   _                                        => Expression.OrElse(left, right)
               };
    }

    /// <summary>
    /// Turns <c>set.Contains(x)</c> on a range set into the static
    /// <see cref="RangeSetContains"/> call that stands for it.
    /// </summary>
    /// <remarks>
    /// EF Core 11 (and an EF Core 10 patch, dotnet/efcore#37081) rewrites every method named
    /// <c>Contains</c> on an <see cref="IReadOnlyCollection{T}"/> into <c>Queryable.Contains</c> over
    /// the element type before translation. A range set is a read-only list of
    /// its ranges, so <c>Contains(T)</c>, <c>Contains(IRange&lt;T&gt;)</c> and <c>Contains(set)</c>
    /// all matched, and the two whose operand is not a range failed inside EF Core with an
    /// <see cref="ArgumentException"/> before any translator ran (#287). The static form has a
    /// declaring type that is not a collection, which EF Core's rewrite does not touch;
    /// <see cref="ValueRangesMethodCallTranslator"/> translates it to <c>@&gt;</c> as before.
    /// <para>
    /// A set member can be called on a value whose type is a set interface: a captured
    /// <c>IRangeSet&lt;DateRange, DateOnly&gt;</c>, or a column cast to one (#578). The member is then
    /// the interface's, which <see cref="RangeTypeRegistry.TryGetBySetMember"/> resolves to the set type,
    /// but the receiver is not of that type, and the static form takes the set type: handed over as it
    /// was, <c>Expression.Call</c> threw an <see cref="ArgumentException"/> for every <c>Contains</c> on
    /// such a value. So the receiver of every set member is given the set type first, which is the form
    /// code generic over the set already produces: a cast to the interface is taken off, and any other
    /// receiver is converted. The other members then translate as they do on the set type, where a cast
    /// column failed translation or left a final projection to run in memory.
    /// </para>
    /// </remarks>
    private sealed class RangeSetContainsRewriter : ExpressionVisitor
    {
        public static readonly RangeSetContainsRewriter Instance = new();

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Object is not { } set || !RangeTypeRegistry.TryGetBySetMember(node.Method.DeclaringType, out var definition))
                return base.VisitMethodCall(node);

            var receiver  = OfSetType(Visit(set), definition.RangeSetClrType);
            var arguments = Visit(node.Arguments);

            return arguments is [var operand] && RangeSetContains.Equivalent(node.Method) is { } equivalent
                       ? Expression.Call(equivalent, receiver, operand)
                       : node.Update(receiver, arguments);
        }

        /// <summary><paramref name="receiver"/> typed as the set type its member belongs to.</summary>
        private static Expression OfSetType(Expression receiver, Type setType)
        {
            // (IRangeSet<DateRange, DateOnly>)b.BlockedDays: the cast only hid the set type.
            while (receiver is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs, Operand: var inner }
                && setType.IsAssignableFrom(inner.Type))
                receiver = inner;

            return setType.IsAssignableFrom(receiver.Type) ? receiver : Expression.Convert(receiver, setType);
        }
    }

    /// <summary>
    /// Runs the conversion of a range set to an interface it implements in memory, where EF Core made it a
    /// cast PostgreSQL refuses (#585).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A final <c>Select</c> of <c>(IReadOnlyList&lt;DateRange&gt;)r.BlockedDays</c>, or of a DTO member
    /// declared <c>IEnumerable&lt;DateRange&gt;</c>, for which the compiler writes the conversion, failed on the
    /// server with <c>42846</c>: EF Core cast the column to the array type Npgsql maps a list of ranges to.
    /// The conversion becomes <see cref="RangeSetAsInterface.InMemory{TSet,TInterface}"/>, so the column is
    /// read as the set, and the set is the list.
    /// </para>
    /// <para>
    /// A member read through the conversion is the set's own member where the set implements it publicly:
    /// <c>((IReadOnlyCollection&lt;DateRange&gt;)r.BlockedDays).Count</c> is <c>r.BlockedDays.Count</c>, which
    /// runs as SQL, and the indexer is the set's indexer. A conversion handed to a method as an argument is
    /// left to that method's translator, which reads its operand through it.
    /// </para>
    /// </remarks>
    private sealed class RangeSetConversionRewriter : ExpressionVisitor
    {
        public static readonly RangeSetConversionRewriter Instance = new();

        protected override Expression VisitUnary(UnaryExpression node)
            => SetConvertedToInterface(node) is { } set
                   ? RangeSetAsInterface.Of(Visit(set), node.Type)
                   : base.VisitUnary(node);

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node is not { Expression: UnaryExpression conversion, Member: PropertyInfo { GetMethod: { } getter } }
             || SetConvertedToInterface(conversion) is not { } set)
                return base.VisitMember(node);

            return Implementation(set.Type, getter) is { } own
                && set.Type.GetProperties().FirstOrDefault(property => property.GetMethod == own) is { } property
                       ? Expression.Property(Visit(set), property)
                       : node.Update(Keep(conversion));
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var arguments = node.Arguments.Select(Keep).ToList();

            if (node.Object is UnaryExpression conversion && SetConvertedToInterface(conversion) is { } set)
                return Implementation(set.Type, node.Method) is { } own
                           ? Expression.Call(Visit(set), own, arguments)
                           : node.Update(Keep(conversion), arguments);

            return node.Update(Visit(node.Object), arguments);
        }

        /// <summary>A conversion of a set left as it is, with its operand visited; anything else visited.</summary>
        private Expression Keep(Expression expression)
            => expression is UnaryExpression conversion && SetConvertedToInterface(conversion) is { } set
                   ? conversion.Update(Visit(set))
                   : Visit(expression);

        /// <summary>The range set a conversion to an interface it implements converts, or <see langword="null"/>.</summary>
        private static Expression? SetConvertedToInterface(UnaryExpression node)
            => node is { NodeType: ExpressionType.Convert or ExpressionType.TypeAs, Type.IsInterface: true, Operand: var set }
               && RangeTypeRegistry.TryGetByClrType(set.Type, out _, out var isSet) && isSet
               && node.Type.IsAssignableFrom(set.Type)
                   ? set
                   : null;

        /// <summary>The set type's public instance method that implements an interface method, or <see langword="null"/>.</summary>
        private static MethodInfo? Implementation(Type setType, MethodInfo method)
        {
            if (method.DeclaringType is not { IsInterface: true } declaringType || !declaringType.IsAssignableFrom(setType)) return null;

            var map   = setType.GetInterfaceMap(declaringType);
            var index = Array.IndexOf(map.InterfaceMethods, method);

            return index >= 0 && map.TargetMethods[index] is { IsPublic: true, IsStatic: false } target ? target : null;
        }
    }

    /// <summary>
    /// Turns <c>comparer.Compare(x, y)</c> or a static <c>Compare(x, y)</c> over a range, a range set or a
    /// value set into <see cref="RangeComparerCall.RunInMemory{TComparer,T}"/>, which EF Core cannot
    /// translate: a filter or an ordering then fails translation, and a final projection runs the call in
    /// memory (#385).
    /// </summary>
    /// <remarks>
    /// <para>
    /// EF Core translates any method named <c>Compare</c> with two operands as the natural comparison of
    /// the operands, whatever the comparer (dotnet/efcore#39402). For a range that is the range order, the
    /// one <c>CompareTo</c> runs in. <see cref="RangeLowerBoundComparer{TRange,T}"/> orders by the lower
    /// bound alone, so <c>[2026-03-01,)</c> and <c>[2026-03-01,2026-03-03]</c> compare equal to
    /// <c>[2026-03-01,2026-03-10]</c> in memory and as 1 and -1 in SQL, and
    /// <c>Where(… Compare(r.Period, p) == 0)</c> selected one row of the three without an error.
    /// </para>
    /// <para>
    /// By the time a query compiles, the comparer is a query parameter. Typed as
    /// <see cref="IComparer{T}"/>, as a set type's <c>LowerBoundComparer</c> is, its value is
    /// unknown, and one compiled query serves every comparer the same code passes. So every comparer over a
    /// range or set type is kept out of SQL, <see cref="Comparer{T}.Default"/> included: <c>CompareTo</c>
    /// is the call that runs in SQL in the range order.
    /// </para>
    /// <para>
    /// The operands decide, not the type <c>Compare</c> declares. A comparer declared over
    /// <see cref="Core.IRange{T}"/>, the non-generic <see cref="System.Collections.IComparer"/> (which
    /// <see cref="Comparer{T}.Create"/> is, held as one) and a comparer of value sets each declare a type
    /// <see cref="RangeTypeRegistry"/> does not hold, and each still compared in the range order in SQL
    /// (#452). So a call is rewritten when either operand, under the conversions to the declared type, is a
    /// range, a range set or a value set.
    /// </para>
    /// <para>
    /// Nor does the declaring type decide whether a call is rewritten, or which method runs. EF Core
    /// translates every <c>int Compare(T, T)</c>, static or not, a comparer's or not, and a class may
    /// implement <see cref="IComparer{T}.Compare"/> explicitly and differently from its public
    /// <c>Compare</c>. Calling <see cref="IComparer{T}.Compare"/> in place of the method the code called
    /// answered the explicit implementation's 0 where memory answered 1, and a <c>Compare</c> on a class
    /// that is no comparer, or a static one, was not rewritten and ran in SQL in the range order (#464). So
    /// <see cref="RangeComparerCall.Of"/> runs the call as written.
    /// </para>
    /// </remarks>
    private sealed class RangeComparerRewriter : ExpressionVisitor
    {
        public static readonly RangeComparerRewriter Instance = new();

        protected override Expression VisitMethodCall(MethodCallExpression node)
            => node is { Method: { Name: nameof(IComparer<>.Compare) } method, Arguments: [var x, var y] }
               && method.ReturnType == typeof(int)
               && method.GetParameters() is [{ ParameterType: var compared }, { ParameterType: var other }]
               && compared == other
               && (IsRangeOrSet(x) || IsRangeOrSet(y))
                   ? RangeComparerCall.Of(method, node.Object is { } comparer ? Visit(comparer) : null, Visit(x), Visit(y))
                   : base.VisitMethodCall(node);

        // The operand and every conversion it passes through on its way to the declared parameter type:
        // a column converted to IRange<T>, object or IComparable is still a range.
        private static bool IsRangeOrSet(Expression operand)
        {
            while (!IsRangeOrSetType(operand.Type))
            {
                if (operand is not UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } conversion)
                    return false;

                operand = conversion.Operand;
            }

            return true;
        }

        // A sealed variant is a range through its union.
        private static bool IsRangeOrSetType(Type type)
        {
            for (var current = Nullable.GetUnderlyingType(type) ?? type; current is not null; current = current.BaseType)
                if (RangeTypeRegistry.TryGetByClrType(current, out _, out _) || SetTypeRegistry.TryGetByClrType(current, out _))
                    return true;

            return false;
        }
    }

    /// <summary>
    /// Turns <c>XSet.From(new[] { … })</c>, which C# 14 binds to <c>From(params ReadOnlySpan&lt;T&gt;)</c>,
    /// into the set it builds (#583).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="ArraySpanConversionFilterPlugin"/> keeps EF Core from evaluating the span conversion,
    /// which its LINQ interpreter cannot run, so the call reaches here with the array under it as EF Core
    /// left it. An array of constants is built into the set now, through <c>From(IEnumerable&lt;T&gt;)</c>,
    /// and inlined as a constant, which is what EF Core does with <c>XSet.Parse("{1,2}", null)</c>. An
    /// array that reads a column is handed to the <see cref="IEnumerable{T}"/> overload and left to the
    /// rest of the query, where a final projection runs it.
    /// </para>
    /// <para>
    /// An array of captured variables cannot be built here: their values are bound when the query runs,
    /// and this rewrite runs once, when it compiles. EF Core would have evaluated the whole call as one
    /// parameter and failed in the interpreter, so it is refused, with the two spellings that evaluate.
    /// </para>
    /// </remarks>
    private sealed class SpanFromRewriter : ExpressionVisitor
    {
        public static readonly SpanFromRewriter Instance = new();

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node is not { Object: null, Method: { Name: "From", DeclaringType: { } setType }, Arguments: [MethodCallExpression conversion] }
             || !ArraySpanConversionFilterPlugin.IsArrayToSpan(conversion)
             || !IsSetType(setType)
             || EnumerableFrom(setType, conversion.Arguments[0].Type.GetElementType()!) is not { } enumerableFrom)
                return base.VisitMethodCall(node);

            var array = Visit(conversion.Arguments[0]);
            var call  = Expression.Call(enumerableFrom, Expression.Convert(array, enumerableFrom.GetParameters()[0].ParameterType));

            return ReadsOf(array) switch
                   {
                       Reads.Nothing => Expression.Constant(
                           Expression.Lambda<Func<object>>(Expression.Convert(call, typeof(object))).Compile(preferInterpretation: true)(),
                           node.Type),
                       Reads.ParametersOnly => throw CapturedRefused(setType, array.Type.GetElementType()!),
                       _                    => call
                   };
        }

        private static bool IsSetType(Type type)
            => SetTypeRegistry.TryGetByClrType(type, out _)
               || (RangeTypeRegistry.TryGetByClrType(type, out _, out var isSet) && isSet);

        private static MethodInfo? EnumerableFrom(Type setType, Type element)
            => setType.GetMethod("From", BindingFlags.Public | BindingFlags.Static, [typeof(IEnumerable<>).MakeGenericType(element)]);

        private static InvalidOperationException CapturedRefused(Type setType, Type element)
            => new($"'{setType.Name}.From(new[] {{ … }})' over captured variables cannot be evaluated in a query: since C# 14 it "
                 + $"calls 'From(ReadOnlySpan<{element.Name}>)', and EF Core evaluates query parameters with an interpreter that "
                 + $"cannot create a span. Build the set before the query and capture it, or pass the array as "
                 + $"'IEnumerable<{element.Name}>' (a list, or '(IEnumerable<{element.Name}>)new[] {{ … }}').");

        private enum Reads { Nothing, ParametersOnly, Query }

        /// <summary>What an array expression reads: nothing, only query parameters, or the query itself.</summary>
        private static Reads ReadsOf(Expression array)
        {
            var visitor = new ReadsVisitor();
            visitor.Visit(array);

            return visitor.Query ? Reads.Query : visitor.Parameters ? Reads.ParametersOnly : Reads.Nothing;
        }

        private sealed class ReadsVisitor : ExpressionVisitor
        {
            public bool Parameters { get; private set; }
            public bool Query { get; private set; }

            protected override Expression VisitParameter(ParameterExpression node)
            {
                Query = true;
                return node;
            }

            protected override Expression VisitExtension(Expression node)
            {
                if (node is QueryParameterExpression) Parameters = true;
                else Query = true;

                return node;
            }
        }
    }

    private sealed class RangeSetOperatorRewriter : ExpressionVisitor
    {
        public static readonly RangeSetOperatorRewriter Instance = new();

        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (node.Method is { DeclaringType: { } declaringType } operatorMethod
             && RangeTypeRegistry.TryGetByClrType(declaringType, out _, out var isSet) && isSet
             && OperatorEquivalent(operatorMethod.Name) is { } methodName)
            {
                // Both Union/Intersect/Except overloads (range and set operand) exist;
                // the operator's second parameter type picks the matching one.
                var equivalent = declaringType.GetMethod(
                    methodName, [operatorMethod.GetParameters()[1].ParameterType])!;

                return Expression.Call(Visit(node.Left), equivalent, Visit(node.Right));
            }

            return base.VisitBinary(node);
        }

        private static string? OperatorEquivalent(string operatorMethodName)
            => operatorMethodName switch
               {
                   "op_BitwiseOr"   => nameof(IRangeSetOperations<>.Union),
                   "op_BitwiseAnd"  => nameof(IRangeSetOperations<>.Intersect),
                   "op_Subtraction" => nameof(IRangeSetOperations<>.Except),
                   _                => null
               };
    }
}