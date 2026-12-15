using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Makes a part of a temporal value a query reads out of a type of this library, <c>r.Stay.UpperBound()!.Value.Month</c>,
/// answer as memory does, at the extremes Npgsql stores as <c>-infinity</c> / <c>infinity</c> (#940) and away from them.
/// </summary>
/// <remarks>
/// <para>
/// <b>The places.</b> A query takes such a value from <c>LowerBound()</c>, <c>UpperBound()</c> and <c>Clamp(…)</c> of a
/// range (through <c>.Value</c>, a cast or <c>GetValueOrDefault()</c>), from <c>LowerBound()</c> and <c>UpperBound()</c>
/// of a range set, and from an element of a value set or a value of a range's <c>Values()</c> in a question over them,
/// which <see cref="SetElementQueryRewriter"/> has made <see cref="SetElements.Element{TSet,T}"/> by the time this runs.
/// A part is a property or method of that value, or a chain of them: <c>Month</c>, <c>Date.Year</c>, <c>InUtc().Day</c>,
/// <c>AddDays(n)</c>. A plain temporal column is none of these places, and is left to Npgsql.
/// </para>
/// <para>
/// <b>At a stored infinity.</b> While its infinity conversions are on, Npgsql writes <see cref="DateOnly.MaxValue"/> and
/// the other temporal extremes (<see cref="StoredInfinity"/>) as <c>infinity</c>, and the server reads nothing from it:
/// its month, day and weekday are NULL, its year is <c>Infinity</c>, which fails a cast to <c>integer</c> (<c>22003</c>),
/// <c>DayNumber</c> fails (<c>22008</c>), and <c>infinity - 1 day</c> is <c>infinity</c>. Yet the stored infinity stands
/// for a known value, whose parts memory answers: 9999-12-31 is in December. So a part becomes
/// <c>isfinite(value) ? part(value) : value == max ? atMax : value == min ? atMin : part(value)</c>, which EF Core
/// translates to a <c>CASE</c> whose first arm is the SQL the part had before and whose last serves a NULL value. An arm
/// is memory's answer at that extreme as a constant, at the store's resolution, where every argument of the part is a
/// constant; otherwise the part of the finite value the infinity stands for, which the server computes
/// (<c>DATE '9999-12-31' + @n</c>, <see cref="Finite{T}"/>). No arm is written where memory's answer is itself an
/// extreme, which the infinity already reads as (<c>DateTimeOffset.MaxValue.DateTime</c>), or where the store type does
/// not reach the value (NodaTime's first values).
/// </para>
/// <para>
/// <b>A step past the domain.</b> Where memory throws because a step leaves the type's domain
/// (<c>DateOnly.MaxValue.AddDays(1)</c>, <c>9999-12-30.AddDays(2)</c>), the statement fails, at the step that leaves it:
/// no constant arm is written for it, and in SQL each temporal value a chain computes is checked against the stand-ins
/// (<see cref="Within{T, TPlace}"/>, <see cref="AsStored{T, TPlace}"/>), with the conversions on and off alike.
/// </para>
/// <para>
/// <b>Landing on an extreme.</b> A part that computes a temporal value from a finite one can land on an extreme:
/// <c>0001-01-02.AddDays(-1)</c> is the finite <c>0001-01-01</c> on the server, which compares unequal to
/// <see cref="DateOnly.MinValue"/>, sent as <c>-infinity</c>. Its result is read through <see cref="AsStored{T, TPlace}"/>, which
/// makes a finite value at or past an extreme the infinity that extreme is stored as: past its stand-in always, on it
/// where the stand-in is the extreme exactly (9999-12-31) or the value was computed from that extreme, so that
/// <c>DateTime.MaxValue.AddHours(@n)</c> with <c>n = 0</c> is the extreme again, while a row's own
/// <c>9999-12-31 23:59:59.999999</c> stays a finite value.
/// </para>
/// <para>
/// <b>The bound's mapping.</b> A bound of a <c>tsrange</c> or <c>tstzrange</c>, a value set's element and <c>Clamp</c>
/// carry the library's element mapping, so an operand compared with them binds as the library stores it. Npgsql's part
/// translators know only its own temporal mappings, and failed on it (<c>UnreachableException</c>,
/// <c>InvalidCastException</c>) at every value. The value a part reads is handed to them through
/// <see cref="AsProviderValue{T}"/>, typed with the provider's mapping.
/// </para>
/// <para>
/// With <c>Npgsql.DisableDateTimeInfinityConversions</c> set no extreme is an infinity: no arm is written, and no result is
/// read as one.
/// </para>
/// </remarks>
internal sealed class StoredInfinityPartRewriter : ExpressionVisitor
{
    internal static readonly MethodInfo AsProviderValueMethod = Marker(nameof(AsProviderValue));
    internal static readonly MethodInfo FiniteMethod          = Marker(nameof(Finite));
    internal static readonly MethodInfo AsStoredMethod        = Marker(nameof(AsStored));
    internal static readonly MethodInfo WithinMethod          = Marker(nameof(Within));
    internal static readonly MethodInfo IsFiniteMethod        = Marker(nameof(IsFinite));

    private static MethodInfo Marker(string name)
        => typeof(StoredInfinityPartRewriter).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>The value, unchanged. In SQL, the value typed with the provider's mapping (<see cref="StoredInfinityPartTranslator"/>).</summary>
    internal static T AsProviderValue<T>(T value) => value;

    /// <summary>The extreme. In SQL, the finite value of <paramref name="value"/>'s store type that <paramref name="extreme"/> stands for.</summary>
    internal static T Finite<T>(T value, T extreme) => extreme;

    /// <summary>
    /// The value, unchanged. In SQL, the value checked against its type's domain, failing past it, and read as the
    /// extreme on a stand-in that is the extreme exactly or that the value was computed from (<paramref name="fromMax"/>,
    /// <paramref name="fromMin"/>). <paramref name="place"/> is the value the part is read from.
    /// </summary>
    internal static T AsStored<T, TPlace>(T value, bool fromMax, bool fromMin, TPlace place) => value;

    /// <summary>The value, unchanged. In SQL, the value checked against its type's domain, failing past it.</summary>
    internal static T Within<T, TPlace>(T value, TPlace place) => value;

    /// <summary>Whether the value is finite. In SQL, <c>isfinite(value)</c>; NULL for NULL.</summary>
    internal static bool IsFinite<T>(T value) => true;

    /// <summary>The store's resolution for an answer, beyond the BCL's: the NodaTime satellite adds its types.</summary>
    private static readonly Dictionary<Type, Func<object, object>> StoreValues = new()
    {
        [typeof(TimeSpan)]       = value => new TimeSpan(((TimeSpan)value).Ticks / 10 * 10),
        [typeof(TimeOnly)]       = value => StoreTemporal.Truncate((TimeOnly)value),
        [typeof(DateTime)]       = value => StoreTemporal.Truncate((DateTime)value),
        [typeof(DateTimeOffset)] = value => StoreTemporal.Truncate((DateTimeOffset)value),
    };

    private static readonly Lock StoreValuesLock = new();

    /// <summary>Registers the store's resolution for an answer of <typeparamref name="T"/>.</summary>
    internal static void RegisterStoreValue<T>(Func<T, T> store)
    {
        lock (StoreValuesLock) StoreValues[typeof(T)] = value => store((T)value)!;
    }

    /// <summary><paramref name="query"/> with every part read from a value of this library answered as memory answers it.</summary>
    public static Expression Rewrite(Expression query) => new StoredInfinityPartRewriter().Visit(query);

    protected override Expression VisitMember(MemberExpression node)
        => Part(node) ?? base.VisitMember(node);

    /// <summary>
    /// <c>a &amp;&amp; b</c> as <c>a &amp;&amp; (a ? b : false)</c>, and <c>a || b</c> as <c>a || (a ? false : b)</c>, where only
    /// <c>b</c> holds a step that fails past the domain: memory never evaluates <c>b</c> for a row <c>a</c> decides, and
    /// PostgreSQL does not promise the order it evaluates conditions in. <c>a</c> stays a condition of its own, for an index
    /// or a join to use; the <c>CASE</c> refers to it, so the step is not evaluated below it (a join's other side, a
    /// subquery's scan), where a row <c>a</c> excludes would fail the statement.
    /// </summary>
    protected override Expression VisitBinary(BinaryExpression node)
    {
        var visited = base.VisitBinary(node);
        if (visited is not BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.OrElse, Method: null } logical
         || logical.Type != typeof(bool) || !Fails(logical.Right) || Fails(logical.Left))
            return visited;

        var guarded = logical.NodeType == ExpressionType.AndAlso
                          ? Expression.Condition(logical.Left, logical.Right, Expression.Constant(false))
                          : Expression.Condition(logical.Left, Expression.Constant(false), logical.Right);
        return logical.Update(logical.Left, null, guarded);
    }

    /// <summary>Whether <paramref name="expression"/> holds a step that fails past the domain, outside any lambda of its own.</summary>
    private static bool Fails(Expression expression)
    {
        var finder = new FailingStepFinder();
        finder.Visit(expression);
        return finder.Found;
    }

    private sealed class FailingStepFinder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitLambda<T>(Expression<T> node) => node;

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.IsGenericMethod
             && node.Method.GetGenericMethodDefinition() is var definition
             && (definition == WithinMethod || definition == AsStoredMethod))
                Found = true;
            return Found ? node : base.VisitMethodCall(node);
        }
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
        => Part(node) ?? base.VisitMethodCall(node);

    /// <summary><paramref name="node"/> rewritten when it reads a part of a value taken from one of the places; otherwise <see langword="null"/>.</summary>
    /// <remarks>
    /// <c>isfinite(value) ? part(value) : value == max ? atMax : value == min ? atMin : part(value)</c>: a finite row tests
    /// the value once before its part, and a NULL one reaches the last arm, which is NULL. An arm is memory's answer at
    /// the extreme, as a constant, where every argument is one; where memory throws because a step leaves the type's
    /// domain, the answer the guide documents, the extreme, from which later steps go on. Where an argument is not a
    /// constant, the arm computes the part of the finite stand-in, held in the domain at each step and read as the extreme
    /// where it comes back to the stand-in or passes it.
    /// </remarks>
    private Expression? Part(Expression node)
    {
        if (node.Type == typeof(void) || Source(node) is not { } value)
            return null;

        var visited = Visit(value)!;
        var finite  = Chain(node, value, Expression.Call(AsProviderValueMethod.MakeGenericMethod(value.Type), visited), visited, fromMax: false, fromMin: false);
        if (!node.Type.IsValueType || StoredInfinity.For(value.Type) is not { Infinity: true } extremes)
            return finite;

        var constant = ConstantArguments(node, value);
        Expression? Arm(StoredInfinity.Extreme extreme, bool isMax)
        {
            // Memory's answer, where every argument is a constant and memory gives one.
            if (constant && Answer(node, value, extreme.Value, out var answer))
                return answer is not null && !IsExtreme(answer) ? Expression.Constant(answer, node.Type) : null;

            // Otherwise the part of the stand-in, whose steps fail past the domain as memory's do.
            if (extreme.Text is null) return null;
            var standIn = Expression.Call(FiniteMethod.MakeGenericMethod(value.Type), visited, Expression.Constant(extreme.Value, value.Type));
            return Chain(node, value, standIn, visited, fromMax: isMax, fromMin: !isMax);
        }

        var atMax = Arm(extremes.Max, isMax: true);
        var atMin = Arm(extremes.Min, isMax: false);
        if (atMax is null && atMin is null)
            return finite;

        var rest = finite;
        if (atMin is not null) rest = Expression.Condition(Expression.Equal(visited, Expression.Constant(extremes.Min.Value, value.Type)), atMin, rest);
        if (atMax is not null) rest = Expression.Condition(Expression.Equal(visited, Expression.Constant(extremes.Max.Value, value.Type)), atMax, rest);
        return Expression.Condition(Expression.Call(IsFiniteMethod.MakeGenericMethod(value.Type), visited), finite, rest);
    }

    /// <summary>
    /// The value <paramref name="node"/> reads its part from, walking down properties and instance calls, when that value
    /// is taken from one of the places; <see langword="null"/> when it is not, or when <paramref name="node"/> is that value.
    /// </summary>
    private static Expression? Source(Expression node)
    {
        var current = node;
        while (true)
        {
            var inner = current switch
            {
                MemberExpression { Member: PropertyInfo { CanRead: true } property, Expression: { } owner }
                    when property.GetIndexParameters().Length == 0 => owner,
                // A comparison is not a part: its other operand may be an infinity too, which a finite stand-in is not.
                MethodCallExpression { Object: { } owner, Method.Name: not (nameof(Equals) or "CompareTo") } => owner,
                _                                                  => null
            };

            if (inner is null) return null;
            if (IsPlace(inner)) return inner;
            current = inner;
        }
    }

    /// <summary>
    /// <paramref name="node"/> with <paramref name="value"/> replaced, the arguments of its calls visited, each temporal
    /// value on the way checked against its type's domain (<see cref="Within{T, TPlace}"/>), and a temporal result read as the
    /// extreme it reaches (<see cref="AsStored{T, TPlace}"/>).
    /// </summary>
    private Expression Chain(Expression node, Expression value, Expression replacement, Expression place, bool fromMax, bool fromMin)
    {
        Expression Step(Expression current)
        {
            if (current == value) return replacement;
            Expression built = current switch
            {
                MemberExpression member   => member.Update(Step(member.Expression!)),
                MethodCallExpression call => call.Update(Step(call.Object!), call.Arguments.Select(a => Visit(a)!)),
                _                         => throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"'{current}' is not a part of '{value}'."))
            };
            return current != node && StoredInfinity.For(built.Type) is not null
                       ? Expression.Call(WithinMethod.MakeGenericMethod(built.Type, place.Type), built, place)
                       : built;
        }

        var result = Step(node);
        return StoredInfinity.For(node.Type) is not null
                   ? Expression.Call(AsStoredMethod.MakeGenericMethod(node.Type, place.Type), result, Expression.Constant(fromMax), Expression.Constant(fromMin), place)
                   : result;
    }

    private static bool ConstantArguments(Expression node, Expression value)
    {
        for (var current = node; current != value;)
        {
            switch (current)
            {
                case MemberExpression member:
                    current = member.Expression!;
                    break;
                case MethodCallExpression call:
                    if (!call.Arguments.All(a => a is ConstantExpression)) return false;
                    current = call.Object!;
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    /// <summary>Whether <paramref name="answer"/> is itself a value Npgsql stores as an infinity, which the server's infinity reads as.</summary>
    private static bool IsExtreme(object answer)
        => StoredInfinity.For(answer.GetType()) is { Infinity: true } extremes && (Equals(extremes.Min.Value, answer) || Equals(extremes.Max.Value, answer));

    /// <summary>
    /// Memory's answer for <paramref name="node"/> with <paramref name="value"/> at <paramref name="extreme"/>, at the
    /// store's resolution; <see langword="null"/> where memory throws.
    /// </summary>
    private static bool Answer(Expression node, Expression value, object extreme, out object? answer)
    {
        try
        {
            var body = new Replacer(value, Expression.Constant(extreme, value.Type)).Visit(node)!;
            answer = Expression.Lambda<Func<object?>>(Expression.Convert(body, typeof(object))).Compile(preferInterpretation: true)();
        }
        catch (Exception)
        {
            // Memory throws at this extreme (DateOnly.MaxValue.AddDays(1)): the stand-in's arm fails as it does.
            answer = null;
            return false;
        }

        if (answer is not null)
            lock (StoreValuesLock)
                if (StoreValues.TryGetValue(answer.GetType(), out var store)) answer = store(answer);
        return true;
    }

    /// <summary>Whether <paramref name="value"/> is a value taken from one of the places.</summary>
    private static bool IsPlace(Expression value)
        => value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null
        && Unwrapped(value) is MethodCallExpression { Method: var method } call
        && (method.DeclaringType == typeof(RangeExtensions)
               && method.Name is nameof(RangeExtensions.LowerBound) or nameof(RangeExtensions.UpperBound) or nameof(RangeExtensions.Clamp)
            || call.Object is not null
               && method.Name is "LowerBound" or "UpperBound"
               && RangeTypeRegistry.TryGetBySetMember(method.DeclaringType, out _)
            || method.IsGenericMethod && method.GetGenericMethodDefinition() == SetElements.ElementMethod);

    /// <summary>
    /// The nullable bound behind <c>bound.Value</c>, <c>(T)bound</c> and <c>bound.GetValueOrDefault()</c>; otherwise
    /// <paramref name="value"/> itself.
    /// </summary>
    private static Expression Unwrapped(Expression value) => value switch
    {
        MemberExpression { Member.Name: nameof(Nullable<int>.Value), Expression: { } nullable } when IsNullable(nullable.Type) => nullable,
        UnaryExpression { NodeType: ExpressionType.Convert, Operand: { } nullable } when IsNullable(nullable.Type)          => nullable,
        MethodCallExpression { Method.Name: nameof(Nullable<int>.GetValueOrDefault), Object: { } nullable, Arguments.Count: 0 }
            when IsNullable(nullable.Type)                                                                                    => nullable,
        _                                                                                                                    => value
    };

    private static bool IsNullable(Type type) => Nullable.GetUnderlyingType(type) is not null;

    private sealed class Replacer(Expression original, Expression replacement) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) => node == original ? replacement : base.Visit(node);
    }
}
