using System.Linq.Expressions;
using CodoMetis.ValueRanges;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit.Internal;

namespace CodoMetis.EFCore.SchemaKit.PostgreSQL;

// One file, three classes, one overload per range type and range set type on each of SchemaKit's three
// places an exclusion element can be written. C# does not infer a range's element type from a
// constraint, so no generic overload could take them all (#540); a type added to either library needs
// its two overloads here, and ValueRangesOverlapsSurfaceTests fails until it has them.

/// <summary>
/// <c>Overlaps</c> on <see cref="PgSchema{TEntity}" /> for the range and range set types of CodoMetis.ValueRanges
/// and CodoMetis.ValueRanges.NodaTime. The first element, so that a range or range set alone excludes an overlap whatever the other columns hold: <c>pg.Exclusion(pg.Overlaps(b => b.Period))</c>.
/// </summary>
/// <remarks>
/// Each overload is <c>WithUncheckedOperator(…, "&amp;&amp;")</c> with the operand's type checked by the
/// compiler: a property that is not a range or range set of these packages does not compile here. The
/// package writes no SQL of its own; SchemaKit renders the element and creates the constraint.
/// </remarks>
public static class PgSchemaOverlaps
{
    /// <summary>Starts the elements of an exclusion constraint with a <see cref="Int32Range" /> compared by <c>&amp;&amp;</c> (<c>int4range</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Int32Range?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="Int32RangeSet" /> compared by <c>&amp;&amp;</c> (<c>int4multirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Int32RangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="Int64Range" /> compared by <c>&amp;&amp;</c> (<c>int8range</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Int64Range?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="Int64RangeSet" /> compared by <c>&amp;&amp;</c> (<c>int8multirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Int64RangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="DecimalRange" /> compared by <c>&amp;&amp;</c> (<c>numrange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DecimalRange?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="DecimalRangeSet" /> compared by <c>&amp;&amp;</c> (<c>nummultirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DecimalRangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="DateRange" /> compared by <c>&amp;&amp;</c> (<c>daterange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateRange?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="DateRangeSet" /> compared by <c>&amp;&amp;</c> (<c>datemultirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateRangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="DateTimeRange" /> compared by <c>&amp;&amp;</c> (<c>tsrange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateTimeRange?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="DateTimeRangeSet" /> compared by <c>&amp;&amp;</c> (<c>tsmultirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateTimeRangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="DateTimeOffsetRange" /> compared by <c>&amp;&amp;</c> (<c>tstzrange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateTimeOffsetRange?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="DateTimeOffsetRangeSet" /> compared by <c>&amp;&amp;</c> (<c>tstzmultirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateTimeOffsetRangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="TimeRange" /> compared by <c>&amp;&amp;</c> (<c>timerange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, TimeRange?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="TimeRangeSet" /> compared by <c>&amp;&amp;</c> (<c>timemultirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, TimeRangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="Float64Range" /> compared by <c>&amp;&amp;</c> (<c>float8range</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Float64Range?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="Float64RangeSet" /> compared by <c>&amp;&amp;</c> (<c>float8multirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Float64RangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="Float32Range" /> compared by <c>&amp;&amp;</c> (<c>float4range</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Float32Range?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="Float32RangeSet" /> compared by <c>&amp;&amp;</c> (<c>float4multirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Float32RangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="LocalDateRange" /> compared by <c>&amp;&amp;</c> (<c>daterange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, LocalDateRange?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="LocalDateRangeSet" /> compared by <c>&amp;&amp;</c> (<c>datemultirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, LocalDateRangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="LocalDateTimeRange" /> compared by <c>&amp;&amp;</c> (<c>tsrange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, LocalDateTimeRange?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="LocalDateTimeRangeSet" /> compared by <c>&amp;&amp;</c> (<c>tsmultirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, LocalDateTimeRangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="InstantRange" /> compared by <c>&amp;&amp;</c> (<c>tstzrange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, InstantRange?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="InstantRangeSet" /> compared by <c>&amp;&amp;</c> (<c>tstzmultirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, InstantRangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="YearMonthRange" /> compared by <c>&amp;&amp;</c> (<c>daterange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, YearMonthRange?>> range)
        where TEntity : class
        => pg.WithUncheckedOperator(range, RangeOperator.Overlaps);

    /// <summary>Starts the elements of an exclusion constraint with a <see cref="YearMonthRangeSet" /> compared by <c>&amp;&amp;</c> (<c>datemultirange</c>).</summary>
    /// <param name="pg">The factory <c>DeclarePostgres</c> hands in.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this PgSchema<TEntity> pg, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, YearMonthRangeSet?>> rangeSet)
        where TEntity : class
        => pg.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
}

/// <summary>
/// <c>Overlaps</c> on <see cref="ExclusionDraft{TEntity}" /> for the range and range set types of CodoMetis.ValueRanges
/// and CodoMetis.ValueRanges.NodaTime. The element that turns a draft into a constraint's elements: <c>pg.Exclusion(pg.Equal(b => b.RoomId).Overlaps(b => b.Period))</c>.
/// </summary>
/// <remarks>
/// Each overload is <c>WithUncheckedOperator(…, "&amp;&amp;")</c> with the operand's type checked by the
/// compiler: a property that is not a range or range set of these packages does not compile here. The
/// package writes no SQL of its own; SchemaKit renders the element and creates the constraint.
/// </remarks>
public static class ExclusionDraftOverlaps
{
    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="Int32Range" /> compared by <c>&amp;&amp;</c> (<c>int4range</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Int32Range?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="Int32RangeSet" /> compared by <c>&amp;&amp;</c> (<c>int4multirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Int32RangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="Int64Range" /> compared by <c>&amp;&amp;</c> (<c>int8range</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Int64Range?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="Int64RangeSet" /> compared by <c>&amp;&amp;</c> (<c>int8multirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Int64RangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="DecimalRange" /> compared by <c>&amp;&amp;</c> (<c>numrange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DecimalRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="DecimalRangeSet" /> compared by <c>&amp;&amp;</c> (<c>nummultirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DecimalRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="DateRange" /> compared by <c>&amp;&amp;</c> (<c>daterange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="DateRangeSet" /> compared by <c>&amp;&amp;</c> (<c>datemultirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="DateTimeRange" /> compared by <c>&amp;&amp;</c> (<c>tsrange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateTimeRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="DateTimeRangeSet" /> compared by <c>&amp;&amp;</c> (<c>tsmultirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateTimeRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="DateTimeOffsetRange" /> compared by <c>&amp;&amp;</c> (<c>tstzrange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateTimeOffsetRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="DateTimeOffsetRangeSet" /> compared by <c>&amp;&amp;</c> (<c>tstzmultirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateTimeOffsetRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="TimeRange" /> compared by <c>&amp;&amp;</c> (<c>timerange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, TimeRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="TimeRangeSet" /> compared by <c>&amp;&amp;</c> (<c>timemultirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, TimeRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="Float64Range" /> compared by <c>&amp;&amp;</c> (<c>float8range</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Float64Range?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="Float64RangeSet" /> compared by <c>&amp;&amp;</c> (<c>float8multirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Float64RangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="Float32Range" /> compared by <c>&amp;&amp;</c> (<c>float4range</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Float32Range?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="Float32RangeSet" /> compared by <c>&amp;&amp;</c> (<c>float4multirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Float32RangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="LocalDateRange" /> compared by <c>&amp;&amp;</c> (<c>daterange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, LocalDateRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="LocalDateRangeSet" /> compared by <c>&amp;&amp;</c> (<c>datemultirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, LocalDateRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="LocalDateTimeRange" /> compared by <c>&amp;&amp;</c> (<c>tsrange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, LocalDateTimeRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="LocalDateTimeRangeSet" /> compared by <c>&amp;&amp;</c> (<c>tsmultirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, LocalDateTimeRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="InstantRange" /> compared by <c>&amp;&amp;</c> (<c>tstzrange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, InstantRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="InstantRangeSet" /> compared by <c>&amp;&amp;</c> (<c>tstzmultirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, InstantRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="YearMonthRange" /> compared by <c>&amp;&amp;</c> (<c>daterange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, YearMonthRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds, after the elements compared by <c>=</c>, a <see cref="YearMonthRangeSet" /> compared by <c>&amp;&amp;</c> (<c>datemultirange</c>).</summary>
    /// <param name="draft">The elements compared by <c>=</c> so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draft" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionDraft<TEntity> draft, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, YearMonthRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }
}

/// <summary>
/// <c>Overlaps</c> on <see cref="ExclusionElements{TEntity}" /> for the range and range set types of CodoMetis.ValueRanges
/// and CodoMetis.ValueRanges.NodaTime. A further element, for a constraint over more than one range: <c>pg.Equal(b => b.RoomId).Overlaps(b => b.Period).Overlaps(b => b.Hours)</c>.
/// </summary>
/// <remarks>
/// Each overload is <c>WithUncheckedOperator(…, "&amp;&amp;")</c> with the operand's type checked by the
/// compiler: a property that is not a range or range set of these packages does not compile here. The
/// package writes no SQL of its own; SchemaKit renders the element and creates the constraint.
/// </remarks>
public static class ExclusionElementsOverlaps
{
    /// <summary>Adds a <see cref="Int32Range" /> compared by <c>&amp;&amp;</c> (<c>int4range</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Int32Range?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="Int32RangeSet" /> compared by <c>&amp;&amp;</c> (<c>int4multirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Int32RangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="Int64Range" /> compared by <c>&amp;&amp;</c> (<c>int8range</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Int64Range?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="Int64RangeSet" /> compared by <c>&amp;&amp;</c> (<c>int8multirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Int64RangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="DecimalRange" /> compared by <c>&amp;&amp;</c> (<c>numrange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DecimalRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="DecimalRangeSet" /> compared by <c>&amp;&amp;</c> (<c>nummultirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DecimalRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="DateRange" /> compared by <c>&amp;&amp;</c> (<c>daterange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="DateRangeSet" /> compared by <c>&amp;&amp;</c> (<c>datemultirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="DateTimeRange" /> compared by <c>&amp;&amp;</c> (<c>tsrange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateTimeRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="DateTimeRangeSet" /> compared by <c>&amp;&amp;</c> (<c>tsmultirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateTimeRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="DateTimeOffsetRange" /> compared by <c>&amp;&amp;</c> (<c>tstzrange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateTimeOffsetRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="DateTimeOffsetRangeSet" /> compared by <c>&amp;&amp;</c> (<c>tstzmultirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, DateTimeOffsetRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="TimeRange" /> compared by <c>&amp;&amp;</c> (<c>timerange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, TimeRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="TimeRangeSet" /> compared by <c>&amp;&amp;</c> (<c>timemultirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, TimeRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="Float64Range" /> compared by <c>&amp;&amp;</c> (<c>float8range</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Float64Range?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="Float64RangeSet" /> compared by <c>&amp;&amp;</c> (<c>float8multirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Float64RangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="Float32Range" /> compared by <c>&amp;&amp;</c> (<c>float4range</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Float32Range?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="Float32RangeSet" /> compared by <c>&amp;&amp;</c> (<c>float4multirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, Float32RangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="LocalDateRange" /> compared by <c>&amp;&amp;</c> (<c>daterange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, LocalDateRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="LocalDateRangeSet" /> compared by <c>&amp;&amp;</c> (<c>datemultirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, LocalDateRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="LocalDateTimeRange" /> compared by <c>&amp;&amp;</c> (<c>tsrange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, LocalDateTimeRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="LocalDateTimeRangeSet" /> compared by <c>&amp;&amp;</c> (<c>tsmultirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, LocalDateTimeRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="InstantRange" /> compared by <c>&amp;&amp;</c> (<c>tstzrange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, InstantRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="InstantRangeSet" /> compared by <c>&amp;&amp;</c> (<c>tstzmultirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, InstantRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="YearMonthRange" /> compared by <c>&amp;&amp;</c> (<c>daterange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="range">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, YearMonthRange?>> range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(range, RangeOperator.Overlaps);
    }

    /// <summary>Adds a <see cref="YearMonthRangeSet" /> compared by <c>&amp;&amp;</c> (<c>datemultirange</c>).</summary>
    /// <param name="elements">The elements so far.</param>
    /// <param name="rangeSet">A property, or an expression over the entity.</param>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The elements, ready for <c>pg.Exclusion</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements" /> is null.</exception>
    public static ExclusionElements<TEntity> Overlaps<TEntity>(this ExclusionElements<TEntity> elements, [DeclarationLambda("PostgreSQL")] Expression<Func<TEntity, YearMonthRangeSet?>> rangeSet)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.WithUncheckedOperator(rangeSet, RangeOperator.Overlaps);
    }
}

/// <summary>The one operator this package names.</summary>
internal static class RangeOperator
{
    /// <summary>PostgreSQL's overlap operator, defined for every range and multirange type.</summary>
    public const string Overlaps = "&&";
}
