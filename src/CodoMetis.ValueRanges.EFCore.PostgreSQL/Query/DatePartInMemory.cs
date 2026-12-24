using System.Collections.Concurrent;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Keeps in memory the parts of a bound whose SQL cannot give memory's answer, where 10.7.0 computed them in memory (#1081).
/// </summary>
/// <remarks>
/// <para>
/// Until the parts of a bound were translated (#940), Npgsql could not read a step of a bound, <c>UpperBound()!.Value.Date</c>,
/// so EF Core computed the rest of a final <c>Select</c> in memory and refused it anywhere else. For most members the SQL
/// answers as memory does, but not for these:
/// </para>
/// <list type="bullet">
/// <item>Time zones and Periods, of a step of a bound: <c>ToUniversalTime()</c>, <c>ToLocalTime()</c> and
/// <c>TimeZoneInfo.ConvertTime…</c> read the session's zone in SQL and the process's in memory, and <c>LocalDate - LocalDate</c>
/// is a <c>Period</c> in days in SQL (registered by the NodaTime satellite).</item>
/// <item>Text: <c>ToString()</c> of a <see cref="DateTime"/> or <see cref="DateTimeOffset"/> bound, or of a step of one, gives
/// PostgreSQL's text in SQL.</item>
/// <item>Answers no store type holds: <c>TimeOfDay</c> of <see cref="DateTime.MaxValue"/> (seven fraction digits) and
/// <c>At(time)</c> of NodaTime's first date (before 4713 BC).</item>
/// </list>
/// <para>
/// They are kept in memory in a final <c>Select</c> only, where 10.7.0 had them. Elsewhere their SQL runs, as a plain column's
/// does: 10.7.0 translated some of them there (a member of the bound itself, as Npgsql reads it) and refused the rest, so
/// refusing them all would refuse what 10.7.0 answered (review of PR #1102).
/// </para>
/// <para>
/// A member is marked by calling it through <see cref="Of{T, TOut}"/>, by its number, which no translator knows. EF Core then
/// reads the value it is called on in SQL, as a nullable, and calls the member on the client. A value counts as a bound's where
/// the LINQ, followed through the projections of the operators before it (<c>Select</c>, <c>Distinct</c>, <c>GroupBy</c>'s key,
/// each side of <c>Concat</c> and the rest), reads one: a bound projected into a derived table is still a bound. Each side is
/// searched as it is; no tree is built that the query would run, and a query that reads no bound is left as it is.
/// </para>
/// </remarks>
internal static class DatePartInMemory
{
    /// <summary>Calls the part numbered <paramref name="part"/> on <paramref name="value"/> in memory.</summary>
    public static TOut Of<T, TOut>(T value, int part) => ((Func<T, TOut>)Compiled[part])(value);

    /// <summary>Calls the part numbered <paramref name="part"/> on <paramref name="value"/> and an argument in memory.</summary>
    public static TOut Of<T, TA, TOut>(T value, TA argument, int part) => ((Func<T, TA, TOut>)Compiled[part])(value, argument);

    /// <summary>Calls the part numbered <paramref name="part"/> on <paramref name="value"/> and two arguments in memory.</summary>
    public static TOut Of<T, TA, TB, TOut>(T value, TA first, TB second, int part) => ((Func<T, TA, TB, TOut>)Compiled[part])(value, first, second);

    private static readonly MethodInfo[] OfMethods =
        [.. typeof(DatePartInMemory).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == nameof(Of)).OrderBy(m => m.GetParameters().Length)];

    /// <summary>
    /// The number of each member's delegate, which the query carries in its place: EF Core refuses a delegate as a constant of
    /// a client projection, and one number per member keeps a query marked twice one query in its cache.
    /// </summary>
    private static readonly ConcurrentDictionary<(MemberInfo, bool, bool, string), int> Parts = new();

    private static readonly List<Delegate> Delegates = [];

    private static readonly Lock DelegatesLock = new();

    private static Delegate[] Compiled = [];

    /// <summary>The member of each number, whether it is read of a condition, <c>(test ? a : b).Hour</c>, and whether it is a side of a comparison.</summary>
    private static readonly ConcurrentDictionary<int, (MemberInfo Member, bool OfACondition, bool Compared)> Members = new();

    private static int Number(MemberInfo member, bool ofACondition, bool compared, IEnumerable<Type> signature, Func<Delegate> compile)
        // The delegate is of the value, the other arguments and the result, each as the query has it: a lifted
        // LocalDate? + LocalTime? is another delegate than LocalDate? + LocalTime (review of PR #1102).
        => Parts.GetOrAdd((member, ofACondition, compared, string.Join('|', signature.Select(t => t.AssemblyQualifiedName ?? t.ToString()))), _ =>
        {
            lock (DelegatesLock)
            {
                Delegates.Add(compile());
                Compiled = [.. Delegates];
                Members[Delegates.Count - 1] = (member, ofACondition, compared);
                return Delegates.Count - 1;
            }
        });

    /// <summary>The number of the part numbered by the key, lifted: <see langword="null"/> where the value it reads is.</summary>
    private static readonly ConcurrentDictionary<int, int> LiftedParts = new();

    private static int Lifted(int part, Type[] arguments, Type result)
        => LiftedParts.GetOrAdd(part, _ =>
        {
            ParameterExpression[] parameters = [.. arguments.Select((t, i) => Expression.Parameter(t, "a" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)))];
            Delegate inner;
            lock (DelegatesLock) inner = Delegates[part];
            var body = Expression.Condition(Expression.Equal(parameters[0], Expression.Constant(null, parameters[0].Type)), Expression.Constant(null, result),
                Expression.Convert(Expression.Invoke(Expression.Constant(inner), parameters), result));
            var compiled = Expression.Lambda(body, parameters).Compile();
            lock (DelegatesLock)
            {
                Delegates.Add(compiled);
                Compiled = [.. Delegates];
                Members[Delegates.Count - 1] = Members[part];
                return Delegates.Count - 1;
            }
        });

    /// <summary><paramref name="query"/> with the members above marked where they read a bound.</summary>
    public static Expression Mark(Expression query)
        // A query that reads no bound is left as it is, and so is one whose last operator is no Select.
        => new PlaceSearch().Finds(query) && Final(query, out var valuesFirst) is { } final ? new Marker(final, valuesFirst, AskedInSql.In(query, final)).Visit(query)! : query;

    /// <summary>
    /// Under Npgsql's legacy timestamp behaviour a marked part is computed in memory only where 10.8.0 did, which is where Npgsql has no
    /// translation for the value as it stands. Where it has one the part runs in SQL, as the operators around it do (#1055).
    /// </summary>
    internal sealed class Translator(IServiceProvider services) : IMethodCallTranslator
    {
        /// <inheritdoc />
        public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
        {
            if (!TimestampAtUtc.Legacy || method.DeclaringType != typeof(DatePartInMemory) || arguments[^1] is not SqlConstantExpression { Value: int part }
             || !Members.TryGetValue(part, out var marked) || !IsAsNpgsqlHasIt(marked.Member)) return null;

            // A DateTimeOffset SQL returns has the local offset. One of a JSON document keeps its own, and UtcDateTime brought together with a
            // clock time is the session's: their time of day is asked of SQL. So is that of one side of a comparison, whose other side is SQL's.
            if (!marked.Compared && marked.Member.DeclaringType == typeof(DateTimeOffset)
             && !TimestampAtUtc.Reads(arguments[0], part => part is JsonScalarExpression or SqlParameterExpression or SqlConstantExpression { Value: DateTimeOffset })
             && !(TimestampAtUtc.ReadsBothKinds(arguments[0]) && TimestampAtUtc.Reads(arguments[0], part => part is ColumnExpression column && StoredInfinityPart.Underlying(column.Type) == typeof(DateTimeOffset)))) return null;

            // EF Core reads a member of a condition arm by arm.
            var condition = marked.OfACondition && arguments[0] is CaseExpression { Operand: null, ElseResult: not null } chosen ? chosen : null;
            SqlExpression[] values = condition is null ? [arguments[0]] : [.. condition.WhenClauses.Select(clause => clause.Result), condition.ElseResult!];
            IReadOnlyList<SqlExpression> given = [.. arguments.Skip(1).SkipLast(1)];

            // In memory EF Core reads a value as what Npgsql types it, and has no conversion from the DateTimeOffset of UtcDateTime.
            if (!values.All(value => StoredInfinityPartTranslator.IsNpgsqls(services, value, marked.Member, given, logger))
             && !(marked.Member.DeclaringType == typeof(DateTime) && values.Any(value => StoredInfinityPart.Underlying(value.Type) == typeof(DateTimeOffset)))) return null;

            // A step of one of both kinds of timestamp is converted in the session's time zone, where a step from the first or last clock
            // time leaves what a DateTime holds: it stays as 10.8.0 asked it.
            var parts = values.Select(value => StoredInfinityPartTranslator.Translated(services, value, marked.Member, given, logger, asNpgsql: marked.Member is MethodInfo step && IsStep(step) && TimestampAtUtc.ReadsBothKinds(arguments[0])))
                              .OfType<SqlExpression>().ToList();
            return parts.Count != values.Length ? null
                 : condition is null            ? parts[0]
                 : services.GetRequiredService<ISqlExpressionFactory>().Case([.. condition.WhenClauses.Select((clause, i) => new CaseWhenClause(clause.Test, parts[i]))], parts[^1]);
        }
    }

    // ---- which members --------------------------------------------------------------------------------------------

    internal enum Kind
    {
        /// <summary>Not marked.</summary>
        None,

        /// <summary>Of a step of a bound, in every clause.</summary>
        ZoneOrPeriod,

        /// <summary>Of a bound or a step of one, in every clause.</summary>
        Text,

        /// <summary>Of a bound or a step of one, in a final <c>Select</c> only.</summary>
        BeyondTheStore,

        /// <summary>
        /// Of a value that reads a bound, in a final <c>Select</c> under Npgsql's legacy timestamp behaviour only: in memory where Npgsql does not
        /// translate it, as in 10.8.0, which <see cref="Translator"/> says (#1055).
        /// </summary>
        LocalPart
    }

    private static Kind KindOf(MemberInfo member) => member switch
    {
        MethodInfo { Name: nameof(DateTime.ToString) } m when m.DeclaringType == typeof(DateTime) || m.DeclaringType == typeof(DateTimeOffset) => Kind.Text,
        MethodInfo { Name: nameof(DateTime.ToUniversalTime) or nameof(DateTime.ToLocalTime) } m when m.DeclaringType == typeof(DateTime) || m.DeclaringType == typeof(DateTimeOffset)
            => Kind.ZoneOrPeriod,
        MethodInfo { Name: var name } m when m.DeclaringType == typeof(TimeZoneInfo) && name.StartsWith("ConvertTime", StringComparison.Ordinal) => Kind.ZoneOrPeriod,
        // There a DateTime is the process's local clock time, and SQL reads the parts of a timestamptz column in UTC (#1055).
        PropertyInfo p when TimestampAtUtc.Legacy && p.DeclaringType == typeof(DateTime) => Kind.LocalPart,
        MethodInfo m when TimestampAtUtc.Legacy && IsStep(m) => Kind.LocalPart,
        PropertyInfo { Name: nameof(DateTime.TimeOfDay) } p when p.DeclaringType == typeof(DateTime) || p.DeclaringType == typeof(DateTimeOffset) => Kind.BeyondTheStore,
        _ => Registered.TryGetValue(member, out var registered) ? registered : Kind.None
    };

    /// <summary>Whether <paramref name="member"/> is computed in memory only where 10.8.0 did, under Npgsql's legacy timestamp behaviour (<see cref="Translator"/>).</summary>
    private static bool IsAsNpgsqlHasIt(MemberInfo member)
        => TimestampAtUtc.Legacy && (member.DeclaringType == typeof(DateTime) || member.DeclaringType == typeof(DateTimeOffset)) 
        && (member is PropertyInfo || member.Name == nameof(DateTime.ToLocalTime) || member is MethodInfo method && IsStep(method));

    /// <summary>Whether <paramref name="method"/> moves a <see cref="DateTime"/> by a span of time.</summary>
    private static bool IsStep(MethodInfo method)
        => method.DeclaringType == typeof(DateTime) && method.ReturnType == typeof(DateTime)
        && (method.Name.StartsWith("Add", StringComparison.Ordinal) || method.Name == nameof(DateTime.Subtract));

    /// <summary>The members a satellite adds: NodaTime's <c>LocalDate - LocalDate</c> and <c>At(time)</c>.</summary>
    private static readonly ConcurrentDictionary<MemberInfo, Kind> Registered = new();

    /// <summary>Registers <paramref name="member"/> as one of <paramref name="kind"/>. Idempotent.</summary>
    internal static void Register(MemberInfo member, Kind kind) => Registered[member] = kind;

    // ---- the final Select -----------------------------------------------------------------------------------------

    /// <summary>
    /// The selector of the query's last <c>Select</c>, past the operators that keep its rows as they are. Under Npgsql's legacy timestamp
    /// behaviour also past <c>Distinct()</c>, <c>DefaultIfEmpty()</c>, <c>Reverse()</c> and an ordering by something else, which EF Core runs over the values a part is computed from: there
    /// <paramref name="valuesFirst"/> is set, and only what 10.8.0 computed in memory is (#1055).
    /// </summary>
    private static LambdaExpression? Final(Expression query, out bool valuesFirst)
    {
        valuesFirst = false;
        var keys = new List<LambdaExpression>();
        for (var depth = 0; depth < 64; depth++)
        {
            if (query is not MethodCallExpression { Method: { } method } call || method.DeclaringType != typeof(Queryable) && method.DeclaringType != typeof(Enumerable) || call.Arguments.Count == 0)
                return null;
            if (method.Name == nameof(Queryable.Select) && call.Arguments.Count == 2 && Unquote(call.Arguments[1]) is { Parameters.Count: 1 } lambda)
                return keys.Any(key => new PlaceSearch().Finds(new ProjectionMember().Visit(new Substitute(key.Parameters[0], lambda.Body).Visit(key.Body)))) ? null : lambda;
            // A key is asked in SQL: one that reads what the selector would compute in memory leaves all of it there.
            if (TimestampAtUtc.Legacy && call.Arguments.Count == 2 && Unquote(call.Arguments[1]) is { Parameters.Count: 1 } key
             && method.Name is nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending) or nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending))
                keys.Add(key);
            else if (TimestampAtUtc.Legacy && method.Name is (nameof(Queryable.Distinct) or nameof(Queryable.DefaultIfEmpty) or nameof(Queryable.Reverse)) && call.Arguments.Count == 1)
                valuesFirst = true;
            else if (method.Name is not (nameof(Queryable.First) or nameof(Queryable.FirstOrDefault) or nameof(Queryable.Single) or nameof(Queryable.SingleOrDefault)
                                    or nameof(Queryable.Last) or nameof(Queryable.LastOrDefault) or nameof(Queryable.ElementAt) or nameof(Queryable.ElementAtOrDefault)
                                    or nameof(Queryable.Take) or nameof(Queryable.Skip) or nameof(Queryable.AsQueryable)))
                return null;
            query = call.Arguments[0];
        }

        return null;
    }

    private static LambdaExpression? Unquote(Expression expression)
        => expression is UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression quoted } ? quoted : expression as LambdaExpression;

    // ---- marking --------------------------------------------------------------------------------------------------

    /// <summary>The values of the array <paramref name="value"/> picks one of, as <c>new[] { a, b }.Max()</c> does.</summary>
    private static IReadOnlyList<Expression> Listed(Expression value)
        => value switch
        {
            MethodCallExpression { Object: { } stepped }      => Listed(stepped),
            MethodCallExpression { Arguments: [var source] }  => Listed(source),
            // What EF Core makes of an array written out in a query, before this sees it.
            InlineQueryRootExpression { Values: var members } => members,
            _                                                 => []
        };

    /// <summary>Whether <paramref name="value"/> is <c>bound ?? other</c>, which EF Core reads as the <see cref="DateTime"/> the bound is.</summary>
    private static bool IsTypedByABound(Expression value)
    {
        while (value is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var converted }) value = converted;
        return value is BinaryExpression { NodeType: ExpressionType.Coalesce, Left: var first } && !new InstantSearch().Finds(first) && new PlaceSearch().Finds(first);
    }

    /// <summary>Whether <paramref name="value"/> is read through a <see cref="DateTimeOffset"/>, as <c>UtcDateTime</c>, whose SQL Npgsql types as one.</summary>
    private static bool IsOfAnInstant(Expression value) => value is MemberExpression { Expression.Type: var through } && through == typeof(DateTimeOffset);

    /// <summary>Whether <paramref name="value"/> is a <see cref="DateTime"/> Npgsql may type as the <see cref="DateTimeOffset"/> it is read from (#1055).</summary>
    private static bool IsReadThroughAnInstant(Expression value) => !TimestampAtUtc.Legacy && value.Type == typeof(DateTime) && new InstantSearch().Finds(value);

    private sealed class Marker(LambdaExpression? final, bool valuesFirst, IReadOnlyList<LambdaExpression> asked) : ExpressionVisitor
    {
        /// <summary>The most alternatives a value is followed through, one per side of each set operation it reads.</summary>
        private const int MostAlternatives = 32;

        /// <summary>What each lambda parameter stands for: the elements of the sequence its operator reads, one per side.</summary>
        private readonly Dictionary<ParameterExpression, Expression[]> _elements = [];

        private int _inFinal;

        /// <summary>The operator calls inside the final selector that another operator reads: not the last of their chain.</summary>
        private readonly HashSet<Expression> _read = [];

        /// <summary>The selectors of the collections the final selector projects, which EF Core computes on the client as it does the final one.</summary>
        private readonly HashSet<LambdaExpression> _projected = [];

        private static bool IsOperator(Expression? expression)
            => expression is MethodCallExpression { Method.DeclaringType: var declaring, Arguments.Count: > 0 } && (declaring == typeof(Queryable) || declaring == typeof(Enumerable));

        /// <summary>
        /// A lambda inside the final selector is an operator's of a subquery: a predicate of <c>Count</c> or <c>Any</c>, the selector
        /// of a <c>Max</c> over a group, a question of a set's elements. EF Core writes those in SQL and cannot call a member in
        /// memory there, so nothing is marked in them, and their SQL runs as a plain column's does (third review of PR #1102).
        /// The selector of a collection the final selector projects is computed on the client, as the final one is.
        /// </summary>
        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            if (_inFinal == 0 || _projected.Contains(node)) return base.VisitLambda(node);
            var inFinal = _inFinal;
            _inFinal = 0;
            try { return base.VisitLambda(node); }
            finally { _inFinal = inFinal; }
        }

        /// <summary>
        /// An operand of an operator inside the final selector that is no lambda: the item of a <c>Contains</c>, the second side
        /// of a <c>Union</c>, the count of a <c>Take</c>. EF Core writes it in SQL with its operator, so nothing is marked in it
        /// (fourth review of PR #1102).
        /// </summary>
        private Expression Operand(Expression operand)
        {
            var inFinal = _inFinal;
            _inFinal = 0;
            try { return Visit(operand)!; }
            finally { _inFinal = inFinal; }
        }

        /// <summary>Whether <paramref name="source"/> is an array written out in the query, whose values the operator over it reads in SQL.</summary>
        private static bool IsWrittenOut(Expression source)
            => source is NewArrayExpression or InlineQueryRootExpression || source is MethodCallExpression { Method.Name: nameof(Queryable.AsQueryable), Arguments: [var written] } && IsWrittenOut(written);

        /// <summary>Notes what <paramref name="last"/>, the last operator of a chain inside the final selector, projects.</summary>
        private void Chain(MethodCallExpression last)
        {
            for (Expression source = last.Arguments[0]; IsOperator(source); source = ((MethodCallExpression)source).Arguments[0]) _read.Add(source);

            // Past the operators that hand the projected rows on as they are, or one of them: EF Core computes the selector of a
            // single row on the client too (fourth review of PR #1102). With a predicate or a default they are not of this kind.
            Expression top = last;
            while (top is MethodCallExpression { Method.Name: var name } kept && IsOperator(kept.Arguments[0]) && name switch
                   {
                       nameof(Enumerable.ToList) or nameof(Enumerable.ToArray) or nameof(Enumerable.ToHashSet) or nameof(Enumerable.AsEnumerable) or nameof(Queryable.AsQueryable)
                           or nameof(Queryable.First) or nameof(Queryable.FirstOrDefault) or nameof(Queryable.Single) or nameof(Queryable.SingleOrDefault)
                           or nameof(Queryable.Last) or nameof(Queryable.LastOrDefault) => kept.Arguments.Count == 1,
                       nameof(Queryable.Take) or nameof(Queryable.Skip) or nameof(Queryable.ElementAt) or nameof(Queryable.ElementAtOrDefault) => kept.Arguments.Count == 2,
                       _ => false
                   })
                top = kept.Arguments[0];
            if (top is MethodCallExpression { Method.Name: nameof(Queryable.Select), Arguments.Count: 2 } select && Unquote(select.Arguments[1]) is { Parameters.Count: 1 } selector)
                _projected.Add(selector);
        }

        public override Expression? Visit(Expression? node)
        {
            if (node is null || final is null || !ReferenceEquals(node, final.Body)) return base.Visit(node);
            _inFinal++;
            try { return base.Visit(node); }
            finally { _inFinal--; }
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if ((node.Method.DeclaringType == typeof(Queryable) || node.Method.DeclaringType == typeof(Enumerable)) && node.Arguments.Count > 1)
            {
                var source = Elements(node.Arguments[0]);
                foreach (var argument in node.Arguments.Skip(1))
                    if (Unquote(argument) is { Parameters.Count: > 0 } lambda) _elements[lambda.Parameters[0]] = source;
            }

            if (_inFinal > 0 && node.Arguments.Count(argument => argument.Type == typeof(string)) + (node.Object?.Type == typeof(string) ? 1 : 0) > 1) Compared(node);

            if (_inFinal > 0 && IsOperator(node))
            {
                if (!_read.Contains(node)) Chain(node);
                return node.Update(null, node.Arguments.Select((argument, i) => i == 0 && !IsWrittenOut(argument) || Unquote(argument) is not null ? Visit(argument)! : Operand(argument)));
            }

            var visited = (MethodCallExpression)base.VisitMethodCall(node);
            if (_inFinal == 0 || _compared.Contains(node)) return visited;
            // An expression tree calls a DateTimeOffset's ToString() as Object.ToString().
            if (visited is { Method.Name: nameof(ToString), Object.Type: var type, Arguments.Count: 0 } && (type == typeof(DateTime) || type == typeof(DateTimeOffset))
             && Mark(visited, type.GetMethod(nameof(ToString), Type.EmptyTypes)!, Kind.Text, visited.Object, []) is { } text)
                return text;
            // Under the legacy timestamp behaviour both conversions of ToLocalTime().ToUniversalTime() are PostgreSQL's, as in 10.8.0 (#1055).
            if (TimestampAtUtc.Legacy && (node.Method.Name is nameof(DateTime.ToUniversalTime) ? node.Object : node.Method.Name is nameof(TimeZoneInfo.ConvertTimeToUtc) ? node.Arguments[0] : null)
                is { } converted && (converted is MethodCallExpression { Method.Name: nameof(DateTime.ToLocalTime) } || LocalClockValue.IsTheMomentOfAClockTime(converted))) return visited;
            return KindOf(visited.Method) is var kind and not Kind.None && Mark(visited, visited.Method, kind, visited.Object, visited.Arguments) is { } marked ? marked : visited;
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            var visited = base.VisitMember(node);
            return _inFinal > 0 && visited is MemberExpression { Expression: { } instance } access && KindOf(access.Member) is var kind and not Kind.None
                && Mark(access, access.Member, kind, instance, []) is { } marked
                       ? marked
                       : visited;
        }

        protected override Expression VisitUnary(UnaryExpression node)
        {
            var visited = base.VisitUnary(node);
            // (TimeSpan?)bound.Value.TimeOfDay: EF Core has removed the null test around it (bound == null ? null : …), which SQL
            // answers by itself, so the part is called lifted: NULL where the value it reads is (review of PR #1102).
            return visited is UnaryExpression { NodeType: ExpressionType.Convert, Operand: MethodCallExpression { Method.IsGenericMethod: true } call } convert
                && OfMethods.Contains(call.Method.GetGenericMethodDefinition())
                && Nullable.GetUnderlyingType(convert.Type) == call.Type && Nullable.GetUnderlyingType(call.Arguments[0].Type) is not null
                && call.Arguments[^1] is ConstantExpression { Value: int part }
                       ? Expression.Call(call.Method.GetGenericMethodDefinition().MakeGenericMethod([.. call.Method.GetGenericArguments()[..^1], convert.Type]),
                           [.. call.Arguments.Take(call.Arguments.Count - 1), Expression.Constant(Lifted(part, [.. call.Method.GetGenericArguments()[..^1]], convert.Type))])
                       : visited;
        }

        /// <summary>
        /// How many comparisons what is visited stands in, under the legacy timestamp behaviour. 10.8.0 read both sides of one in SQL, on the session's clock: with one of them in memory
        /// two parts of one value were not equal (#1055).
        /// </summary>
        private int _comparing;

        /// <summary>The texts of a bound that are compared with a plain column's: PostgreSQL writes both, as in 10.8.0 (#1055).</summary>
        private readonly HashSet<Expression> _compared = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Notes the texts <paramref name="comparison"/> reads, where one is a plain column's. PostgreSQL writes that one, and .NET would write the bound's:
        /// two texts of one value were never equal then (#1055).
        /// </summary>
        private void Compared(Expression comparison)
        {
            var search = new TextSearch();
            var texts  = search.In(comparison);
            // Under the legacy timestamp behaviour a DateTime's text can be of another clock on each side, and 10.8.0 compared PostgreSQL's two.
            if (TimestampAtUtc.Legacy || texts.Any(text => !Resolve(text.Object!, 0).Any(side => new PlaceSearch().Finds(side)))) _compared.UnionWith(texts);
            // So are two conversions to local time or to UTC: one that stays in SQL is made on the session's clock, and .NET would make the other on the process's.
            if (!TimestampAtUtc.Legacy && search.Conversions.Count > 1) _compared.UnionWith(search.Conversions);
        }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (_inFinal > 0 && node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual) Compared(node);
            var comparing = TimestampAtUtc.Legacy && node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual ? 1 : 0;
            _comparing += comparing;
            var visited = base.VisitBinary(node);
            _comparing -= comparing;
            return _inFinal > 0 && visited is BinaryExpression { Method: { } method } binary && KindOf(method) is var kind and not Kind.None
                && Mark(binary, method, kind, null, [binary.Left, binary.Right]) is { } marked
                       ? marked
                       : visited;
        }

        /// <summary>The call of <see cref="Of{T, TOut}"/> that stands for <paramref name="node"/>, or <see langword="null"/> where it is not marked.</summary>
        private Expression? Mark(Expression node, MemberInfo member, Kind kind, Expression? instance, IReadOnlyList<Expression> arguments)
        {
            if (_comparing > 0 && !IsAsNpgsqlHasIt(member)) return null;

            // The value the member reads: the instance, or the first argument of a static one.
            var value = instance ?? (arguments.Count > 0 ? arguments[0] : null);
            List<Expression> rest = instance is null ? [.. arguments.Skip(1)] : [.. arguments];
            if (value is null || rest.Count > 2) return null;

            // x.V of a derived table is a column, and 10.8.0 read a part of one in SQL under the legacy timestamp behaviour (#1055).
            if (TimestampAtUtc.Legacy && LocalClockValue.Unmarked(value) is MemberExpression { Expression: ParameterExpression } && member is not PropertyInfo && member.DeclaringType != typeof(object) && kind != Kind.Text) return null;

            var sides = Resolve(value, 0);
            // The time of day of a DateTime converted to a DateTimeOffset was SQL's under the legacy timestamp behaviour: read back, its offset is the process's.
            if (TimestampAtUtc.Legacy && kind == Kind.BeyondTheStore && value is UnaryExpression { NodeType: ExpressionType.Convert, Operand.Type: var made } && value.Type == typeof(DateTimeOffset) && made == typeof(DateTime)) return null;

            if (IsAsNpgsqlHasIt(member) && (AskedInSql.Contains(asked, node) || valuesFirst && member.DeclaringType == typeof(DateTimeOffset))) return null;
            if (IsAsNpgsqlHasIt(member))
                return sides.Any(side => new PlaceSearch().Finds(side)) ? Call() : null;

            if (valuesFirst) return null;

            if (!sides.Any(side => new PlaceSearch().Finds(side) && (kind != Kind.ZoneOrPeriod || IsStep(side)))) return null;

            // A value computed by an operator, LocalDate - Period, or read through a DateTimeOffset's DateTime (AT TIME ZONE, which
            // Npgsql reads as NodaTime's LocalDateTime) is one Npgsql cannot read back as its type: it stays in SQL.
            if (kind == Kind.BeyondTheStore && (sides.Any(side => new OperatorSearch().Finds(side)) || IsOfAnInstant(value)))
                return null;

            // The local time of a clock time's moment is that clock time: both conversions are PostgreSQL's, on one clock, as in 10.8.0. The moment alone is
            // the session's, and .NET would convert it back on the process's (#1055).
            if (member.Name == nameof(DateTime.ToLocalTime) && !TimestampAtUtc.Legacy && LocalClockValue.IsTheMomentOfAClockTime(value)) return null;

            // A step of UtcDateTime ?? bound is the session's clock time, which the conversion in SQL reads on that clock too (#1055).
            if (LocalClockValue.IsMarked(value) && new InstantSearch().Finds(value)) return null;

            // Under the legacy timestamp behaviour the greatest of an array is typed by its first value: where that is a UtcDateTime, EF Core cannot read it as a DateTime (#1055).
            if (TimestampAtUtc.Legacy && Listed(value) is [var first, ..] && IsOfAnInstant(first)) return null;

            return Call();

            Expression Call()
            {
                // The value is read in SQL as a nullable, so a row whose bound is NULL reads (a conditional around the part skips the call).
                // One typed by UtcDateTime is read as what it is: EF Core has no conversion from a DateTimeOffset to a DateTime? (#1055).
                var read = TimestampAtUtc.Legacy && new InstantSearch().Finds(value) && (kind != Kind.Text || IsTypedByABound(value)) ? value.Type
                         : value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null ? typeof(Nullable<>).MakeGenericType(value.Type) : value.Type;
                var part = Number(member, TimestampAtUtc.Legacy && LocalClockValue.IsACondition(value) && !(_comparing > 0 && value is MemberExpression { Member.Name: nameof(Nullable<int>.Value) }), _comparing > 0, [read, .. rest.Select(r => r.Type), node.Type], () => Compile(node, value.Type, read, rest));
                var call = OfMethods[rest.Count].MakeGenericMethod([read, .. rest.Select(r => r.Type), node.Type]);
                return Expression.Call(call, [read == value.Type ? value : IsReadThroughAnInstant(value) || value.Type == typeof(DateTime) && Resolve(value, 0).Any(IsReadThroughAnInstant) ? LocalClockValue.ReadAsNullable(value) : Expression.Convert(value, read), .. rest, Expression.Constant(part)]);
            }
        }

        /// <summary><paramref name="node"/> as a delegate of the value it reads, as <paramref name="read"/>, and its other arguments.</summary>
        private static Delegate Compile(Expression node, Type value, Type read, IReadOnlyList<Expression> rest)
        {
            ParameterExpression[] parameters =
                [.. new[] { read }.Concat(rest.Select(r => r.Type)).Select((t, i) => Expression.Parameter(t, "a" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)))];
            Expression self = read == value ? parameters[0] : Expression.Convert(parameters[0], value);
            Expression body = node switch
            {
                MethodCallExpression { Object: null } call => Expression.Call(call.Method, [self, .. parameters.Skip(1)]),
                MethodCallExpression call                  => Expression.Call(self, call.Method, parameters.Skip(1)),
                MemberExpression access                    => Expression.MakeMemberAccess(self, access.Member),
                BinaryExpression binary                    => Expression.MakeBinary(binary.NodeType, self, parameters[1], binary.IsLiftedToNull, binary.Method),
                _                                          => throw new InvalidOperationException("Unreachable: only calls, members and operators are marked.")
            };
            // The value is read as a nullable, and is NULL where an outer join has no row for it: EF Core has removed the null test
            // the query wrote around it (b == null ? null : b.Text), so the part answers the default of its type there, as a
            // column read through the join does (fifth review of PR #1102).
            if (read != value) body = Expression.Condition(Expression.Equal(parameters[0], Expression.Constant(null, read)), Expression.Default(body.Type), body);
            return Expression.Lambda(body, parameters).Compile();
        }

        // ---- where a value comes from -----------------------------------------------------------------------------

        /// <summary>
        /// The expressions each element of <paramref name="source"/> is, as far as the operators before it say, one per side of
        /// a set operation; a row of the sequence where they say nothing, such as a table's.
        /// </summary>
        private static Expression[] Elements(Expression source)
        {
            for (var depth = 0; depth < 64; depth++)
            {
                if (source is not MethodCallExpression { Method: { } method } call || method.DeclaringType != typeof(Queryable) && method.DeclaringType != typeof(Enumerable)
                 || call.Arguments.Count == 0)
                    return Row(source);

                if (method.Name is nameof(Queryable.Select) && call.Arguments.Count == 2 && Unquote(call.Arguments[1]) is { Parameters.Count: 1 } selector)
                    return Each(Elements(call.Arguments[0]), element => new Substitute(selector.Parameters[0], element).Visit(selector.Body)!, call);

                if (method.Name is nameof(Queryable.Concat) or nameof(Queryable.Union) or nameof(Queryable.Intersect) or nameof(Queryable.Except) && call.Arguments.Count == 2)
                    return [.. Elements(call.Arguments[0]).Concat(Elements(call.Arguments[1])).Take(MostAlternatives)];

                // A group's key is its key selector's value of the rows it groups.
                if (method.Name is nameof(Queryable.GroupBy) && call.Arguments.Count is 2 or 3
                 && Unquote(call.Arguments[1]) is { Parameters.Count: 1 } key && ElementType(call.Type) is { IsGenericType: true } grouping
                 && grouping.GetGenericTypeDefinition() == typeof(IGrouping<,>))
                {
                    var carrier = typeof(Group<,>).MakeGenericType(grouping.GetGenericArguments());
                    var keyOf   = carrier.GetProperty(nameof(Group<int, int>.Key))!;
                    return Each(Elements(call.Arguments[0]),
                        element => Expression.New(carrier.GetConstructors()[0], [new Substitute(key.Parameters[0], element).Visit(key.Body)!], keyOf), call);
                }

                // Only an operator that keeps its rows (Where, OrderBy, Distinct, Take…) hands its source's elements on; a join's are
                // rows of their own.
                if (ElementType(call.Type) is not { } kept || kept != ElementType(call.Arguments[0].Type)) return Row(call);

                source = call.Arguments[0];
            }

            return Row(source);
        }

        /// <summary>Each element made from <paramref name="elements"/>; a row of <paramref name="call"/>'s own where none can be followed.</summary>
        private static Expression[] Each(Expression[] elements, Func<Expression, Expression> make, Expression call)
        {
            var made = new List<Expression>();
            foreach (var element in elements)
            {
                // A projection over an element it cannot follow is a row of its own.
                try { made.Add(make(element)); }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return Row(call); }
            }

            return made.Count == 0 ? Row(call) : [.. made];
        }

        private static Expression[] Row(Expression source) => ElementType(source.Type) is { } element ? [Expression.Parameter(element, "row")] : [];

        private static Type? ElementType(Type sequence)
            => sequence.GetInterfaces().Append(sequence).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];

        /// <summary>Whether <paramref name="resolved"/> is a part computed from a bound rather than the bound itself.</summary>
        private static bool IsStep(Expression resolved)
        {
            while (true)
            {
                resolved = LocalClockValue.Unmarked(resolved);
                if (resolved is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert) resolved = convert.Operand;
                else if (resolved is MemberExpression { Member.Name: nameof(Nullable<int>.Value), Expression: { } nullable } && Nullable.GetUnderlyingType(nullable.Type) is not null) resolved = nullable;
                else break;
            }

            // The bound itself, carried by ??, ?: or a subquery, is no step.
            return resolved switch
            {
                MethodCallExpression call when TemporalOrigin.IsPlace(call) => false,
                MethodCallExpression { Method.DeclaringType: var owner } when owner == typeof(Queryable) || owner == typeof(Enumerable) => false,
                BinaryExpression { NodeType: ExpressionType.Coalesce } or ConditionalExpression => false,
                _ => true
            };
        }

        /// <summary>
        /// <paramref name="value"/> once for each side it can be read from, with each lambda parameter replaced by what it stands
        /// for and a member of a projection by its value. A side that cannot be rebuilt is read as it is written: a bound in it is
        /// still found, and no other is invented.
        /// </summary>
        private List<Expression> Resolve(Expression value, int depth)
        {
            if (depth > 16) return [value];
            var sides = new List<Expression> { value };
            foreach (var parameter in new ParameterSearch().In(value))
            {
                if (!_elements.TryGetValue(parameter, out var elements) || elements.Length == 0) continue;
                var next = new List<Expression>();
                foreach (var side in sides)
                    foreach (var element in elements)
                        foreach (var resolved in Resolve(element, depth + 1))
                        {
                            if (next.Count >= MostAlternatives) break;
                            try { next.Add(new Substitute(parameter, resolved).Visit(side)!); }
                            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { next.Add(side); }
                        }

                sides = next.Count == 0 ? sides : next;
            }

            return [.. sides.Select(side =>
            {
                try { return new ProjectionMember().Visit(side)!; }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return side; }
            })];
        }
    }

    /// <summary>A group as a value: its key. It stands for an <see cref="IGrouping{TKey, TElement}"/> while a value is followed, and is never run.</summary>
    private sealed class Group<TKey, TElement>(TKey key) : IGrouping<TKey, TElement>
    {
        public TKey Key { get; } = key;

        public IEnumerator<TElement> GetEnumerator() => throw new InvalidOperationException("Unreachable: a group is only read for its key.");

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// The members a query asks of a bound in SQL, outside its final selector: EF Core makes <c>Where(r => r.X.Hour == 3)</c> of
    /// <c>Select(r => r.X.Hour).First(h => h == 3)</c>. Computed in memory as well, the selector would return another value than the one found (#1055).
    /// </summary>
    private sealed class AskedInSql(LambdaExpression final) : ExpressionVisitor
    {
        private readonly List<LambdaExpression> _asked = [];

        private ParameterExpression? _row;

        public static IReadOnlyList<LambdaExpression> In(Expression query, LambdaExpression final)
        {
            if (!TimestampAtUtc.Legacy) return [];
            var search = new AskedInSql(final);
            search.Visit(query);
            return search._asked;
        }

        public static bool Contains(IReadOnlyList<LambdaExpression> asked, Expression member)
            => asked.Count > 0 && new ParameterSearch().In(member) is [var row] && Expression.Lambda(member, row) is var one && asked.Any(other => ExpressionEqualityComparer.Instance.Equals(one, other));

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            if (ReferenceEquals(node, final)) return node;
            var row = _row;
            _row = node.Parameters is [var only] ? only : null;
            try { return base.VisitLambda(node); }
            finally { _row = row; }
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            Ask(node, node.Member);
            return base.VisitMember(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            Ask(node, node.Method);
            return base.VisitMethodCall(node);
        }

        private void Ask(Expression node, MemberInfo member)
        {
            if (_row is not null && IsAsNpgsqlHasIt(member) && new PlaceSearch().Finds(node)) _asked.Add(Expression.Lambda(node, _row));
        }
    }

    /// <summary>The parameters an expression reads, each once, outside the lambdas it holds.</summary>
    private sealed class ParameterSearch : ExpressionVisitor
    {
        private readonly List<ParameterExpression> _found = [];
        private readonly HashSet<ParameterExpression> _own = [];

        public List<ParameterExpression> In(Expression expression)
        {
            Visit(expression);
            return _found;
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            _own.UnionWith(node.Parameters);
            return base.VisitLambda(node);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (!_own.Contains(node) && !_found.Contains(node)) _found.Add(node);
            return node;
        }
    }

    /// <summary>Replaces one parameter.</summary>
    private sealed class Substitute(ParameterExpression parameter, Expression replacement) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == parameter ? replacement : node;
    }

    /// <summary>Reads a member of an object a projection makes, <c>new P { V = x }.V</c>, as <c>x</c>.</summary>
    private sealed class ProjectionMember : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            var instance = Visit(node.Expression);
            var name     = node.Member.Name;
            return instance switch
            {
                MemberInitExpression init when init.Bindings.OfType<MemberAssignment>().FirstOrDefault(b => b.Member.Name == name) is { } assignment => assignment.Expression,
                NewExpression { Members: { } members } created when members.ToList().FindIndex(m => m.Name == name || m.Name == "get_" + name) is var index and >= 0
                    => created.Arguments[index],
                _ => node.Update(instance)
            };
        }
    }

    /// <summary>Whether an expression computes with an operator method, such as <c>LocalDate - Period</c>.</summary>
    private sealed class OperatorSearch : ExpressionVisitor
    {
        private bool _found;

        public bool Finds(Expression expression)
        {
            Visit(expression);
            return _found;
        }

        public override Expression? Visit(Expression? node) => _found ? node : base.Visit(node);

        protected override Expression VisitBinary(BinaryExpression node)
        {
            _found |= node.Method is not null && node.NodeType is ExpressionType.Add or ExpressionType.Subtract;
            return base.VisitBinary(node);
        }
    }

    /// <summary>Whether <paramref name="value"/> is a <see cref="DateTime"/> read of a range or a set alone, chosen from no other and through no <see cref="DateTimeOffset"/> (#1055).</summary>
    internal static bool IsOfABound(Expression value)
        => value.Type == typeof(DateTime) && new PlaceSearch().Finds(value) && !new InstantSearch().Finds(value) && !LocalClockValue.IsChosen(value);

    /// <summary>Whether an expression reads the clock time of a <see cref="DateTimeOffset"/>, as <c>UtcDateTime</c> does.</summary>
    private sealed class InstantSearch : ExpressionVisitor
    {
        private bool _found;

        public bool Finds(Expression expression)
        {
            Visit(expression);
            return _found;
        }

        public override Expression? Visit(Expression? node)
        {
            _found |= node is not null && IsOfAnInstant(node);
            return _found ? node : base.Visit(node);
        }
    }

    /// <summary>The texts of a <see cref="DateTime"/> or <see cref="DateTimeOffset"/> an expression reads: PostgreSQL writes them in SQL.</summary>
    private sealed class TextSearch : ExpressionVisitor
    {
        private readonly List<MethodCallExpression> _found = [];

        /// <summary>The conversions between local time and UTC, <c>x.ToLocalTime()</c> and <c>x.ToUniversalTime()</c>.</summary>
        public List<MethodCallExpression> Conversions { get; } = [];

        public List<MethodCallExpression> In(Expression expression)
        {
            Visit(expression);
            return _found;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node is { Method.Name: nameof(ToString), Object: { Type: var type }, Arguments.Count: 0 } && (type == typeof(DateTime) || type == typeof(DateTimeOffset))) _found.Add(node);
            if (node is { Method.Name: nameof(DateTime.ToLocalTime) or nameof(DateTime.ToUniversalTime), Object: not null }) Conversions.Add(node);
            return base.VisitMethodCall(node);
        }
    }

    /// <summary>Whether <paramref name="value"/> reads a bound, <c>Clamp</c> or an element.</summary>
    internal static bool ReadsAPlace(Expression value) => new PlaceSearch().Finds(value);

    /// <summary>Whether an expression reads a bound, <c>Clamp</c> or an element.</summary>
    private sealed class PlaceSearch : ExpressionVisitor
    {
        private bool _found;

        public bool Finds(Expression expression)
        {
            Visit(expression);
            return _found;
        }

        public override Expression? Visit(Expression? node) => _found ? node : base.Visit(node);

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            _found |= TemporalOrigin.IsPlace(node);
            return base.VisitMethodCall(node);
        }
    }
}
