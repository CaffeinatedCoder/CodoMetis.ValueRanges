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
/// range, from <c>LowerBound()</c> and <c>UpperBound()</c> of a range set, and from an element of a value set or a value of a
/// range's <c>Values()</c> in a question over them, which <see cref="SetElementQueryRewriter"/> has made
/// <see cref="SetElements.Element{TSet,T}"/> by the time this runs. In a query that has one, every part of every temporal
/// value is wrapped (<see cref="PartOf{T,TPart}"/>), because what carries the value from its place to the part, a
/// projection, <c>??</c>, a subquery, shows only in its SQL (#1011): <see cref="TemporalOrigin"/> reads it there, and a
/// plain temporal column gets the part Npgsql writes. A part is a property or method of the value, or a chain of them:
/// <c>Month</c>, <c>Date.Year</c>, <c>InUtc().Day</c>, <c>AddDays(n)</c>.
/// </para>
/// <para>
/// <b>At a stored infinity.</b> While its infinity conversions are on, Npgsql writes <see cref="DateOnly.MaxValue"/> and
/// the other temporal extremes (<see cref="StoredInfinity"/>) as <c>infinity</c>, and the server reads nothing from it:
/// its month, day and weekday are NULL, its year is <c>Infinity</c>, which fails a cast to <c>integer</c> (<c>22003</c>),
/// <c>DayNumber</c> fails (<c>22008</c>), and <c>infinity - 1 day</c> is <c>infinity</c>. Yet the stored infinity stands
/// for a known value, whose parts memory answers: 9999-12-31 is in December. So a part becomes
/// <c>isfinite(value) ? part(value) : value == max ? atMax : value == min ? atMin : part(value)</c>, a <c>CASE</c>
/// whose first arm is the SQL the part had before and whose last serves a NULL value. An arm
/// is memory's answer at that extreme as a constant, at the store's resolution, where every argument of the part is a
/// constant; otherwise the part of the finite value the infinity stands for, which the server computes
/// (<c>DATE '9999-12-31' + @n</c>, <see cref="Finite{T}"/>). No arm is written where memory's answer is the
/// extreme on the same side, which the infinity already reads as (<c>DateTimeOffset.MaxValue.DateTime</c>), or where the store type does
/// not reach the value (NodaTime's first values).
/// </para>
/// <para>
/// <b>A step past the domain.</b> Where memory throws because a step leaves the type's domain
/// (<c>DateOnly.MaxValue.AddDays(1)</c>), the documented answer is the extreme, from which a later step goes on: the
/// constant arm computes it so (<see cref="Saturating"/>), and in SQL each temporal value a chain computes on the way is
/// held within the stand-ins (<see cref="Within{T}"/>), with the conversions on and off alike.
/// </para>
/// <para>
/// <b>Landing on an extreme.</b> A part that computes a temporal value from a finite one can land on an extreme:
/// <c>0001-01-02.AddDays(-1)</c> is the finite <c>0001-01-01</c> on the server, which compares unequal to
/// <see cref="DateOnly.MinValue"/>, sent as <c>-infinity</c>. Its result is read through <see cref="AsStored{T}"/>, which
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
    internal static readonly MethodInfo PartOfMethod          = Marker(nameof(PartOf));

    private static MethodInfo Marker(string name)
        => typeof(StoredInfinityPartRewriter).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>The value, unchanged. In SQL, the value typed with the provider's mapping (<see cref="StoredInfinityPartTranslator"/>).</summary>
    internal static T AsProviderValue<T>(T value) => value;

    /// <summary>The extreme. In SQL, the finite value of <paramref name="value"/>'s store type that <paramref name="extreme"/> stands for.</summary>
    internal static T Finite<T>(T value, T extreme) => extreme;

    /// <summary>
    /// The value, unchanged. In SQL, the value with a finite value at or past an extreme read as the infinity that extreme
    /// is stored as: past it, or on it where the stand-in is the extreme exactly, or where the value was computed from
    /// that extreme (<paramref name="fromMax"/>, <paramref name="fromMin"/>).
    /// </summary>
    internal static T AsStored<T>(T value, bool fromMax, bool fromMin) => value;

    /// <summary>The value, unchanged. In SQL, the value held within the finite stand-ins of its type's extremes.</summary>
    internal static T Within<T>(T value) => value;

    /// <summary>
    /// The part as Npgsql reads it. In SQL, decided by where <paramref name="value"/>'s SQL comes from
    /// (<see cref="TemporalOrigin"/>): <paramref name="plain"/> for a plain column, and for a value of this library
    /// <paramref name="answered"/> at a finite value and <paramref name="atMax"/> / <paramref name="atMin"/> at a stored infinity.
    /// </summary>
    internal static TPart PartOf<T, TPart>(T value, TPart plain, TPart answered, TPart atMax, TPart atMin, bool hasMax, bool hasMin, bool setOperation) => plain;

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

    /// <summary>Whether the query brings two queries together, after which a column may hold values of either (<see cref="TemporalOrigin"/>).</summary>
    private readonly bool _setOperation;

    private StoredInfinityPartRewriter(bool setOperation) => _setOperation = setOperation;

    /// <summary><paramref name="query"/> with every part read from a value of this library answered as memory answers it.</summary>
    public static Expression Rewrite(Expression query)
    {
        var places = new PlaceFinder();
        places.Visit(query);
        return places.Place ? new StoredInfinityPartRewriter(places.SetOperation).Visit(query) : query;
    }

    protected override Expression VisitMember(MemberExpression node)
        => Part(node) ?? base.VisitMember(node);

    protected override Expression VisitMethodCall(MethodCallExpression node)
        => Part(node) ?? base.VisitMethodCall(node);

    /// <summary><paramref name="node"/> rewritten when it reads a part of a temporal value; otherwise <see langword="null"/>.</summary>
    /// <remarks>
    /// The arms are written for every value, because only its SQL says whether it is this library's: the translator keeps
    /// or drops them. An arm is memory's answer at the extreme, as a constant, where every argument is one; where memory
    /// throws because a step leaves the type's domain, the answer the guide documents, the extreme, from which later steps
    /// go on. Where an argument is not a constant, the arm computes the part of the finite stand-in, held in the domain at
    /// each step and read as the extreme where it comes back to the stand-in or passes it.
    /// </remarks>
    private Expression? Part(Expression node)
    {
        if (node.Type == typeof(void) || Source(node) is not { } value)
            return null;

        // EF Core reads a member of a condition in each of its arms, where each arm's own origin is seen: so does this.
        if (value is ConditionalExpression condition && MemberOf(node, value) is { } member)
        {
            var each = Expression.Condition(
                condition.Test, Expression.MakeMemberAccess(condition.IfTrue, member.Member), Expression.MakeMemberAccess(condition.IfFalse, member.Member));
            return Visit(new Replacer(member, each).Visit(node));
        }

        var visited = Visit(value)!;
        var read    = Expression.Call(AsProviderValueMethod.MakeGenericMethod(value.Type), visited);
        var plain   = Chain(node, value, read);
        if (!node.Type.IsValueType)
            return plain;

        var answered = Chain(node, value, read, fromMax: false, fromMin: false);
        var extremes = StoredInfinity.For(value.Type)!;
        var constant = ConstantArguments(node, value);
        Expression? Arm(StoredInfinity.Extreme extreme, bool isMax)
        {
            if (!extremes.Infinity) return null;
            if (constant)
                return Answer(node, value, extreme.Value) is { } answer && !ReadAsTheInfinity(answer, isMax) ? Expression.Constant(answer, node.Type) : null;

            if (extreme.Text is null) return null;
            var standIn = Expression.Call(FiniteMethod.MakeGenericMethod(value.Type), visited, Expression.Constant(extreme.Value, value.Type));
            return Chain(node, value, standIn, fromMax: isMax, fromMin: !isMax);
        }

        var atMax = Arm(extremes.Max, isMax: true);
        var atMin = Arm(extremes.Min, isMax: false);
        var none  = Expression.Constant(Activator.CreateInstance(node.Type), node.Type);
        return Expression.Call(
            PartOfMethod.MakeGenericMethod(value.Type, node.Type),
            visited, plain, answered, atMax ?? none, atMin ?? none,
            Expression.Constant(atMax is not null), Expression.Constant(atMin is not null), Expression.Constant(_setOperation));
    }

    /// <summary>
    /// The temporal value <paramref name="node"/> reads its part from, the innermost one reached by walking down properties
    /// and instance calls; <see langword="null"/> when there is none. What the value itself is, a bound, a column, a member
    /// of a projection or a subquery, is not asked here: its SQL answers that.
    /// </summary>
    private static Expression? Source(Expression node)
    {
        Expression? value = null;
        for (var current = node; ;)
        {
            var inner = current switch
            {
                MemberExpression { Member: PropertyInfo { CanRead: true } property, Expression: { } owner }
                    when property.GetIndexParameters().Length == 0 => owner,
                // A comparison is not a part: its other operand may be an infinity too, which a finite stand-in is not.
                MethodCallExpression { Object: { } owner, Method.Name: not (nameof(Equals) or "CompareTo") } => owner,
                _                                                  => null
            };

            if (inner is null) return value;
            if (StoredInfinity.For(inner.Type) is not null) value = inner;
            current = inner;
        }
    }

    /// <summary>The property <paramref name="node"/>'s chain reads directly of <paramref name="value"/>; <see langword="null"/> where it calls a method of it.</summary>
    private static MemberExpression? MemberOf(Expression node, Expression value)
    {
        for (var current = node; ;)
        {
            var inner = current switch
            {
                MemberExpression member   => member.Expression!,
                MethodCallExpression call => call.Object!,
                _                         => value
            };
            if (inner == value) return current as MemberExpression;
            current = inner;
        }
    }

    /// <summary><paramref name="node"/> with <paramref name="value"/> replaced and the arguments of its calls visited: the part as Npgsql reads it.</summary>
    private Expression Chain(Expression node, Expression value, Expression replacement)
        => node == value ? replacement : node switch
        {
            MemberExpression member   => member.Update(Chain(member.Expression!, value, replacement)),
            MethodCallExpression call => call.Update(Chain(call.Object!, value, replacement), call.Arguments.Select(a => Visit(a)!)),
            _                         => throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"'{node}' is not a part of '{value}'."))
        };

    /// <summary>
    /// <paramref name="node"/> with <paramref name="value"/> replaced, the arguments of its calls visited, each temporal
    /// value on the way held within its type's domain (<see cref="Within{T}"/>), and a temporal result read as the
    /// extreme it reaches (<see cref="AsStored{T}"/>).
    /// </summary>
    private Expression Chain(Expression node, Expression value, Expression replacement, bool fromMax, bool fromMin)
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
                       ? Expression.Call(WithinMethod.MakeGenericMethod(built.Type), built)
                       : built;
        }

        var result = Step(node);
        return StoredInfinity.For(node.Type) is not null
                   ? Expression.Call(AsStoredMethod.MakeGenericMethod(node.Type), result, Expression.Constant(fromMax), Expression.Constant(fromMin))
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

    /// <summary>
    /// Whether <paramref name="answer"/> is the extreme on the side of the infinity the part is read from, which the server's
    /// infinity reads as. A step that lands on the opposite one (<c>MaxValue.AddDays(-3652058)</c>) is no such answer (#1011).
    /// </summary>
    private static bool ReadAsTheInfinity(object answer, bool isMax)
        => StoredInfinity.For(answer.GetType()) is { Infinity: true } extremes && Equals((isMax ? extremes.Max : extremes.Min).Value, answer);

    /// <summary>
    /// Memory's answer for <paramref name="node"/> with <paramref name="value"/> at <paramref name="extreme"/>, at the
    /// store's resolution; <see langword="null"/> where memory throws.
    /// </summary>
    private static object? Answer(Expression node, Expression value, object extreme)
    {
        object? answer;
        try
        {
            var body = new Saturating().Visit(new Replacer(value, Expression.Constant(extreme, value.Type)).Visit(node)!)!;
            answer = Expression.Lambda<Func<object?>>(Expression.Convert(body, typeof(object))).Compile(preferInterpretation: true)();
        }
        catch (Exception)
        {
            // A step with no direction to saturate in, or a part that throws for another reason: no arm.
            return null;
        }

        if (answer is null) return null;
        lock (StoreValuesLock)
            return StoreValues.TryGetValue(answer.GetType(), out var store) ? store(answer) : answer;
    }

    /// <summary>
    /// Makes each step of a temporal value that would leave its type's domain give the extreme in its direction, as the
    /// database answers it: <c>DateOnly.MaxValue.AddDays(1)</c> is <see cref="DateOnly.MaxValue"/>, and
    /// <c>.AddDays(1).AddDays(-1)</c> of it 9999-12-30.
    /// </summary>
    private sealed class Saturating : ExpressionVisitor
    {
        private static readonly MethodInfo SaturateMethod = typeof(Saturating).GetMethod(nameof(Saturate), BindingFlags.NonPublic | BindingFlags.Static)!;

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var visited = (MethodCallExpression)base.VisitMethodCall(node);
            return visited is { Object: { } owner, Arguments: [var step, ..] } && visited.Type == owner.Type
                && StoredInfinity.For(visited.Type) is { } extremes
                       ? Expression.Call(SaturateMethod.MakeGenericMethod(visited.Type),
                           Expression.Lambda(visited), Expression.Convert(step, typeof(object)),
                           Expression.Constant(extremes.Min.Value, visited.Type), Expression.Constant(extremes.Max.Value, visited.Type))
                       : visited;
        }

        private static T Saturate<T>(Func<T> step, object by, T min, T max)
        {
            try
            {
                return step();
            }
            catch (ArgumentException) when (Sign(by) != 0)
            {
                return Sign(by) > 0 ? max : min;
            }
        }

        private static int Sign(object by) => by switch
        {
            int n      => Math.Sign(n),
            long n     => Math.Sign(n),
            double n   => Math.Sign(n),
            TimeSpan n => Math.Sign(n.Ticks),
            _          => 0
        };
    }

    /// <summary>Whether a query reads a temporal value out of a type of this library at all, and whether it has a set operation.</summary>
    private sealed class PlaceFinder : ExpressionVisitor
    {
        public bool Place { get; private set; }

        public bool SetOperation { get; private set; }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var method = node.Method;
            Place |= method.DeclaringType == typeof(RangeExtensions)
                       && method.Name is nameof(RangeExtensions.LowerBound) or nameof(RangeExtensions.UpperBound) or nameof(RangeExtensions.Clamp)
                  || node.Object is not null
                       && method.Name is "LowerBound" or "UpperBound"
                       && RangeTypeRegistry.TryGetBySetMember(method.DeclaringType, out _)
                  || method.IsGenericMethod && method.GetGenericMethodDefinition() == SetElements.ElementMethod;
            SetOperation |= (method.DeclaringType == typeof(Queryable) || method.DeclaringType == typeof(Enumerable))
                         && method.Name is nameof(Queryable.Concat) or nameof(Queryable.Union) or nameof(Queryable.Intersect) or nameof(Queryable.Except);
            return base.VisitMethodCall(node);
        }
    }

    private sealed class Replacer(Expression original, Expression replacement) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) => node == original ? replacement : base.Visit(node);
    }
}
