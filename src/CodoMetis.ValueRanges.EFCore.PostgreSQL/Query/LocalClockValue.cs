using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

// AT TIME ZONE is Npgsql's own node, and internal (EF1001).
#pragma warning disable EF1001

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Hands a value of both kinds of timestamp, <c>r.Open.LowerBound() ?? r.CreatedAt</c>, as 11.0.0 did to the members of
/// <see cref="DateTime"/> that read a clock time as local time (#1139).
/// </summary>
/// <remarks>
/// <para>
/// The value comes back as one <c>timestamptz</c>, whose <see cref="DateTime.Kind"/> is <see cref="DateTimeKind.Utc"/> for every row, so a clock
/// time in it no longer says that it is one. <see cref="TimestampAtUtc"/> converts it in UTC, which keeps its ticks, and
/// that is right for all that reads the ticks. <c>ToFileTime()</c>, <c>ToUniversalTime()</c>, the conversion to <see cref="DateTimeOffset"/> and
/// <see cref="TimeZoneInfo"/>'s methods take a clock time for local time instead, and <c>ToLocalTime()</c> gives one. PostgreSQL's own conversion in the session's time
/// zone is that where the session and the process share one, so these members are given the value converted so.
/// </para>
/// <para>
/// Only what brings both kinds together is: the SQL of any other value is the same with and without the call of
/// <see cref="Of{T}"/>, which is taken out of the finished statement (<see cref="Remove"/>).
/// </para>
/// </remarks>
internal static class LocalClockValue
{
    /// <summary>The function a marked value is until <see cref="Remove"/> takes it out. PostgreSQL has none, so it fails closed.</summary>
    public const string Placeholder = "valueranges_local_clock_value_without_sql_guard";

    /// <summary>What <see cref="Placeholder"/> is for <c>ToLocalTime()</c>, whose cast EF Core drops from a value declared as a clock time.</summary>
    public const string LocalTimePlaceholder = "valueranges_local_time_without_sql_guard";

    /// <summary>Stands for <paramref name="value"/> in a query, for <see cref="Translator"/>.</summary>
    public static T Of<T>(T value) => value;

    /// <summary><see cref="Of{T}"/> for <c>ToLocalTime()</c>.</summary>
    public static T ForLocalTime<T>(T value) => value;

    /// <summary>
    /// Stands for <paramref name="value"/> as a nullable, where <see cref="DatePartInMemory"/> reads it. Npgsql types what is read of a <see cref="DateTimeOffset"/>,
    /// <c>x.At.DateTime</c>, as one, and EF Core casts that to a <c>DateTime?</c> as a <c>timestamptz</c>, in the session's time zone (#1139).
    /// </summary>
    public static T? AsNullable<T>(T value) where T : struct => value;

    private static readonly MethodInfo AsNullableMethod = typeof(LocalClockValue).GetMethod(nameof(AsNullable))!;

    /// <summary>The call of <see cref="AsNullable{T}"/> for <paramref name="value"/>.</summary>
    public static Expression ReadAsNullable(Expression value) => Expression.Call(AsNullableMethod.MakeGenericMethod(value.Type), value);

    /// <summary>
    /// The function a <see cref="DateTimeOffset"/> is whose text is asked, until <see cref="Remove"/> takes it out. That text has an offset in .NET too. Npgsql types the
    /// <c>UtcDateTime</c> of one, whose text has none, as a <see cref="DateTimeOffset"/> as well, so nothing else tells the two apart (#1139).
    /// </summary>
    public const string OffsetPlaceholder = "valueranges_offset_of_a_text_without_sql_guard";

    /// <summary>Stands for <paramref name="value"/>, a <see cref="DateTimeOffset"/> whose text is asked, for <see cref="Translator"/>.</summary>
    public static T WithItsOffset<T>(T value) => value;

    private static readonly MethodInfo WithItsOffsetMethod = typeof(LocalClockValue).GetMethod(nameof(WithItsOffset))!;

    private static readonly MethodInfo OfMethod = typeof(LocalClockValue).GetMethod(nameof(Of))!;

    /// <summary>What <see cref="Placeholder"/> is for <c>((DateTimeOffset)x).UtcDateTime</c>, the moment a clock time is as local time.</summary>
    public const string MomentPlaceholder = "valueranges_local_moment_without_sql_guard";

    /// <summary>What <see cref="Placeholder"/> is for <c>((DateTimeOffset)x).UtcDateTime</c> whose <c>Kind</c> is set or whose text is asked.</summary>
    public const string MomentItselfPlaceholder = "valueranges_local_moment_itself_without_sql_guard";

    /// <summary><see cref="Of{T}"/> for <c>((DateTimeOffset)x).UtcDateTime</c>.</summary>
    public static T AsAMoment<T>(T value) => value;

    private static readonly MethodInfo AsAMomentMethod = typeof(LocalClockValue).GetMethod(nameof(AsAMoment))!;

    /// <summary><see cref="AsAMoment{T}"/> where 11.0.0 converted the pair in the session's time zone: <c>SpecifyKind()</c> and <c>ToString()</c>. Every other question it converted in UTC.</summary>
    public static T AsTheMomentItself<T>(T value) => value;

    private static readonly MethodInfo AsTheMomentItselfMethod = typeof(LocalClockValue).GetMethod(nameof(AsTheMomentItself))!;

    /// <summary>Whether <paramref name="expression"/> is the mark of a value whose moment itself is asked.</summary>
    public static bool IsTheMomentItself(Expression expression) => expression is SqlFunctionExpression { Name: MomentItselfPlaceholder };

    /// <summary>Whether <paramref name="expression"/> is the mark of a value whose moment is asked.</summary>
    public static bool IsAMoment(Expression expression) => expression is SqlFunctionExpression { Name: MomentPlaceholder or MomentItselfPlaceholder };

    private static readonly MethodInfo ForLocalTimeMethod = typeof(LocalClockValue).GetMethod(nameof(ForLocalTime))!;

    /// <summary><paramref name="query"/> with the values those members read marked, where it asks a type of this library something.</summary>
    public static Expression Mark(Expression query)
    {
        var library = new LibrarySearch();
        library.Visit(query);
        if (!library.Found) return query;
        var choices = ProjectedChoices.In(query);
        return new Marker(choices, choices.OfATextIn(query)).Visit(query)!;
    }

    /// <summary>The <see cref="DateTime"/> or <see cref="DateTimeOffset"/> <paramref name="node"/> writes as a text, by <c>ToString()</c>.</summary>
    private static Expression? OfAText(Expression node)
        => (node switch
           {
               MethodCallExpression { Method.Name: nameof(ToString), Object: { } value, Arguments.Count: 0 } => value,
               _ => null
           }) is { } written && ((System.Nullable.GetUnderlyingType(written.Type) ?? written.Type) is var type) && (type == typeof(DateTime) || type == typeof(DateTimeOffset)) ? written : null;

    private static bool IsTimestamp(Type type) => (System.Nullable.GetUnderlyingType(type) ?? type) is var of && (of == typeof(DateTime) || of == typeof(DateTimeOffset));

    /// <summary>The values <paramref name="node"/> puts together with a text, <c>"at " + x</c> or <c>string.Format("{0}", x)</c>, each converted to an object.</summary>
    private static IEnumerable<UnaryExpression> PutIntoAText(Expression node)
        => (node switch
           {
               BinaryExpression { NodeType: ExpressionType.Add } sum when sum.Type == typeof(string)         => [sum.Left, sum.Right],
               MethodCallExpression { Method.DeclaringType: var type } call when type == typeof(string)       => call.Arguments.SelectMany(argument => argument is NewArrayExpression array ? array.Expressions : (IEnumerable<Expression>)[argument]),
               _                                                                                              => (IEnumerable<Expression>)[]
           }).OfType<UnaryExpression>().Where(put => put.NodeType == ExpressionType.Convert && put.Type == typeof(object));

    /// <summary><paramref name="statement"/> without the marks.</summary>
    public static Expression Remove(Expression statement) => new Remover().Visit(statement)!;

    /// <summary>What <paramref name="expression"/> marks, or <see langword="null"/> where it is no mark.</summary>
    public static SqlExpression? In(Expression? expression)
        => expression is SqlFunctionExpression { Name: Placeholder or LocalTimePlaceholder or MomentPlaceholder or MomentItselfPlaceholder, Arguments: [var value] } ? value : null;

    /// <summary>Whether <paramref name="expression"/> is a <see cref="DateTimeOffset"/> whose own text is asked (<see cref="OffsetPlaceholder"/>).</summary>
    public static bool KeepsItsOffset(Expression? expression) => expression is SqlFunctionExpression { Name: OffsetPlaceholder };

    /// <summary>Whether <paramref name="expression"/> is the mark of a value that <c>ToLocalTime()</c> reads.</summary>
    public static bool IsLocalTime(Expression expression) => expression is SqlFunctionExpression { Name: LocalTimePlaceholder };

    /// <summary>What <paramref name="expression"/> marks in a query, or itself.</summary>
    public static Expression Unmarked(Expression expression)
        => expression is MethodCallExpression { Method: { IsGenericMethod: true } method, Arguments: [var value] } && (method.GetGenericMethodDefinition() == OfMethod || method.GetGenericMethodDefinition() == ForLocalTimeMethod || method.GetGenericMethodDefinition() == AsAMomentMethod || method.GetGenericMethodDefinition() == AsTheMomentItselfMethod) ? value : expression;

    /// <summary>What <paramref name="expression"/> marks for <c>ToLocalTime()</c>, or itself.</summary>
    public static Expression WithoutLocalTime(Expression expression)
        => expression is MethodCallExpression { Method: { IsGenericMethod: true } method, Arguments: [var value] } && method.GetGenericMethodDefinition() == ForLocalTimeMethod ? value : expression;

    private sealed class Marker(ProjectedChoices choices, bool texts) : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.Name == nameof(DateTime.SpecifyKind) && node.Arguments.Count > 0) _ofTheMoment.Add(node.Arguments[0]);
            if (node is { Method.Name: nameof(ToString), Object: { } written }) _ofTheMoment.Add(written);
            var asked   = node.Method.DeclaringType?.Assembly == typeof(IRange<>).Assembly ? 1 : 0;
            _operand += asked;
            var visited = (MethodCallExpression)base.VisitMethodCall(node);
            _operand -= asked;
            var method  = visited.Method;
            if (method.DeclaringType == typeof(DateTime) && visited.Object is { } instance
             && (method.Name is nameof(DateTime.ToUniversalTime) or nameof(DateTime.ToLocalTime) or nameof(DateTime.ToFileTime) || method.Name == nameof(ToString) && visited.Arguments is [ConstantExpression { Value: "U" }, ..]))
                return visited.Update(method.Name == nameof(DateTime.ToLocalTime) && !TimestampAtUtc.Legacy ? Expression.Call(ForLocalTimeMethod.MakeGenericMethod(instance.Type), instance) : Marked(instance), visited.Arguments);

            if (texts && OfAText(visited) is { } dated && Underlying(dated.Type) == typeof(DateTimeOffset)) return visited.Update(OfItsOffset(dated), []);

            // With no zone of its own given, a clock time is the process's.
            if (method.DeclaringType == typeof(TimeZoneInfo) && visited.Arguments is [{ } value, ..] && Underlying(value.Type) == typeof(DateTime)
             && (method.Name, visited.Arguments.Count) is (nameof(TimeZoneInfo.ConvertTimeToUtc), 1) or (nameof(TimeZoneInfo.ConvertTime) or nameof(TimeZoneInfo.ConvertTimeBySystemTimeZoneId), 2)
                                                       or (nameof(TimeZoneInfo.GetUtcOffset), 1))
                return visited.Update(visited.Object!, [Marked(value), .. visited.Arguments.Skip(1)]);

            return visited;
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            var visited = base.VisitMember(node);
            // As an operand of a range or a set, ((DateTimeOffset)x).DateTime of a bound x is x, on whichever clock the conversion to a moment and back are made. PostgreSQL makes the one in the session's time
            // zone and Npgsql the other in UTC (#1139).
            if (visited is MemberExpression { Member.Name: nameof(DateTimeOffset.DateTime), Expression: UnaryExpression { NodeType: ExpressionType.Convert, Operand: { } converted } moment }
             && !TimestampAtUtc.Legacy && (_operand > 0 || _projected.Contains(node) && !TimestampAtUtc.SessionClock.ProcessIsInUtc) && !_converted.Contains(node) && moment.Type == typeof(DateTimeOffset) && Unmarked(converted) is var same && DatePartInMemory.IsOfABound(same))
                return Expression.Call(typeof(DateTime).GetMethod(nameof(DateTime.SpecifyKind))!, same, Expression.Constant(DateTimeKind.Unspecified));

            // The moment itself is asked, which is another one for a clock time than the clock time in UTC that DateTime gives back.
            return visited is MemberExpression { Member.Name: nameof(DateTimeOffset.UtcDateTime), Expression: UnaryExpression { NodeType: ExpressionType.Convert, Operand: MethodCallExpression { Method.IsGenericMethod: true } mark } to } access
                && mark.Method.GetGenericMethodDefinition() == OfMethod && !IsAClockTime(mark.Arguments[0])
                       ? access.Update(to.Update(Expression.Call((_ofTheMoment.Contains(node) ? AsTheMomentItselfMethod : AsAMomentMethod).MakeGenericMethod(mark.Type), mark.Arguments)))
                       : visited;
        }

        /// <summary>The values whose Kind is set or whose text is asked.</summary>
        private readonly HashSet<Expression> _ofTheMoment = new(ReferenceEqualityComparer.Instance);

        /// <summary>How many calls of this library's methods what is visited is given to.</summary>
        private int _operand;

        /// <summary>The clock times that are converted to a <see cref="DateTimeOffset"/> once more, which EF Core does in memory as it stands.</summary>
        private readonly HashSet<Expression> _converted = new(ReferenceEqualityComparer.Instance);

        protected override Expression VisitUnary(UnaryExpression node)
        {
            if (Underlying(node.Type) == typeof(DateTimeOffset)) _converted.Add(node.Operand);
            var visited = base.VisitUnary(node);
            if (texts && visited is UnaryExpression { Operand: var dated } put && _put.Contains(node) && Underlying(dated.Type) == typeof(DateTimeOffset)) return put.Update(OfItsOffset(dated));
            return visited is UnaryExpression { NodeType: ExpressionType.Convert, Operand: { } clock } cast && Underlying(cast.Type) == typeof(DateTimeOffset) && Underlying(clock.Type) == typeof(DateTime)
                       ? cast.Update(Marked(clock))
                       : visited;
        }

        /// <summary>The values a query projects as members, which it may give to a range or a set later.</summary>
        private readonly HashSet<Expression> _projected = new(ReferenceEqualityComparer.Instance);

        protected override MemberAssignment VisitMemberAssignment(MemberAssignment node)
        {
            _projected.Add(node.Expression);
            return base.VisitMemberAssignment(node);
        }

        protected override Expression VisitNew(NewExpression node)
        {
            if (node.Members is not null) _projected.UnionWith(node.Arguments);
            var visited = base.VisitNew(node);
            return visited is NewExpression { Arguments: [{ } clock] } created && created.Type == typeof(DateTimeOffset) && clock.Type == typeof(DateTime)
                       ? created.Update([Marked(clock)])
                       : visited;
        }

        /// <summary>The values that are put together with a text.</summary>
        private readonly HashSet<Expression> _put = new(ReferenceEqualityComparer.Instance);

        public override Expression? Visit(Expression? node)
        {
            if (node is not null) _ofTheMoment.UnionWith(PutIntoAText(node).Select(put => put.Operand));
            if (texts && node is not null) _put.UnionWith(PutIntoAText(node));
            return base.Visit(node);
        }

        private static Expression OfItsOffset(Expression value) => Expression.Call(WithItsOffsetMethod.MakeGenericMethod(value.Type), value);

        private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;

        private Expression Marked(Expression value)
            => !TimestampAtUtc.Legacy && (IsAClockTime(value) || choices.Finds(value)) ? Expression.Call(OfMethod.MakeGenericMethod(value.Type), value) : value;
    }

    /// <summary>Whether a query reads a range, a multirange or a value set, of a satellite too: each implements an interface of the core.</summary>
    private sealed class LibrarySearch : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            Found |= node is not null && IsOfTheLibrary(node.Type);
            return Found ? node : base.Visit(node);
        }

        private static bool IsOfTheLibrary(Type type) => type.GetInterfaces().Any(i => i.Assembly == typeof(IRange<>).Assembly);
    }

    /// <summary>Whether <paramref name="value"/> picks one of several values, which may be of both kinds.</summary>
    public static bool IsChosen(Expression value) => new ChoiceSearch().Finds(value);

    /// <summary>Whether an expression picks one of several values, which may be of both kinds: <c>??</c>, <c>?:</c>, an array written out.</summary>
    private sealed class ChoiceSearch(Func<Expression, bool>? also = null) : ExpressionVisitor
    {
        private bool _found;

        public bool Finds(Expression expression)
        {
            Visit(expression);
            return _found;
        }

        public override Expression? Visit(Expression? node)
        {
            _found |= node is BinaryExpression { NodeType: ExpressionType.Coalesce } or ConditionalExpression or NewArrayExpression or InlineQueryRootExpression
                   || node is { Type: var type } && (System.Nullable.GetUnderlyingType(type) ?? type) == typeof(DateTime) && also?.Invoke(node) == true;
            return _found ? node : base.Visit(node);
        }
    }

    /// <summary>
    /// Whether a value picks one of several, itself or in the projection it is read from: <c>Select(r => new { V = r.Open.LowerBound() ?? r.CreatedAt })</c> and
    /// then <c>x.V.ToUniversalTime()</c> behind a <c>Distinct()</c> (#1139). A member is known by its type and name, wherever it is assigned: a mark too many changes no SQL.
    /// </summary>
    private sealed class ProjectedChoices : ExpressionVisitor
    {
        private readonly HashSet<(Type? Type, string Name)> _members = [];

        public static ProjectedChoices In(Expression query)
        {
            var choices = new ProjectedChoices();
            int found;
            // A projection of a projection is known once the inner one is.
            do
            {
                found = choices._members.Count;
                choices.Visit(query);
            } while (choices._members.Count > found);

            return choices;
        }

        /// <summary>Whether <paramref name="query"/> asks the text of a value picked from several.</summary>
        public bool OfATextIn(Expression query) => new TextOfAChoice(this).In(query);

        private sealed class TextOfAChoice(ProjectedChoices choices) : ExpressionVisitor
        {
            private bool _found;

            public bool In(Expression query)
            {
                Visit(query);
                return _found;
            }

            public override Expression? Visit(Expression? node)
            {
                _found |= node is not null && (OfAText(node) is { } value && choices.Finds(value) || PutIntoAText(node).Any(put => IsTimestamp(put.Operand.Type) && choices.Finds(put.Operand)));
                return _found ? node : base.Visit(node);
            }
        }

        /// <summary>Whether <paramref name="value"/> may be one of several values; the element of a sequence of <see cref="DateTime"/> says nothing of where it is from.</summary>
        public bool Finds(Expression value) => new ChoiceSearch(node => node is ParameterExpression || node is MemberExpression { Member: var member } && _members.Contains((member.DeclaringType, member.Name))).Finds(value);

        protected override Expression VisitNew(NewExpression node)
        {
            for (var i = 0; i < (node.Members?.Count ?? 0); i++) Assign(node.Members![i], node.Arguments[i]);
            return base.VisitNew(node);
        }

        protected override MemberAssignment VisitMemberAssignment(MemberAssignment node)
        {
            Assign(node.Member, node.Expression);
            return base.VisitMemberAssignment(node);
        }

        private void Assign(MemberInfo member, Expression value)
        {
            if ((System.Nullable.GetUnderlyingType(value.Type) ?? value.Type) == typeof(DateTime) && (Finds(value) || IsAClockTime(value))) _members.Add((member.DeclaringType, member.Name));
        }
    }

    /// <summary>
    /// Whether <paramref name="value"/> is the clock time of a moment, <c>x.At.DateTime</c> or <c>DateTime.SpecifyKind(…)</c>. Of a <c>timestamp(3) with time
    /// zone</c> Npgsql declares it as a moment, and drops the conversion around it as one between equal types.
    /// </summary>
    private static bool IsAClockTime(Expression value)
    {
        while (value is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var converted } && Nullable.GetUnderlyingType(value.Type) == converted.Type) value = converted;
        return value is MethodCallExpression { Method: { Name: nameof(DateTime.SpecifyKind) } method } && method.DeclaringType == typeof(DateTime)
            || value is MemberExpression { Member.Name: nameof(DateTimeOffset.DateTime), Expression.Type: var of } && of == typeof(DateTimeOffset);
    }

    private sealed class Remover : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) 
            => In(node) is { } value ? Visit(value) : KeepsItsOffset(node) ? Visit(((SqlFunctionExpression)node!).Arguments![0]) : base.Visit(node);
    }

    /// <summary>Translates <see cref="Of{T}"/> into <see cref="Placeholder"/>.</summary>
    internal sealed class Translator(ISqlExpressionFactory sqlExpressionFactory, IRelationalTypeMappingSource typeMappingSource) : IMethodCallTranslator
    {
        /// <inheritdoc />
        public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
        {
            if (method.IsGenericMethod && method.GetGenericMethodDefinition() == AsNullableMethod) return AsADateTime(sqlExpressionFactory.ApplyDefaultTypeMapping(arguments[0]));
            if (!method.IsGenericMethod) return null;
            var mark = method.GetGenericMethodDefinition();
            var name = mark == ForLocalTimeMethod ? LocalTimePlaceholder : mark == AsAMomentMethod ? MomentPlaceholder : mark == AsTheMomentItselfMethod ? MomentItselfPlaceholder : mark == OfMethod ? Placeholder : mark == WithItsOffsetMethod ? OffsetPlaceholder : null;
            if (name is null) return null;
            var value = sqlExpressionFactory.ApplyDefaultTypeMapping(arguments[0]);
            return new SqlFunctionExpression(name, [value], nullable: true, argumentsPropagateNullability: [true], value.Type, value.TypeMapping);
        }

        /// <summary><paramref name="value"/> typed as a <see cref="DateTime"/> of its own store type: the same SQL, read as what it is (#1139).</summary>
        private SqlExpression AsADateTime(SqlExpression value)
        {
            var typed = Typed(value);
            // bound ?? x.At.UtcDateTime, where a converter stores At as a timestamp: one of the two is in UTC, and the value is read so, as beside any other moment.
            return TimestampAtUtc.Kinds.Arms(value)?.Any(arm => StoredInfinityPart.Underlying(arm.Type) == typeof(DateTimeOffset) && arm.TypeMapping?.Converter is not null && TimestampAtUtc.Kinds.None.Of(arm) == false) == true
                && TimestampAtUtc.Kinds.None.Of(typed) == false && typeMappingSource.FindMapping(typeof(DateTime), "timestamp with time zone") is { } moment
                       ? TimestampAtUtc.AtUtc(typed, moment, sqlExpressionFactory)
                       : typed;
        }

        private SqlExpression Typed(SqlExpression value)
        {
            if (StoredInfinityPart.Underlying(value.Type) == typeof(DateTime) && value.TypeMapping?.ClrType == typeof(DateTime)) return value;
            var mapping = typeMappingSource.FindMapping(typeof(DateTime), StoredInfinity.WithoutPrecision(value.TypeMapping?.StoreType) ?? "timestamp with time zone");
            return value switch
            {
                AtTimeZoneExpression zone => new AtTimeZoneExpression(zone.Operand, zone.TimeZone, typeof(DateTime), mapping),
                SqlFunctionExpression { Name: not TemporalOrigin.Placeholder, Arguments: { } arguments, ArgumentsPropagateNullability: { } propagate } function
                    => new SqlFunctionExpression(function.Name, arguments, function.IsNullable, propagate, typeof(DateTime), mapping),
                _ => sqlExpressionFactory.Convert(value, typeof(DateTime), mapping)
            };
        }
    }
}
