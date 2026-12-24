using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

// ANY, ALL, ARRAY[…] and a row value are Npgsql's own nodes, and internal (EF1001): they are where Npgsql brings a bound
// and a column's elements to one type, which nothing else shows.
#pragma warning disable EF1001

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Converts between <c>timestamp</c>, which a <c>DateTimeRange</c> and a <c>DateTimeSet</c> hold, and <c>timestamptz</c>,
/// as which Npgsql stores a <see cref="DateTime"/> by default, in UTC: <c>x AT TIME ZONE 'UTC'</c> (#1026).
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL converts the pair by itself, in the session's time zone, where memory compares ticks: in a Berlin session
/// <c>Walls.Contains(r.Utc)</c> was false for the value the set holds, and <c>Walls.Add(r.Utc)</c> stored one an hour later.
/// Npgsql refuses the pair between its own columns (<c>NotSupportedException</c>), but does not know the mapping of a
/// range's bound or a set's element.
/// </para>
/// <para>
/// An operand of a range or set operation is converted where it is mapped (<see cref="Operand"/>). What EF Core builds
/// itself, a comparison, a list, <c>??</c>, a condition and a setter, is converted in the finished statement
/// (<see cref="Rewrite"/>), and only where one side comes from the library: a pair of plain columns is Npgsql's own. In
/// a list or a set operation such a pair is converted too where the statement reads a bound or an element, because what
/// reads the list compares it with one.
/// </para>
/// <para>
/// Not under Npgsql's <c>Npgsql.EnableLegacyTimestampBehavior</c> switch (#1086): there Npgsql reads a <c>timestamptz</c> as
/// the process's local clock time, so memory compares local times, which PostgreSQL's own conversion in the session's time
/// zone matches where the two zones are one. Nothing is converted then, and no step of a <see cref="DateTime"/> is moved to
/// UTC (<see cref="StepInUtc"/>); a <see cref="DateTimeOffset"/> is an instant in either mode, and its step still is.
/// </para>
/// </remarks>
internal static class TimestampAtUtc
{
    /// <summary>
    /// <paramref name="value"/> as the element a range or set holds under <paramref name="element"/>. One that holds another
    /// kind than it is declared as is left to <see cref="Rewrite"/>, which knows what it holds once its arms are brought to one type.
    /// </summary>
    public static SqlExpression Operand(SqlExpression value, RelationalTypeMapping? element, ISqlExpressionFactory sql)
        => !Legacy && element is not null && Kinds.None.Of(value) is { } held && held == Declared(value) && Kind(element) is { } wanted && held != wanted
               ? ClockOf(value) ?? AtUtc(value, element, sql)
               : value;

    /// <summary>
    /// <paramref name="value"/> as <see cref="Operand"/> gives it, and one of both kinds of timestamp, <c>r.Open.LowerBound() ?? r.CreatedAt</c>, as
    /// <paramref name="element"/> too: for a function that gives its operand back typed as the element (#1139).
    /// </summary>
    public static SqlExpression AsElement(SqlExpression value, RelationalTypeMapping? element, ISqlExpressionFactory sql)
        => !Legacy && element is not null && Kinds.None.Of(value) is { } held && Kind(element) is { } wanted && held != wanted
               ? AtUtc(value, element, sql)
               : value;

    /// <summary><paramref name="statement"/> with every mixed pair EF Core built over a bound or an element converted in UTC.</summary>
    public static Expression Rewrite(Expression statement, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        // The first step of the processor, so every later one meets the part a query means and no placeholder (#1011).
        statement = TemporalOrigin.Resolve(statement, sql, typeMappingSource);
        // A step from a bound is made in UTC before anything below compares it. Under the legacy switch a DateTime is read
        // as the process's clock, so only a DateTimeOffset's step is (#1092).
        // The local time a range or a set is asked with is converted in the session's time zone, and reads as none of theirs, but is beside one all the same.
        var bound   = !Legacy && (Reads(statement, IsOwn) || Operands.In(statement));
        var stepped = StepInUtc.Rewrite(statement, sql, typeMappingSource, dateTimes: !Legacy, bound);
        var (sources, reads) = (RowSources.ByAlias(stepped), ColumnReads.In(stepped));
        if (Legacy) return LocalClockValue.Remove(stepped);
        // One clock for the whole statement where it reads a bound or its steps are in UTC. Any other statement keeps its own SQL
        // but for the operands of a range or a set, which has one kind of timestamp (#1139).
        var kinds = Kinds.In(stepped);
        var texts = Reads(stepped, node => kinds.IsTextOfBoth(node)
                                        // Behind a derived table the value is a column, and the clock time of an offset is declared as one.
                                        || node is SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast && Kinds.IsText(cast) && Reads(cast.Operand, part => part is ColumnExpression column && sources.TryGetValue(column.TableAlias, out var tables)
                                        && tables.SelectMany(table => RowSources.Of(table, column.Name) ?? []).Any(value => Kinds.Arms(value) is { } arms && arms.Any(arm => arm is AtTimeZoneExpression) && !arms.All(arm => arm is AtTimeZoneExpression))));
        var localIsUtc = ConvertsInUtc(stepped, kinds, sources);
        // An operand of a range or a set is beside one, whatever the rest of the statement reads.
        return LocalClockValue.Remove(bound || !ReferenceEquals(stepped, statement)
                                          ? new Rewriter(kinds, sources, reads, texts, localIsUtc, sql, typeMappingSource, bound).Visit(stepped)
                                          : new Operands(new Rewriter(kinds, sources, reads, texts, localIsUtc, sql, typeMappingSource, bound: true)).Visit(stepped)!);
    }

    /// <summary>Whether Npgsql's legacy timestamp behaviour is on: read once, as Npgsql itself reads it.</summary>
    internal static readonly bool Legacy = AppContext.TryGetSwitch("Npgsql.EnableLegacyTimestampBehavior", out var legacy) && legacy;

    /// <summary>Whether <paramref name="value"/> reads one that brings a <c>timestamp</c> and a <c>timestamptz</c> together.</summary>
    internal static bool ReadsBothKinds(SqlExpression value) => Reads(value, part => part is SqlExpression pick && Kinds.None.Mixes(pick));

    /// <summary><paramref name="value"/> as the kind of timestamp <paramref name="mapping"/> is, in UTC, where it is declared as the other.</summary>
    internal static SqlExpression AsKindOf(RelationalTypeMapping mapping, SqlExpression value, ISqlExpressionFactory sql)
        => Kind(mapping) is { } wanted && Kind(value.TypeMapping) is { } declared && declared != wanted ? AtUtc(value, mapping, sql) : value;

    /// <summary>Whether <paramref name="cast"/> turns <paramref name="source"/> into the other kind of timestamp, which PostgreSQL does in the session's time zone.</summary>
    private static bool Converts(SqlUnaryExpression cast, SqlExpression source, Kinds kinds)
        => cast.OperatorType == ExpressionType.Convert && Kind(cast.TypeMapping) is { } to && kinds.Of(source) is { } held && held != to;

    /// <summary>
    /// Whether <paramref name="statement"/> converts a bound, an element or a value of both kinds to local time or from it, where the process's time zone is UTC and local
    /// time with it (#1139).
    /// </summary>
    private static bool ConvertsInUtc(Expression statement, Kinds kinds, Dictionary<string, List<TableExpressionBase>> sources)
        => SessionClock.ProcessIsInUtc
        && Reads(statement, node => node is SqlUnaryExpression { Operand: var source } cast && (Converts(cast, source, kinds) || SessionClock.Is(cast.TypeMapping)) && IsOfABoundOrBoth(source, kinds, sources)
                                 || LocalClockValue.In(node) is { } local && IsOfABoundOrBoth(local, kinds, sources)
                                 // open ?? x.At.LocalDateTime: the bound beside the column's local time is a clock time in UTC.
                                 || node is SqlExpression pick && Kinds.Arms(pick) is { } arms && arms.Any(arm => IsOfABoundOrBoth(arm, kinds, sources))
                                 && arms.Any(arm => Reads(arm, part => part is SqlUnaryExpression { Operand: var column } cast && SessionClock.Is(cast.TypeMapping) && Converts(cast, column, kinds))));

    /// <summary>Whether <paramref name="value"/> reads a bound, an element or a value of both kinds, through the columns of derived tables too (#1139).</summary>
    private static bool IsOfABoundOrBoth(SqlExpression value, Kinds kinds, Dictionary<string, List<TableExpressionBase>> sources)
        => Reads(value, part => IsOwn(part) || part is SqlExpression pick && kinds.Mixes(pick)
                             || part is ColumnExpression column && sources.TryGetValue(column.TableAlias, out var tables)
                             && tables.SelectMany(table => RowSources.Of(table, column.Name) ?? []).Any(source => IsOfABoundOrBoth(source, kinds, sources)));

    /// <summary>
    /// The clock time <paramref name="value"/> converts to a moment as local time, where the process's time zone is UTC: that clock time is the moment's in UTC
    /// then, whichever time zone the session converts in (#1139).
    /// </summary>
    private static SqlExpression? ClockOf(SqlExpression value, Kinds? kinds = null)
        => !Legacy && SessionClock.ProcessIsInUtc && value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var clock } && Kind(value.TypeMapping) == true && (kinds ?? Kinds.None).Of(clock) == false ? LocalClockValue.In(clock) ?? clock : null;

    /// <summary><paramref name="value"/>, a part or a step of such a conversion, with it made in UTC.</summary>
    private static SqlExpression WithUtcClocks(SqlExpression value, ISqlExpressionFactory sql, Kinds? kinds) => !Legacy && SessionClock.ProcessIsInUtc ? (SqlExpression)new UtcClocks(sql, kinds).Visit(value)! : value;

    private sealed class UtcClocks(ISqlExpressionFactory sql, Kinds? kinds) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node switch
            {
                TableExpressionBase or ScalarSubqueryExpression                    => node,
                SqlExpression value when ClockOf(value, kinds) is { } clock               => new AtTimeZoneExpression(clock, sql.ApplyDefaultTypeMapping(sql.Constant("UTC")), value.Type, value.TypeMapping!),
                _                                                                  => base.VisitExtension(node)
            };
    }

    internal static SqlExpression AtUtc(SqlExpression value, RelationalTypeMapping mapping, ISqlExpressionFactory sql)
        => new AtTimeZoneExpression(value, sql.ApplyDefaultTypeMapping(sql.Constant("UTC")), value.Type, mapping);

    /// <summary>
    /// <see cref="AtUtc"/> in the finished statement, over what <paramref name="value"/> holds there: the node holds what
    /// <paramref name="mapping"/> says. <paramref name="declared"/> is what the nodes around it were written for, and
    /// <paramref name="kinds"/> knows what a derived table's columns hold.
    /// </summary>
    internal static SqlExpression Converted(SqlExpression value, RelationalTypeMapping mapping, ISqlExpressionFactory sql, bool? declared = null, Kinds? kinds = null)
    {
        if (SessionClock.Undone(value) is { } moment)
        {
            if (Kind(mapping) == false && Kinds.None.Of(moment) == false) return moment;
            value = moment;
        }

        if (Kind(mapping) == false && ClockOf(value, kinds) is { } clock) return clock;
        var node = AtUtc(WithUtcClocks(value, sql, kinds), mapping, sql);
        Made.AddOrUpdate(node, new(declared));
        return node;
    }

    /// <summary>
    /// <paramref name="value"/>, an AT TIME ZONE declared as the kind of timestamp it holds. Over a <c>timestamp(3) with time zone</c>
    /// Npgsql declares it as one with a time zone, and a part's arms would be written for that (#1139).
    /// </summary>
    internal static SqlExpression? AsHeld(SqlExpression? value, IRelationalTypeMappingSource typeMappingSource)
        // Under the legacy timestamp behaviour it is read as what Npgsql says, as in 11.0.0.
        => !Legacy && value is AtTimeZoneExpression zone && Kinds.None.Of(zone) is { } held && Kind(zone.TypeMapping) != held
        && typeMappingSource.FindMapping(held ? "timestamp with time zone" : "timestamp without time zone") is { } mapping
               ? new AtTimeZoneExpression(zone.Operand, zone.TimeZone, zone.Type, mapping)
               : value;

    /// <summary>
    /// The mark of a conversion in the session's time zone that a query asked for: <c>LocalDateTime</c>, <c>ToLocalTime()</c>, <c>ToUniversalTime()</c> and
    /// <see cref="TimeZoneInfo"/>'s, whose SQL is that of <c>UtcDateTime</c> and <c>SpecifyKind</c>. It is Npgsql's own mapping,
    /// which carries the mark through EF Core's passes and changes neither the SQL nor what is read.
    /// </summary>
    internal sealed class SessionClock() : ValueComparer<DateTime>(favorStructuralComparisons: false)
    {
        private static readonly SessionClock Mark = new();

        /// <summary>One marked mapping for each: EF Core compares mappings by reference, and would take two equal local times of a query for two values.</summary>
        private static readonly ConditionalWeakTable<RelationalTypeMapping, RelationalTypeMapping> Marks = [];

        public static bool Is(RelationalTypeMapping? mapping) => mapping?.Comparer is SessionClock;

        /// <summary>
        /// Whether the process's time zone is UTC. Local time is UTC then, whatever the session's time zone, so <c>ToLocalTime()</c> and
        /// <c>ToUniversalTime()</c> change no clock time (#1139).
        /// </summary>
        public static bool ProcessIsInUtc => TimeZoneInfo.Local is { SupportsDaylightSavingTime: false } local && local.BaseUtcOffset == TimeSpan.Zero;

        /// <summary>Whether <paramref name="cast"/> is <c>x.ToLocalTime()</c> or <c>x.LocalDateTime</c>, a clock time an operand of a range or a set keeps the cast of (#1139).</summary>
        public static bool IsLocalTime(SqlExpression cast) => Is(cast.TypeMapping) && Kind(cast.TypeMapping) == false && !ProcessIsInUtc;

        /// <summary>
        /// What stands below a cast that changes no answer of an operand of a range or a set, or <see langword="null"/> where <paramref name="cast"/> is kept:
        /// <c>x.ToLocalTime()</c> of a moment is, and <c>ToUniversalTime()</c> of a clock time. The two around one another give the moment again (#1139).
        /// </summary>
        public static SqlExpression? Below(SqlUnaryExpression cast)
            => IsLocalTime(cast) || !ProcessIsInUtc && Is(cast.TypeMapping) && Kind(cast.TypeMapping) == true && LocalTimeOf(cast.Operand) is null && Kinds.None.Of(cast.Operand) == false && !HasAKind(cast.Operand) && !Legacy ? null
             : !Legacy && Is(cast.TypeMapping) && Kind(cast.TypeMapping) == true && LocalTimeOf(cast.Operand) is { } value ? value
             : Unmarked(cast.Operand);

        /// <summary>What <paramref name="value"/> is <c>ToLocalTime().ToUniversalTime()</c> of; <see langword="null"/> where it is none.</summary>
        public static SqlExpression? Undone(SqlExpression value)
            => !Legacy && value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var gone } back && Is(back.TypeMapping) && Kind(back.TypeMapping) == true ? LocalTimeOf(gone) : null;

        /// <summary>What <paramref name="value"/> is the <c>ToLocalTime()</c> of; <see langword="null"/> where it is none. EF Core drops the cast of a clock time.</summary>
        public static SqlExpression? LocalTimeOf(SqlExpression value)
            => value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var there } gone && Is(gone.TypeMapping) && Kind(gone.TypeMapping) == false ? Unmarked(there)
             : LocalClockValue.IsLocalTime(value) ? LocalClockValue.In(value) : null;

        /// <summary><paramref name="value"/> without the mark of the <c>ToLocalTime()</c> that is taken off it.</summary>
        private static SqlExpression Unmarked(SqlExpression value) => LocalClockValue.IsLocalTime(value) ? LocalClockValue.In(value)! : value;

        /// <summary>Whether a converter reads <paramref name="value"/>, or what it is made of, which may give it a <see cref="DateTime.Kind"/>: <c>ToUniversalTime()</c> of a time in UTC is that time.</summary>
        /// <summary>Whether <paramref name="value"/> is a bound of a range made of a moment in the query.</summary>
        public static bool IsMadeOfAMoment(SqlExpression value)
            => value is SqlFunctionExpression { Name: "lower" or "upper", Arguments: [SqlFunctionExpression { Name: "tsrange", Arguments: { } bounds }] } && bounds.Any(bound => bound is AtTimeZoneExpression { Operand: var moment } && Kinds.None.Of(moment) == true);

        private static bool HasAKind(SqlExpression value) => Reads(value, part => part is ColumnExpression { TypeMapping.Converter: not null, Type: var type } && StoredInfinityPart.Underlying(type) is var of && (of == typeof(DateTime) || of == typeof(DateTimeOffset)) && !IsOwn(part)
                                                                       // So does a range made of a moment in the query: its bound is that moment in memory.
                                                                       || part is SqlFunctionExpression { Name: "tsrange", Arguments: { } bounds } && bounds.Any(bound => bound is AtTimeZoneExpression { Operand: var moment } && Kinds.None.Of(moment) == true));

        /// <summary>
        /// The value <c>Clamp</c> decides by where to run. Below <c>x.ToLocalTime()</c> it is <c>x</c>: a moment is clamped in memory, which gives the local
        /// time back with its <see cref="DateTimeKind.Local"/>, where SQL gives a clock time that no longer says which moment it is (#1139).
        /// </summary>
        public static SqlExpression Clamped(SqlExpression value)
            => value is not SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast || !cast.Type.IsAssignableFrom(cast.Operand.Type) ? value
             : IsLocalTime(cast) ? Clamped(LocalClockValue.In(cast.Operand) ?? cast.Operand)
             // ToUniversalTime() of a clock time is clamped in SQL as the clock time it is in UTC.
             : Is(cast.TypeMapping) && Kinds.None.Of(cast.Operand) == false ? LocalClockValue.In(cast.Operand) ?? cast.Operand
             : value;

        /// <summary><paramref name="value"/> as the other kind of timestamp, in the session's time zone.</summary>
        public static SqlExpression Cast(SqlExpression value, RelationalTypeMapping mapping) => On(new SqlUnaryExpression(ExpressionType.Convert, value, value.Type, mapping))!;

        public static SqlExpression? On(SqlExpression? value)
        {
            if (value is not { TypeMapping: { } mapping } || Kind(mapping) is null || mapping.ClrType != typeof(DateTime)) return value;
            return value switch
            {
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast => new SqlUnaryExpression(ExpressionType.Convert, cast.Operand, cast.Type, Marked()),
                AtTimeZoneExpression zone                                        => new AtTimeZoneExpression(zone.Operand, zone.TimeZone, zone.Type, Marked()),
                _                                                                => value
            };

            RelationalTypeMapping Marked() => Marks.GetValue(mapping, own => (RelationalTypeMapping)own.WithComposedConverter(null, Mark));
        }
    }

    /// <summary>The conversions this step wrote, by node, with what the nodes around each were written for.</summary>
    private static readonly ConditionalWeakTable<SqlExpression, StrongBox<bool?>> Made = [];

    /// <summary>
    /// Whether this step wrote <paramref name="zone"/>, over what its operand holds, or <see cref="AsElement"/> did before EF Core's passes made a
    /// new node of it: a <c>timestamp</c> from one declared as a <c>timestamp</c>, which Npgsql writes nowhere.
    /// </summary>
    private static bool IsMade(AtTimeZoneExpression zone) => Made.TryGetValue(zone, out _) || Kind(zone.TypeMapping) == false && Declared(zone.Operand) == false;

    /// <summary>
    /// The kind of timestamp the SQL around <paramref name="value"/> was written for. Npgsql goes by the mapping of a
    /// <see cref="DateTime"/>, whatever the node holds; the NodaTime plugin by the CLR type, whatever the mapping says.
    /// </summary>
    internal static bool? Declared(SqlExpression value)
        => Made.TryGetValue(value, out var made) && made.Value is { } written ? written
         : Kind(value.TypeMapping) is { } kind ? (Nullable.GetUnderlyingType(value.Type) ?? value.Type).FullName is "NodaTime.LocalDateTime" ? false : kind
         : null;

    /// <summary>Whether a timestamp store type carries a time zone; <see langword="null"/> for any other type.</summary>
    private static bool? Kind(RelationalTypeMapping? mapping) => Kind(mapping?.StoreType ?? "");

    private static bool TakesAClock(RelationalTypeMapping? mapping)
        => mapping?.StoreType.ToLowerInvariant() is { } store && (store == "date" || store.StartsWith("time", StringComparison.Ordinal) && !store.StartsWith("timestamp", StringComparison.Ordinal));

    private static bool? Kind(string name)
    {
        if (name.IndexOf('(') is var open and >= 0 && name.IndexOf(')') is var close && close > open) name = name[..open].TrimEnd() + name[(close + 1)..];
        return name.ToLowerInvariant() switch
        {
            "timestamp with time zone" or "timestamptz"    => true,
            "timestamp without time zone" or "timestamp"   => false,
            _                                              => null
        };
    }

    /// <summary>
    /// What kind of timestamp an expression of a statement is. Its mapping does not say: the difference of two timestamps
    /// is an interval, and Npgsql gave it the mapping and the CLR type of its left side, which every sum, list and derived
    /// column built over it then declared too. So a span is followed from where it is made to where it is used. EF Core 11
    /// and 10 type the difference of two bounds as an interval already, so that rule decides no answer today and no seed
    /// holds it: it stays as a guard against a provider that types it by its left side again. A node of both kinds and a
    /// step of one are read as what they hold, which <see cref="StepInUtc"/> asks before the rewrite (#1092).
    /// </summary>
    internal sealed class Kinds : ExpressionVisitor
    {
        /// <summary>Without a statement: no derived table is known.</summary>
        public static readonly Kinds None = new();

        private readonly HashSet<(string Table, string Column)> _spans = [];

        /// <summary>Derived columns declared as <c>timestamp</c> that hold <c>timestamptz</c>: a mixed arm is brought to it.</summary>
        private readonly HashSet<(string Table, string Column)> _zoned = [];

        /// <summary>Derived columns whose projection holds a <c>timestamptz</c> and is declared as one. A step made in UTC is declared anew, and the column that reads it still as before.</summary>
        private readonly HashSet<(string Table, string Column)> _moments = [];

        /// <summary>Derived columns declared as <c>timestamptz</c> that hold a <c>timestamp</c>: the <c>DateTime</c> of a <c>timestamp(3) with time zone</c> (#1139).</summary>
        private readonly HashSet<(string Table, string Column)> _clocks = [];

        /// <summary>
        /// The kind of timestamp the elements of a list hold, by its alias and column, or by its alias alone for an array unnested.
        /// They take their type from the list, which the first question about one decides, and may carry no mapping of their own (#1139).
        /// </summary>
        private readonly Dictionary<(string Table, string? Column), bool> _elements = [];

        private static bool IsTimestamp(Type type) => (Nullable.GetUnderlyingType(type) ?? type) is var t && (t == typeof(DateTime) || t == typeof(DateTimeOffset) || t.FullName is "NodaTime.Instant" or "NodaTime.LocalDateTime");

        public static Kinds In(Expression statement)
        {
            var kinds = new Kinds();
            int found;
            do
            {
                // A derived table over another is known once the inner one is.
                found = kinds._spans.Count + kinds._zoned.Count + kinds._moments.Count + kinds._clocks.Count;
                kinds.Visit(statement);
            } while (kinds._spans.Count + kinds._zoned.Count + kinds._moments.Count + kinds._clocks.Count > found);

            return kinds;
        }

        /// <summary>Whether <paramref name="value"/> is a timestamp with a time zone or without one; <see langword="null"/> for anything else.</summary>
        /// <remarks>
        /// What a node holds, not what it is declared as. A node that brings a <c>timestamp</c> and a <c>timestamptz</c>
        /// together holds a <c>timestamptz</c>: PostgreSQL resolves the pair so, and the rewrite converts its <c>timestamp</c>
        /// arms to it in UTC. So does <c>max</c> or <c>min</c> over one, a subquery that projects one, and a derived column
        /// over one; each is still declared as its first arm.
        /// </remarks>
        public bool? Of(SqlExpression value)
        {
            if (value is ColumnExpression element && IsTimestamp(element.Type)
             && (_elements.TryGetValue((element.TableAlias, element.Name), out var listed) || _elements.TryGetValue((element.TableAlias, null), out listed))) return listed;
            if (Kind(value.TypeMapping) is not { } declared || IsSpan(value)) return null;
            if (value is ColumnExpression column && (IsZoned(column) || _moments.Contains((column.TableAlias, column.Name)))) return true;
            if (value is ColumnExpression clock && _clocks.Contains((clock.TableAlias, clock.Name))) return false;
            return value switch
            {
                // A missing value is of either kind.
                SqlConstantExpression { Value: null }                                            => null,
                // The other kind than its operand's. Npgsql finds the mapping of the node by the operand's store type and knows
                // none with a precision, so AT TIME ZONE over a timestamp(3) with time zone is declared as one with a zone (#1139).
                AtTimeZoneExpression zone                                                        => IsMade(zone) ? declared : !Handed(zone.Operand) ?? declared,
                _ when Arms(value) is { } arms                                                   => arms.Select(Of).ToList() is var held && held.Contains(true) || !held.Contains(false) && declared,
                SqlFunctionExpression { Name: "max" or "min", Arguments: [var argument] }        => Of(argument) ?? declared,
                ScalarSubqueryExpression { Subquery.Projection: [var only] }                     => Of(only.Expression) ?? declared,
                // A step holds what it steps from: a step of a node of both kinds is declared as its first arm (#1092).
                SqlBinaryExpression { OperatorType: ExpressionType.Add or ExpressionType.Subtract, Left: var from, Right: var by } when Of(by) is null
                                                                                                 => Of(from) ?? declared,
                SqlFunctionExpression { Name: LocalClockValue.Placeholder or LocalClockValue.LocalTimePlaceholder or LocalClockValue.MomentPlaceholder or LocalClockValue.MomentItselfPlaceholder or LocalClockValue.OffsetPlaceholder, Arguments: [var marked] } => Of(marked) ?? declared,
                // With a time zone given it takes a timestamptz only.
                SqlFunctionExpression { Name: "date_trunc", Arguments: [_, _, _] }               => true,
                SqlFunctionExpression { Name: "date_trunc", Arguments: [_, var truncated] }      => Of(truncated) ?? declared,
                _                                                                                => declared
            };
        }

        /// <summary>
        /// The kind of timestamp a node around <paramref name="value"/> is given: the one it was written for, to which
        /// <see cref="Rewriter"/> brings the value. Another AT TIME ZONE is given as it is, whose declared kind says nothing.
        /// </summary>
        private bool? Handed(SqlExpression value) => value is AtTimeZoneExpression ? Of(value) : GivenAs(value);

        /// <summary>
        /// The kind of timestamp Npgsql wrote AT TIME ZONE around <paramref name="value"/> for: a moment for a <see cref="DateTimeOffset"/>, whatever its mapping says.
        /// <c>(DateTimeOffset)(bound ?? x.UtcDateTime)</c> is mapped as the bound is (#1139).
        /// </summary>
        public static bool? GivenAs(SqlExpression value)
            => (Nullable.GetUnderlyingType(value.Type) ?? value.Type) == typeof(DateTimeOffset) && value.TypeMapping?.ClrType == typeof(DateTime) && !Made.TryGetValue(value, out _) && Kind(value.TypeMapping) is not null ? true : Declared(value);

        /// <summary>
        /// Whether <paramref name="value"/> is <c>(DateTime?)x.UtcDateTime</c> cast to <c>timestamp</c>. Npgsql gives the instant itself for
        /// <c>UtcDateTime</c>, and EF Core writes the conversion to <c>DateTime?</c> as a cast to what stands beside it: beside a bound
        /// a cast in the session's time zone. What means that one, <c>LocalDateTime</c>, says so (<see cref="SessionClock"/>, #1139).
        /// </summary>
        public bool IsUtcDateTime(SqlExpression value)
            => value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: { Type: var from } moment } && !SessionClock.Is(value.TypeMapping) && Kind(value.TypeMapping) == false
            // The clock time of a timestamp(3) with time zone, x.At3.DateTime, is typed as a DateTimeOffset too, and is converted already.
            && Of(moment) == true
            && (Nullable.GetUnderlyingType(from) ?? from) == typeof(DateTimeOffset);

        /// <summary>Whether <paramref name="value"/> brings a <c>timestamp</c> and a <c>timestamptz</c> together.</summary>
        public bool Mixes(SqlExpression value)
            => Arms(value) is { } arms && arms.Select(Of).ToList() is var held && held.Contains(true) && held.Contains(false);

        /// <summary>Whether <paramref name="node"/> is the text of a value that brings a <c>timestamp</c> and a <c>timestamptz</c> together.</summary>
        public bool IsTextOfBoth(Expression node)
            => node is SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast && IsText(cast)
            // One declared as of both holds a clock time only: Npgsql types the DateTime of a timestamp(3) with time zone as a moment. Its text is a
            // clock time's beside a moment's too (#1139).
            && (Of(cast.Operand) == true ? Reads(cast.Operand, part => part is SqlExpression value && Mixes(value) || part is ColumnExpression column && IsZoned(column))
                                         : Reads(cast.Operand, part => part is SqlExpression value && Arms(value) is { } arms && arms.Select(Declared).ToList() is var written && written.Contains(true) && written.Contains(false)));

        /// <summary>Whether <paramref name="cast"/> is to a text: to no timestamp, date or time.</summary>
        public static bool IsText(SqlUnaryExpression cast) => Kind(cast.TypeMapping) is null && !TakesAClock(cast.TypeMapping);

        /// <summary>Whether <paramref name="column"/> is declared as a <c>timestamp</c> and holds a <c>timestamptz</c>, since what it projects mixes the two.</summary>
        public bool IsZoned(ColumnExpression column) => _zoned.Contains((column.TableAlias, column.Name));

        /// <summary>The values a node chooses between, which PostgreSQL brings to one type.</summary>
        public static IReadOnlyList<SqlExpression>? Arms(SqlExpression value)
            => value switch
            {
                SqlFunctionExpression { Name: "COALESCE" or "GREATEST" or "LEAST", Arguments: { } arguments } => arguments,
                CaseExpression condition => [.. condition.WhenClauses.Select(clause => clause.Result), .. condition.ElseResult is { } rest ? new[] { rest } : []],
                _ => null
            };

        private bool IsSpan(SqlExpression? value)
            => value switch
            {
                // A timestamp less a timestamp is a span, and so is a span with one more or one less; a timestamp with a span is not.
                // The left side is asked once: asked again for each kind, a chain of n subtractions would take 2^n steps.
                SqlBinaryExpression { OperatorType: ExpressionType.Subtract } difference
                    => IsSpan(difference.Left) ? Of(difference.Right) is null : Kind(difference.Left.TypeMapping) is not null && Of(difference.Right) is not null,
                SqlBinaryExpression arithmetic                          => IsSpan(arithmetic.Left) && Of(arithmetic.Right) is null,
                SqlUnaryExpression unary                                => IsSpan(unary.Operand),
                CaseExpression condition                                => condition.WhenClauses.Any(clause => IsSpan(clause.Result)) || IsSpan(condition.ElseResult),
                SqlFunctionExpression { Name: "COALESCE" or "GREATEST" or "LEAST" or "max" or "min" or "sum" or "avg", Arguments: { } arguments } => arguments.Any(IsSpan),
                ScalarSubqueryExpression { Subquery.Projection: [var only] } => IsSpan(only.Expression),
                ColumnExpression column                                 => _spans.Contains((column.TableAlias, column.Name)),
                _                                                       => false
            };

        public override Expression? Visit(Expression? node)
        {
            switch (node)
            {
                case SelectExpression { Alias: { } alias } select: Project(alias, select);                break;
                case SetOperationBase operation:
                    Project(operation.Alias, operation.Source1);
                    Project(operation.Alias, operation.Source2);
                    if (operation.Source1.Projection.Count == operation.Source2.Projection.Count)
                        for (var column = 0; column < operation.Source1.Projection.Count; column++)
                            if ((Of(operation.Source1.Projection[column].Expression), Of(operation.Source2.Projection[column].Expression)) is (true, false) or (false, true))
                                _zoned.Add((operation.Alias, operation.Source1.Projection[column].Alias));
                    break;
                case TableValuedFunctionExpression { Name: "unnest", Alias: { } unnested, Arguments: [SqlExpression { TypeMapping.StoreType: var store }, ..] }
                    when store.EndsWith("[]", StringComparison.Ordinal) && Kind(store[..^2]) is { } held:
                    _elements[(unnested, null)] = held;
                    break;
                case ValuesExpression { RowValues: { } rows } values:
                    // Each row is brought to the first one's kind.
                    if (rows.Count > 0)
                        for (var column = 0; column < rows[0].Values.Count; column++)
                            if (Of(rows[0].Values[column]) is { } first) _elements[(values.Alias, values.ColumnNames[column])] = first;
                    foreach (var row in rows)
                        for (var column = 0; column < row.Values.Count; column++)
                            if (IsSpan(row.Values[column])) _spans.Add((values.Alias, values.ColumnNames[column]));
                    break;
            }

            return base.Visit(node);
        }

        private void Project(string table, SelectExpression select)
        {
            foreach (var projection in select.Projection)
            {
                if (IsSpan(projection.Expression)) _spans.Add((table, projection.Alias));
                else if (Of(projection.Expression) == true && Kind(projection.Expression.TypeMapping) == false) _zoned.Add((table, projection.Alias));
                else if (Of(projection.Expression) == true) _moments.Add((table, projection.Alias));
                else if (Of(projection.Expression) == false) _clocks.Add((table, projection.Alias));
            }
        }
    }

    /// <summary>How often a statement reads each column.</summary>
    private sealed class ColumnReads : ExpressionVisitor
    {
        private readonly Dictionary<(string Table, string Column), int> _reads = [];

        public static ColumnReads In(Expression statement)
        {
            var reads = new ColumnReads();
            reads.Visit(statement);
            return reads;
        }

        public int Of(ColumnExpression column) => _reads.GetValueOrDefault((column.TableAlias, column.Name));

        public override Expression? Visit(Expression? node)
        {
            if (node is ColumnExpression column) _reads[(column.TableAlias, column.Name)] = Of(column) + 1;
            return base.Visit(node);
        }
    }

    /// <summary>
    /// Every node that brings two values to one type, with the pairs it brings together. What a derived table's column
    /// is declared as comes from its first arm, so the arms of a set operation and the rows of <c>VALUES</c> are
    /// brought to that type, or a comparison outside would convert what PostgreSQL already has.
    /// </summary>
    private sealed class Rewriter(Kinds kinds, Dictionary<string, List<TableExpressionBase>> sources, ColumnReads reads, bool texts, bool localIsUtc, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource, bool bound) : ExpressionVisitor
    {
        /// <summary>
        /// The nodes of both kinds that were converted. Two plain columns under <c>GREATEST</c> or <c>??</c> are, where the
        /// statement reads a bound, so what stands around such a node is converted as beside a bound: left to the session,
        /// <c>(r.Ts ?? r.Utc) &lt;= @clock</c> read one side in UTC and the other on the session's clock (#1139).
        /// </summary>
        private readonly HashSet<Expression> _brought = new(ReferenceEqualityComparer.Instance);

        /// <summary>The value of the mark being visited, which is read as local time (<see cref="LocalClockValue"/>, #1139).</summary>
        private Expression? _marked;

        /// <summary>The conversions to another time zone that stand in one: the clock time each gives is taken on (#1139).</summary>
        private readonly HashSet<Expression> _converting = new(ReferenceEqualityComparer.Instance);

        /// <summary>Whether the <see cref="DateTimeOffset"/> being visited is asked its text, which has the offset of the moment a clock time in it is as local time (#1139).</summary>
        private bool _dated;

        /// <summary>Whether what is visited is given to a member that takes a clock time for local time.</summary>
        private bool _local;

        private T Brought<T>(T node) where T : Expression
        {
            _brought.Add(node);
            return node;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is SelectExpression select && !_answered)
            {
                // A derived table's or a subquery's are read in SQL.
                _answered = true;
                foreach (var answer in select.Projection) Returned(answer.Expression);
            }

            // What takes a clock time for local time gets the value 11.0.0 gave it (LocalClockValue): the pair converted beside a bound only,
            // and the cast of UtcDateTime in the session's time zone (#1139).
            if (bound && (LocalClockValue.IsLocalTime(node) ? node : node is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var called } wrapped && SessionClock.Is(wrapped.TypeMapping) && Kind(wrapped.TypeMapping) == false && LocalClockValue.IsLocalTime(called) ? called : null) is { } local)
                return _returned.Contains(node) && kinds.Of((SqlExpression)local) == false && IsDeclaredAsAClockTime(LocalClockValue.In(local)!) ? node : InLocalTime(LocalClockValue.In(local)!);
            if (LocalClockValue.In(node) is { } marked)
            {
                if (!bound) return node;
                // Npgsql declares the DateTime of a timestamp(3) with time zone as a moment, and EF Core drops the conversion to one: it is written here.
                if (LocalClockValue.IsAMoment(node) && kinds.Of(marked) == false && IsTypedAsAMoment(marked) && (SqlExpression)Visit(marked)! is var clock)
                    return SessionClock.ProcessIsInUtc ? As(clock, KindMapping(true)) : SessionClock.Cast(clock, KindMapping(true));
                // PostgreSQL's own conversion of the pair, in the session's time zone, takes its clock time for local time. A step in it is made in UTC, as in
                // 11.0.0: on the session's clock it would be an hour off across a daylight-saving change for the moment.
                if ((LocalClockValue.IsTheMomentItself(node) || _dated) && !SessionClock.ProcessIsInUtc && Reads(marked, part => part is SqlExpression pick && kinds.Mixes(pick))
                 // The greatest or least is found by the ticks, which that conversion changes: it is brought together in UTC, as in 11.0.0.
                 && !Reads(marked, part => part is SqlFunctionExpression { Name: "GREATEST" or "LEAST" or "max" or "min" })
                 && !Reads(marked, part => part is SqlBinaryExpression { OperatorType: ExpressionType.Add or ExpressionType.Subtract } step && kinds.Of(step) is not null)) return node;
                var before = (_local, _marked);
                (_local, _marked) = (true, marked);
                try { return base.VisitExtension(node); }
                finally { (_local, _marked) = before; }
            }

            if (LocalClockValue.KeepsItsOffset(node) && !_dated)
            {
                _dated = true;
                try { return VisitExtension(node); }
                finally { _dated = false; }
            }

            // A date or a time of day of it, DateOnly.FromDateTime(x.ToLocalTime()), is read of the value as it was given.
            if (node is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var cast } && LocalClockValue.In(cast) is not null && node is SqlUnaryExpression { TypeMapping: var to } && (TakesAClock(to) || !texts && Kinds.IsText((SqlUnaryExpression)node))) return base.VisitExtension(node);

            if (node is AtTimeZoneExpression { Operand: AtTimeZoneExpression converting }) _converting.Add(converting);

            var made    = node is AtTimeZoneExpression && Made.TryGetValue((SqlExpression)node, out var written) ? written : null;
            var visited = Visited(node, base.VisitExtension(node));
            if (made is not null) Made.AddOrUpdate((SqlExpression)visited, made);
            return visited;
        }

        /// <summary>
        /// Whether <c>ToLocalTime()</c> takes <paramref name="value"/> for a time in UTC: a clock time that is no local time already, itself or in one of its arms,
        /// and is not read as one (<see cref="LocalClockValue"/>).
        /// </summary>
        private bool TakesUtc(SqlExpression value)
            => kinds.Of(value) == false && LocalClockValue.In(value) is null && !Reads(value, part => part is SqlExpression { TypeMapping: { } mapping } && SessionClock.Is(mapping) || LocalClockValue.IsLocalTime(part) || part is ColumnExpression column && IsLocal(column));

        /// <summary>Whether <paramref name="column"/> is one of a derived table that holds a local time in some of its rows (#1139).</summary>
        private bool IsLocal(ColumnExpression column)
            => sources.TryGetValue(column.TableAlias, out var tables)
            && tables.SelectMany(table => RowSources.Of(table, column.Name) ?? []).Any(value => Reads(value, part => part is SqlExpression { TypeMapping: { } mapping } && SessionClock.Is(mapping) && Kind(mapping) == false || LocalClockValue.IsLocalTime(part) || part is ColumnExpression inner && inner.TableAlias != column.TableAlias && IsLocal(inner)));

        /// <summary>Whether <paramref name="value"/>, or one of its arms, is an AT TIME ZONE, whose declared type EF Core casts to the one it has for a nullable.</summary>
        private static bool IsOfAtTimeZone(SqlExpression value)
            => value is AtTimeZoneExpression || Declared(value) == true || StoredInfinityPart.Underlying(value.Type) == typeof(DateTimeOffset) || Kinds.Arms(value)?.Any(IsOfAtTimeZone) == true;

        /// <summary>Whether Npgsql declares <paramref name="value"/> as a clock time, and writes no cast for <c>ToLocalTime()</c> of it that changes anything.</summary>
        private static bool IsDeclaredAsAClockTime(SqlExpression value) => Declared(value) == false && StoredInfinityPart.Underlying(value.Type) != typeof(DateTimeOffset);

        /// <summary>Whether Npgsql declares <paramref name="value"/>, or one of its arms, as a moment.</summary>
        private static bool IsTypedAsAMoment(SqlExpression value) => Declared(value) == true || Kinds.Arms(value)?.Any(IsTypedAsAMoment) == true;

        /// <summary>
        /// The local times a query returns. .NET reads one with no <see cref="DateTime.Kind"/>, so what it computes of it goes by the clock time, and is given the one the
        /// last release gave it.
        /// </summary>
        private readonly HashSet<Expression> _returned = new(ReferenceEqualityComparer.Instance);

        /// <summary>Whether the statement's own projection was met, which stands before any other.</summary>
        private bool _answered;

        private void Returned(SqlExpression answer)
        {
            _returned.Add(answer);
            foreach (var arm in Kinds.Arms(answer) ?? []) Returned(arm);
            // x.V of a derived table that nothing else reads is returned as V is.
            if (answer is ColumnExpression column && sources.TryGetValue(column.TableAlias, out var tables) && reads.Of(column) == 1)
                foreach (var value in tables.SelectMany(table => RowSources.Of(table, column.Name) ?? [])) Returned(value);
        }

        /// <summary>
        /// <c>x.ToLocalTime()</c>, exactly: a clock time of no kind is taken for one in UTC, and local time is UTC where the process's time zone is. Npgsql writes no cast for
        /// a value declared as a clock time, or EF Core drops it, so it is written here (#1139).
        /// </summary>
        private SqlExpression InLocalTime(SqlExpression value)
        {
            var given  = (SqlExpression)Visit(value)!;
            if (SessionClock.ProcessIsInUtc) return kinds.Of(value) == false ? given : localIsUtc ? As(given, KindMapping(false)) : SessionClock.Cast(given, KindMapping(false));
            var moment = TakesUtc(value) ? Zoned(given) : given;
            return SessionClock.Cast(moment, KindMapping(false));
        }

        private Expression Visited(Expression node, Expression visited)
            => visited switch
            {
                // Made by a step before this one, over what its operand holds.
                AtTimeZoneExpression when IsMade((AtTimeZoneExpression)node) => visited,
                // A clock time on the clock of another zone is local time first (LocalClockValue).
                AtTimeZoneExpression zone when node is AtTimeZoneExpression { Operand: var clock } && LocalClockValue.In(clock) is not null && IsNamed(zone.TimeZone) && kinds.Of(clock) == false
                    => zone.Update(SessionClock.ProcessIsInUtc ? As(zone.Operand, KindMapping(true)) : SessionClock.Cast(zone.Operand, KindMapping(true)), zone.TimeZone),
                // TimeZoneInfo.ConvertTime(x, from, to) of a timestamp(3) with time zone, which Npgsql takes for a clock time: that is its clock time in UTC. The same
                // two of a SpecifyKind(x, …) stand in a third.
                AtTimeZoneExpression { Operand: AtTimeZoneExpression { Operand: var zoned } from } to when node is AtTimeZoneExpression { Operand: AtTimeZoneExpression { Operand: ColumnExpression column } source }
                                                                                                        && IsNamed(to.TimeZone) && !_converting.Contains(node) && kinds.Of(column) == true && !Made.TryGetValue(source, out _)
                    => to.Update(new AtTimeZoneExpression(As(zoned, KindMapping(false)), from.TimeZone, from.Type, from.TypeMapping!), to.TimeZone),
                AtTimeZoneExpression zone when node is AtTimeZoneExpression { Operand: not AtTimeZoneExpression and var given }
                    => zone.Update(Kinds.GivenAs(given) is { } wanted && kinds.Of(zone.Operand) is { } held && held != wanted ? As(zone.Operand, KindMapping(wanted)) : zone.Operand, zone.TimeZone),
                // Local time is UTC where the process's time zone is, whichever the session's is. Once a bound is converted so, every such conversion of the
                // statement is made there, or two that agree in the session's time zone would not (#1139).
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } converted when localIsUtc && node is SqlUnaryExpression { Operand: var source } && Converts(converted, source, kinds)
                    => Converts(converted, converted.Operand, kinds) ? InUtc(converted) : converted,
                SqlUnaryExpression unary when !_local && node is SqlExpression given && kinds.IsUtcDateTime(given) => InUtc(unary),
                // A moment written into a clock time column of a DateTimeOffset, which holds it in UTC.
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } stored when !SessionClock.Is(stored.TypeMapping) && Kind(stored.TypeMapping) == false && StoredInfinityPart.Underlying(stored.Type) == typeof(DateTimeOffset)
                                                                                     && node is SqlUnaryExpression { Operand: var written } && kinds.Of(written) == true && (HoldsBoth(written) || TimestampAtUtc.IsOfABoundOrBoth(written, kinds, sources)) => InUtc(stored),
                // (DateTime?)x of a clock time may be cast to a moment, the type EF Core has for a nullable: the clock time is meant, whose ticks are the moment's in UTC (#1139).
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } same when !SessionClock.Is(same.TypeMapping) && Kind(same.TypeMapping) == true && StoredInfinityPart.Underlying(same.Type) == typeof(DateTime)
                                                                                   && node is SqlUnaryExpression { Operand: var declaredAs } && kinds.Of(declaredAs) == false && IsOfAtTimeZone(declaredAs) && LocalClockValue.In(declaredAs) is null
                                                                                   // Below ToUniversalTime() it is local time, and that conversion already.
                                                                                   && !(ReferenceEquals(node, _marked) && !SessionClock.ProcessIsInUtc)
                    => same.Update(As(same.Operand, KindMapping(true))),
                // ToUniversalTime() of a local time is the value ToLocalTime() was asked of. Converted twice, a time within an hour of a change of the clock was another.
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } back when !_local && SessionClock.Is(back.TypeMapping) && Kind(back.TypeMapping) == true && node is SqlUnaryExpression { Operand: var gone } && SessionClock.LocalTimeOf(gone) is { } there
                    => back.Update(Zoned((SqlExpression)Visit(there)!)),
                // ToUniversalTime() of a bound that a range in the query took from a moment, read from a derived table: it is that moment.
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } back when SessionClock.Is(back.TypeMapping) && Kind(back.TypeMapping) == true && node is SqlUnaryExpression { Operand: var bounded }
                                                                                   && (LocalClockValue.In(bounded) ?? bounded) is ColumnExpression column && kinds.Of(column) == false
                                                                                   && sources.TryGetValue(column.TableAlias, out var tables) && tables.SelectMany(table => RowSources.Of(table, column.Name) ?? []).ToList() is { Count: > 0 } made && made.All(SessionClock.IsMadeOfAMoment)
                    => back.Update(As(LocalClockValue.In(back.Operand) ?? back.Operand, KindMapping(true))),
                // ToLocalTime() takes a clock time of no kind for one in UTC. Npgsql casts it to the type it has, which changes nothing (#1139).
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } local when !SessionClock.ProcessIsInUtc && SessionClock.Is(local.TypeMapping) && Kind(local.TypeMapping) == false
                                                                                    && node is SqlUnaryExpression { Operand: var clocked } && TakesUtc(clocked) && !(_returned.Contains(node) && IsDeclaredAsAClockTime(clocked))
                    => local.Update(As(local.Operand, KindMapping(true))),
                // The text of a DateTimeOffset has its offset in .NET too, which is UTC's for what a column or a bound gives: in the session's it would not begin with the
                // text of the same DateTime (#1139).
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } dated when texts && Kinds.IsText(dated) && LocalClockValue.KeepsItsOffset(dated.Operand) && kinds.Of(dated.Operand) == true
                    => sql.Add(dated.Update(As(dated.Operand, KindMapping(false))), sql.Constant("+00"), dated.TypeMapping),
                // A date and a time of day are the clock time's: a timestamptz would give the session's. So is every text of
                // a statement that asks one of a value of both kinds, or two texts of one value would differ (#1139).
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } unary when kinds.Of(unary.Operand) == true && (TakesAClock(unary.TypeMapping) || texts && Kinds.IsText(unary) && !LocalClockValue.KeepsItsOffset(unary.Operand))
                    => unary.Update(As(unary.Operand, KindMapping(false))),
                SqlBinaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual
                                                 or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual or ExpressionType.Subtract } pair => Pair(pair),
                InExpression { Values: { } values } list       => list.Update(list.Item, null, [.. Like(list.Item, values)], null),
                InExpression { Subquery: { } rows } membership  => Membership(membership, rows),
                PgAnyExpression any                            => any.Update(Element(any.Array, any.Item), ByTheirTicks(any)),
                PgAllExpression all                            => all.Update(Element(all.Array, all.Item), all.Array),
                PgBinaryExpression { OperatorType: PgExpressionType.Contains or PgExpressionType.ContainedBy or PgExpressionType.Overlaps } arrays
                    => arrays.Update(InRange(arrays.Right, Array(arrays.Right, arrays.Left)), InRange(arrays.Left, Array(arrays.Left, arrays.Right))),
                SqlFunctionExpression { Arguments: { } arguments } function => Function(function, arguments, ((SqlFunctionExpression)node).Arguments!),
                CaseExpression condition                       => Condition(condition),
                ValuesExpression { RowValues: [var first, ..] rows } values
                    => values.Update([.. rows.Select(row => row.Update([.. row.Values.Select((value, column) => Converted(first.Values[column], value))]))]),
                SetOperationBase operation                     => SetOperation(operation),
                UpdateExpression update                        => Setters(update),
                var other                                      => other
            };

        /// <summary><c>x::timestamp</c> of an instant as its UTC clock time, <c>x AT TIME ZONE 'UTC'</c>.</summary>
        private SqlExpression InUtc(SqlUnaryExpression cast)
        {
            if (ClockOf(cast.Operand, kinds) is { } given) return new SqlUnaryExpression(ExpressionType.Convert, given, cast.Type, cast.TypeMapping);
            var clock = TimestampAtUtc.Converted(cast.Operand, KindMapping(false), sql, kinds: kinds);
            var typed = new AtTimeZoneExpression(cast.Operand, ((AtTimeZoneExpression)clock).TimeZone, cast.Type, cast.TypeMapping);
            Made.AddOrUpdate(typed, new(null));
            return typed;
        }

        /// <summary>Whether <paramref name="zone"/> reads the clock of a time zone the query names: UTC is what Npgsql writes for a part.</summary>
        private static bool IsNamed(SqlExpression zone) => zone is not SqlConstantExpression { Value: "UTC" };

        /// <summary><paramref name="value"/> as the kind of timestamp the node around it was written for, which is what <paramref name="before"/> was declared as.</summary>
        private SqlExpression Given(SqlExpression before, SqlExpression value)
            => Declared(before) is { } wanted && kinds.Of(value) is { } held && held != wanted ? As(value, KindMapping(wanted)) : value;

        private SqlBinaryExpression Pair(SqlBinaryExpression pair)
        {
            if (pair is { Left: PgRowValueExpression left, Right: PgRowValueExpression right } && left.Values.Count == right.Values.Count)
            {
                var members = left.Values.Zip(right.Values, Both).ToList();
                return pair.Update(left.Update([.. members.Select(m => m.Left)]), right.Update([.. members.Select(m => m.Right)]));
            }

            var (one, other) = Both(pair.Left, pair.Right);
            return pair.Update(one, other);
        }

        /// <summary>
        /// Two values brought to one type. The bound is converted, not the column beside it, whose index stays usable; a
        /// value that reads no column, as <c>now()</c>, is converted instead of the bound, for an index on that. Npgsql refuses such a
        /// pair of its own, so one that is here came through this library, as an element of a list typed by the range it is asked of.
        /// </summary>
        private (SqlExpression Left, SqlExpression Right) Both(SqlExpression left, SqlExpression right)
            => (kinds.Of(left), kinds.Of(right)) switch
            {
                // A plain column's clock time read as local time whose conversion Npgsql dropped, as of (DateTimeOffset)x.At3.DateTime: PostgreSQL
                // makes it here, as in 11.0.0. Not where the statement's conversions of local time are made in UTC, as the other side's is then (#1139).
                _ when !localIsUtc && (IsPlainLocalClock(left) || IsPlainLocalClock(right)) => (left, right),
                (false, true) => ReadsAColumn(right) ? (As(left, right), right) : (left, As(right, left)),
                (true, false) => ReadsAColumn(left) ? (left, As(right, left)) : (As(left, right), right),
                _             => (left, right)
            };

        /// <summary>Whether <paramref name="value"/> is read as local time (<see cref="LocalClockValue"/>) and reads no value of this library.</summary>
        private static bool IsPlainLocalClock(SqlExpression value) => Reads(value, part => LocalClockValue.In(part) is not null) && !Reads(value, IsOwn);

        private SqlFunctionExpression Function(SqlFunctionExpression function, IReadOnlyList<SqlExpression> arguments, IReadOnlyList<SqlExpression> before)
            => (function.Name, arguments) switch
            {
                ("COALESCE" or "GREATEST" or "LEAST", _) when kinds.Mixes(function)
                                                                        => Brought(((SqlFunctionExpression)function.Update(function.Instance, [.. arguments.Select(Zoned)])).ApplyTypeMapping(KindMapping(true))),
                // Npgsql truncates a timestamptz in UTC, with a third argument; a value of both kinds was declared as its first arm (#1092).
                ("date_trunc", [var unit, var truncated]) when kinds.Of(truncated) == true && Kind(function.TypeMapping) == false
                                                                        => (SqlFunctionExpression)sql.Function("date_trunc", [unit, truncated, sql.Constant("UTC", typeMappingSource.FindMapping(typeof(string))!)],
                                                                               nullable: true, argumentsPropagateNullability: [false, true, false], function.Type, KindMapping(true)),
                // The date of x.ToUniversalTime() is read of the value as it was given, which PostgreSQL converts in the session's time zone.
                ("date_trunc", [_, _, _]) when Reads(before[1], part => LocalClockValue.In(part) is not null) => function,
                ("date_trunc", [var unit, var truncated, var zone]) when kinds.Of(truncated) == false
                                                                        => function.Update(function.Instance, [unit, As(truncated, KindMapping(true)), zone]),
                // Npgsql asks a part of a clock time only: of a timestamptz PostgreSQL gives the session's.
                // One of ToLocalTime() is read of the value as it was given (#1139).
                ("date_part", [_, var given]) when LocalClockValue.In(given) is not null => function,
                ("date_part", [var part, var asked]) when kinds.Of(asked) == true
                                                                        => function.Update(function.Instance, [part, As(asked, KindMapping(false))]),
                // The constructor of a range: tsrange(timestamptz, …) does not exist, and a part of a value of both kinds,
                // (r.Open.LowerBound() ?? r.CreatedAt).Date, holds a timestamptz that its translation did not know of (#1139).
                ("tsrange" or "tstzrange", _) when RangeElement(function.TypeMapping) is { } zone && arguments.Any(argument => kinds.Of(argument) == !zone)
                                                                        => function.Update(function.Instance, [.. arguments.Select(argument => kinds.Of(argument) == !zone ? As(argument, KindMapping(zone)) : argument)]),
                // Add is built after this step, by ValueSetSqlGuard, which casts the array it makes of the element (#1139).
                ("array_position" or "array_append" or "array_remove" or ValueSetSqlGuard.CanonicalAdd, [var array, var item, ..])
                                                                        => function.Update(function.Instance, [array, Element(array, item), .. arguments.Skip(2)]),
                ("array_prepend", [var item, var array])                => function.Update(function.Instance, [Element(array, item), array]),
                // The text around it takes the value as it is held (Visited).
                (LocalClockValue.OffsetPlaceholder, _)                  => function,
                ("array_cat", [var left, var right])                    => function.Update(function.Instance, [Array(right, left), Array(left, right)]),
                // These take either kind and give it back, ask nothing of the clock, or were given theirs above. to_jsonb is written by
                // the setter around it (Document).
                ("COALESCE" or "GREATEST" or "LEAST" or "max" or "min" or "count" or "isfinite" or "date_trunc" or "date_part" or "to_jsonb" or "array_agg" or "tsrange" or "tstzrange", _) => function,
                _ when before.Count == arguments.Count                  => function.Update(function.Instance, [.. arguments.Select((argument, i) => before[i] is AtTimeZoneExpression ? argument : Given(before[i], argument))]),
                _                                                       => function
            };

        /// <summary>
        /// A condition whose results are of both kinds, with each <c>timestamp</c> result as a <c>timestamptz</c> in UTC, which
        /// is what PostgreSQL makes of the pair: so the value it returns keeps <see cref="DateTimeKind.Utc"/>.
        /// </summary>
        private CaseExpression Condition(CaseExpression condition)
        {
            if (!kinds.Mixes(condition)) return condition;
            SqlExpression[] results = [.. condition.WhenClauses.Select(clause => clause.Result), .. condition.ElseResult is { } rest ? new[] { rest } : []];
            var converted = results.Select(Zoned).ToArray();
            return Brought(condition.Update(
                condition.Operand,
                [.. condition.WhenClauses.Select((clause, index) => converted[index] == clause.Result ? clause : new CaseWhenClause(clause.Test, converted[index]))],
                condition.ElseResult is null ? null : converted[^1]));
        }

        /// <summary>
        /// A value looked up in a subquery. The side that holds the bounds is converted, so a column on the other, or one
        /// the subquery reads, keeps its index.
        /// </summary>
        private InExpression Membership(InExpression membership, SelectExpression rows)
        {
            var projected = rows.Projection[0].Expression;
            if (!Mixed(membership.Item, projected)) return membership;
            return IsOurs(membership.Item) || !ReadsAColumn(membership.Item)
                       ? membership.Update(Converted(projected, membership.Item), rows, null, null)
                       : membership.Update(membership.Item, Projected([membership.Item], rows), null, null);
        }

        /// <summary>
        /// A set operation whose arms project both kinds in one column, with the <c>timestamp</c> arm as a <c>timestamptz</c>
        /// in UTC, which is what PostgreSQL makes of the pair: the column keeps <see cref="DateTimeKind.Utc"/>, and
        /// <see cref="Kinds"/> knows it as a <c>timestamptz</c> where it is read.
        /// </summary>
        private SetOperationBase SetOperation(SetOperationBase operation)
        {
            var (first, second) = (operation.Source1, operation.Source2);
            if (first.Projection.Count != second.Projection.Count) return operation;

            var mixed = Enumerable.Range(0, first.Projection.Count)
                                  .Where(column => (kinds.Of(first.Projection[column].Expression), kinds.Of(second.Projection[column].Expression)) is (true, false) or (false, true))
                                  .ToHashSet();
            return mixed.Count == 0
                       ? operation
                       : operation.Update(Projected(first, (column, value) => mixed.Contains(column) ? Zoned(value) : value),
                                          Projected(second, (column, value) => mixed.Contains(column) ? Zoned(value) : value));
        }

        /// <summary><paramref name="select"/>, projecting each value as the kind of timestamp <paramref name="targets"/> has in its place.</summary>
        private SelectExpression Projected(IReadOnlyList<SqlExpression> targets, SelectExpression select)
            => targets.Count != select.Projection.Count ? select : Projected(select, (column, value) => Converted(targets[column], value));

        private static SelectExpression Projected(SelectExpression select, Func<int, SqlExpression, SqlExpression> convert)
        {
            var projections = select.Projection.Select((projection, index) => projection.Update(convert(index, projection.Expression))).ToList();
            if (projections.SequenceEqual(select.Projection)) return select;

            // SELECT DISTINCT orders by what it projects only.
            var orderings = select.Orderings.Select(
                ordering => select.Projection.Select((projection, index) => (projection, index)).FirstOrDefault(p => p.projection.Expression.Equals(ordering.Expression)) is { projection: not null, index: var at }
                                ? ordering.Update(projections[at].Expression)
                                : ordering).ToList();
            return select.Update(select.Tables, select.Predicate, select.GroupBy, select.Having, projections, orderings, select.Offset, select.Limit);
        }

        /// <summary>Whether <paramref name="value"/>, or what it is a step of, picks one of several values, the first of which is a clock time converted in UTC.</summary>
        private bool BeginsWithAClockTime(SqlExpression value)
        {
            while (value is SqlBinaryExpression { OperatorType: ExpressionType.Add or ExpressionType.Subtract, Left: var from }) value = from;
            return Kinds.Arms(value) is [AtTimeZoneExpression { Operand: var first }, ..] && kinds.Of(first) == false;
        }

        private UpdateExpression Setters(UpdateExpression update)
            => update.Update(
                update.SelectExpression,
                [.. update.ColumnValueSetters.Select(setter => Document(setter.Column, Array(setter.Column, One(setter.Column, setter.Value))) is var value && value == setter.Value
                                                                   ? setter
                                                                   : new ColumnValueSetter(setter.Column, value))]);

        /// <summary>
        /// A bound written into a <c>timestamptz</c> property of a JSON document: <c>to_jsonb</c> of a <c>timestamp</c>
        /// writes no offset, and SQL then reads the property in the session's time zone. The text is written here, from
        /// the UTC clock time (<see cref="UtcText"/>). A value that holds a <c>timestamptz</c> already, as one of both kinds
        /// or <c>bound.ToUniversalTime()</c>, stays PostgreSQL's own text: within three hours of the last value it is
        /// past year 9999 in UTC and loads only as the session prints it, which 10.7.0 answered as memory does. Written into a
        /// <c>timestamp</c> property, such a value is its UTC clock time: with an offset, EF Core read it as another one (#1139).
        /// </summary>
        private SqlExpression Document(ColumnExpression column, SqlExpression value)
        {
            if (value is not SqlFunctionExpression { Arguments: { } arguments } function || JsonDocumentCopy.Into(function) is not var (@base, _)) return value;

            var written = arguments[2];
            if (JsonDocumentCopy.WrittenTo(column, function) is { } property && Kind(property.GetRelationalTypeMapping()) is { } zone
             && written is SqlFunctionExpression { Name: "to_jsonb", Arguments: [var scalar] } json && IsOurs(scalar)
             // A clock time read as local time is a moment, whose text PostgreSQL writes with the offset: EF Core gives the process's clock time back.
             && LocalClockValue.In(scalar) is null)
            {
                // ToLocalTime() of a value of both kinds whose first arm is a clock time is written as the moment, whose text has the offset, as in 11.0.0: EF Core gives it back on the
                // process's clock, whichever the session's is. Any other is a clock time: an offset with seconds, from before the zone took a standard time, .NET doesn't read.
                if (!zone && scalar is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var moment } local && SessionClock.IsLocalTime(local)
                 && (LocalClockValue.In(moment) ?? moment) is var chosen && kinds.Of(chosen) == true && (Declared(chosen) == false || BeginsWithAClockTime(chosen))
                 // The local time of a clock time's moment is that clock time.
                 && !(moment is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var origin } && kinds.Of(origin) == false)) written = json.Update(json.Instance, [moment]);
                else if (kinds.Of(scalar) == !zone) written = json.Update(json.Instance, [zone ? UtcText(scalar) : As(scalar, KindMapping(false))]);
                // SpecifyKind(x, Utc) is a clock time taken for UTC, and is written as one too.
                else if (zone && scalar is AtTimeZoneExpression { TimeZone: SqlConstantExpression { Value: "UTC" }, Operand: var clock } && kinds.Of(clock) == false)
                    written = json.Update(json.Instance, [UtcText(clock)]);
            }

            return function.Update(function.Instance, [Document(column, @base), arguments[1], written, .. arguments.Skip(3)]);
        }

        /// <summary>
        /// The text <c>to_jsonb</c> writes for a <c>timestamptz</c> in a UTC session, made from the UTC clock time
        /// <paramref name="clock"/>, a <c>timestamp</c>: <c>2026-01-15T12:30:00+00:00</c>, <c>0044-03-15T12:00:00+00:00 BC</c>,
        /// <c>infinity</c>. <c>to_jsonb</c> of the <c>timestamptz</c> itself prints it in the session's time zone, whose offset
        /// has seconds before the zone took a standard time (<c>1850-06-01T12:53:28+00:53:28</c> in Berlin), and .NET reads no
        /// such offset: the row no longer loaded (#1114). NULL stays NULL.
        /// </summary>
        private SqlExpression UtcText(SqlExpression clock)
        {
            var text = typeMappingSource.FindMapping(typeof(string))!;
            var flag = typeMappingSource.FindMapping(typeof(bool))!;
            SqlExpression Text(string value) => new SqlConstantExpression(value, typeof(string), text);
            SqlExpression Like(SqlExpression value, string pattern) => new LikeExpression(value, Text(pattern), null, flag);
            SqlExpression Concat(params SqlExpression[] parts)
                => new SqlFunctionExpression("concat", parts, nullable: false, argumentsPropagateNullability: [.. parts.Select(_ => false)], typeof(string), text);

            var iso = new SqlFunctionExpression(
                "jsonb_extract_path_text",
                [
                    new SqlFunctionExpression("to_jsonb", [clock], nullable: true, argumentsPropagateNullability: [true], typeof(string), null),
                    new SqlFragmentExpression("VARIADIC '{}'::text[]", typeof(string), null)
                ],
                nullable: true, argumentsPropagateNullability: [true, false], typeof(string), text);

            return new CaseExpression(
                [
                    new CaseWhenClause(
                        Like(iso, "%T% BC"),
                        Concat(new SqlFunctionExpression("left", [iso, new SqlConstantExpression(-3, typeof(int), typeMappingSource.FindMapping(typeof(int))!)],
                                                         nullable: true, argumentsPropagateNullability: [true, false], typeof(string), text),
                               Text("+00:00 BC"))),
                    // infinity and -infinity have no time, and no offset.
                    new CaseWhenClause(Like(iso, "%T%"), Concat(iso, Text("+00:00")))
                ],
                iso);
        }

        /// <summary><paramref name="value"/> as a <c>timestamptz</c>, in UTC, where it holds a <c>timestamp</c>.</summary>
        private SqlExpression Zoned(SqlExpression value) => kinds.Of(value) == false ? As(value, KindMapping(true)) : value;

        private RelationalTypeMapping KindMapping(bool zone)
            => typeMappingSource.FindMapping(typeof(DateTime), zone ? "timestamp with time zone" : "timestamp without time zone")!;

        /// <summary>The mapping of what <paramref name="target"/> holds, which is not what it is declared as where <see cref="Kinds"/> says so.</summary>
        private RelationalTypeMapping? MappingOf(SqlExpression target)
            => kinds.Of(target) is { } zone ? Kind(target.TypeMapping) == zone ? target.TypeMapping : KindMapping(zone) : target.TypeMapping;

        /// <summary><paramref name="values"/>, each as the type <paramref name="target"/> is declared as, so what reads it stays right.</summary>
        private IEnumerable<SqlExpression> Like(SqlExpression target, IReadOnlyList<SqlExpression> values)
        {
            var any = IsOurs(target) || values.Any(IsOurs);
            return values.Select(value => any ? Converted(target, value) : value);
        }

        private SqlExpression One(SqlExpression target, SqlExpression value) => Mixed(target, value) ? Converted(target, value) : value;

        /// <summary><paramref name="item"/> as an element of <paramref name="array"/>.</summary>
        private SqlExpression Element(SqlExpression array, SqlExpression item)
            => Mixed(array, item) ? Converted(ElementOf(array.TypeMapping), item) : item;

        /// <summary>
        /// The list <paramref name="any"/> asks for a value that reads a bound or is of both kinds. Beside one that Npgsql declares as a clock time EF Core sends the list as clock times,
        /// among which Npgsql refuses a Utc value: each is sent by its ticks, as a single parameter is (<see cref="SessionZoneTimestampMapping"/>, #1139).
        /// </summary>
        private SqlExpression ByTheirTicks(PgAnyExpression any)
            => any.Array is SqlParameterExpression list && ElementOf(list.TypeMapping) is { Converter: null } element && element.ClrType == typeof(DateTime) && Kind(element) == false
            && IsOfABoundOrBoth(any.Item, kinds, sources) && sql is NpgsqlSqlExpressionFactory npgsql && element.WithComposedConverter(Ticks) is RelationalTypeMapping ticks
                   ? npgsql.Any(new SqlConstantExpression(default(DateTime), typeof(DateTime), ticks), list.ApplyTypeMapping(null), any.OperatorType).Array
                   : any.Array;

        private static readonly ValueConverter<DateTime, DateTime> Ticks = new(value => DateTime.SpecifyKind(value, DateTimeKind.Unspecified), value => value);

        /// <summary>
        /// An array written out, <c>ARRAY[…]</c>, with its elements as those of <paramref name="target"/>. Each element is
        /// asked what it holds: one of both kinds, <c>bound ?? column</c>, holds a <c>timestamptz</c> whatever the array is
        /// declared as, and a cast of the array would read it in the session's time zone (#1105). An array declared as the
        /// other kind is typed as the target's too, where its elements already hold the target's kind.
        /// </summary>
        private SqlExpression Array(SqlExpression target, SqlExpression value)
        {
            return value is PgNewArrayExpression array && ElementOf(target.TypeMapping) is { } wanted && Kind(wanted) is { } zone
                && (IsOurs(array) || IsOurs(target)) && (Kind(ElementOf(array.TypeMapping)) != zone || array.Expressions.Any(element => kinds.Of(element) is { } held && held != zone))
                       ? new PgNewArrayExpression([.. array.Expressions.Select(element => Converted(wanted, element))], array.Type, target.TypeMapping)
                       : value;
        }

        /// <summary>
        /// <paramref name="value"/> as an element of the range or multirange <paramref name="range"/>, where it is a single
        /// value and not a range: <c>tsrange @> timestamptz</c> is no operator, and a value of both kinds holds a
        /// <c>timestamptz</c> that its translation did not know of (#1105).
        /// </summary>
        private SqlExpression InRange(SqlExpression range, SqlExpression value)
            => RangeElement(range.TypeMapping) is { } zone && kinds.Of(value) is { } held && held != zone ? As(value, KindMapping(zone)) : value;

        private static bool? RangeElement(RelationalTypeMapping? range)
            => range?.StoreType.ToLowerInvariant() switch
            {
                "tsrange" or "tsmultirange"     => false,
                "tstzrange" or "tstzmultirange" => true,
                _                               => null
            };

        private RelationalTypeMapping? ElementOf(RelationalTypeMapping? array)
            => array?.StoreType is { } store && store.EndsWith("[]", StringComparison.Ordinal) ? typeMappingSource.FindMapping(typeof(DateTime), store[..^2]) : null;

        private SqlExpression Converted(SqlExpression target, SqlExpression value) => kinds.Of(target) is null ? value : Converted(MappingOf(target), value);

        private SqlExpression Converted(RelationalTypeMapping? target, SqlExpression value)
            => Kind(target) is { } wanted && kinds.Of(value) is { } held && held != wanted ? As(value, target!) : value;

        /// <summary>Whether a pair is this library's to convert: one side reads a bound, or holds two plain columns it converted.</summary>
        private bool Mixed(SqlExpression left, SqlExpression right) => IsOurs(left) || IsOurs(right);

        private bool IsOurs(SqlExpression value) => Reads(value, node => IsOwn(node) || node is SqlExpression { TypeMapping: { StoreType: var store } own } && store.EndsWith("[]", StringComparison.Ordinal) && ConvertedElement.IsOwn(own) || BroughtTogether(node));

        /// <summary>Whether <paramref name="value"/> reads a clock time and a moment that were brought together.</summary>
        private bool HoldsBoth(SqlExpression value) => Reads(value, BroughtTogether);

        private bool BroughtTogether(Expression node) => _brought.Contains(node) || node is ColumnExpression column && kinds.IsZoned(column);

        private SqlExpression As(SqlExpression value, SqlExpression target) => As(value, MappingOf(target)!);

        // A constant is cast to its own type first: this library writes its literal without a type, and PostgreSQL reads an
        // untyped literal before AT TIME ZONE as a timestamptz in the session's time zone (#1105).
        private SqlExpression As(SqlExpression value, RelationalTypeMapping target)
            => TimestampAtUtc.Converted(value is SqlConstantExpression { TypeMapping: { } own } constant && Kind(own) is not null ? sql.Convert(constant, constant.Type, own) : value,
                     typeMappingSource.FindMapping(value.Type, target.StoreType) ?? target, sql, kinds: kinds);

        private static bool ReadsAColumn(SqlExpression expression) => Reads(expression, node => node is ColumnExpression or ScalarSubqueryExpression);
    }

    /// <summary>
    /// Converts what a range or a set of timestamps is asked with, or made of, and nothing beside it: <c>x @> v</c>, <c>x = y</c>,
    /// <c>tsrange(a, b)</c> with the test around it. A plain clause of the same statement is Npgsql's own (#1139).
    /// </summary>
    private sealed class Operands(Rewriter rewriter) : ExpressionVisitor
    {
        /// <summary>Whether <paramref name="statement"/> asks a range or a set of timestamps something with a local time.</summary>
        public static bool In(Expression statement)
            => Reads(statement, node => node is SqlExpression value and not ColumnExpression && HasPart(value) && Reads(value, part => part is SqlUnaryExpression cast && SessionClock.IsLocalTime(cast)));

        public override Expression? Visit(Expression? node)
            => node is SqlExpression value and not ColumnExpression && (IsRangeOrSet(value) || HasPart(value)) ? rewriter.Visit(value) : base.Visit(node);

        private static bool HasPart(SqlExpression value)
        {
            var parts = new Parts();
            parts.Look(value);
            return parts.Found;
        }

        private static bool IsRangeOrSet(Expression value)
            => value is SqlExpression { TypeMapping: { } mapping } && ConvertedElement.IsOwn(mapping)
            && (mapping.StoreType is "tsrange" or "tstzrange" or "tsmultirange" or "tstzmultirange"
             || mapping.StoreType.EndsWith("[]", StringComparison.Ordinal) && mapping.StoreType.StartsWith("timestamp", StringComparison.Ordinal));

        /// <summary>Looks at the expressions directly under one.</summary>
        private sealed class Parts : ExpressionVisitor
        {
            public bool Found { get; private set; }

            public void Look(SqlExpression value) => base.VisitExtension(value);

            public override Expression? Visit(Expression? node)
            {
                Found |= node is not null && IsRangeOrSet(node);
                return node;
            }
        }
    }

    /// <summary>Whether an expression reads a value the library mapped: a bound, an element, a value bound as one.</summary>
    private static bool IsOwn(Expression node)
        => node is SqlExpression { TypeMapping: { } mapping } value && Kind(mapping) is not null && (ConvertedElement.IsOwn(mapping) || StoredInfinityPart.WasOwn(value));

    internal static bool Reads(Expression expression, Func<Expression, bool> test)
    {
        var finder = new Finder(test);
        finder.Visit(expression);
        return finder.Found;
    }

    private sealed class Finder(Func<Expression, bool> test) : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            Found |= node is not null && !Found && test(node);
            return Found ? node : base.Visit(node);
        }
    }
}
