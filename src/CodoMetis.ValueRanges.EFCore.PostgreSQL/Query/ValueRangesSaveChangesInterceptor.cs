using System.Runtime.CompilerServices;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Refuses, before <c>SaveChanges</c> writes anything, a date range that would be stored unreadable (#627).
/// </summary>
/// <remarks>
/// With <c>Npgsql.DisableDateTimeInfinityConversions</c> set, the last date of a type is a plain date, and
/// PostgreSQL canonicalizes a range ending inclusively on it, <c>[x, 9999-12-31]</c>, to
/// <c>[x, 10000-01-01)</c>. Neither <see cref="DateOnly"/> nor NodaTime's <c>LocalDate</c> holds that date, so
/// the row saved without an error and every later read of it threw. Each property an added entity holds, or a modified one writes, that holds
/// such a range, or a range set holding one, now throws <see cref="InvalidOperationException"/> naming it. A
/// query is not refused: the server canonicalizes both sides of a comparison alike. A property inside a JSON
/// column is not refused either: its document keeps the literal, which loads. With the conversions on, the last
/// date is <c>infinity</c> and only an <c>NpgsqlRange&lt;DateTime&gt;</c> on a <c>daterange</c>, whose last day is sent
/// as a date unless it is <see cref="DateTime.MaxValue"/>, is checked (#976). <c>ExecuteUpdate</c>
/// bypasses the change tracker; <see cref="LastDateUpdateRefusal"/> checks its setters (#710).
/// <para>
/// What is checked is what the column receives. A property of the consumer's own type that a value converter stores
/// as a date range, <c>HasConversion(s =&gt; s.Range, r =&gt; new Stay(r))</c>, holds no range as its model value: the
/// check read only that, and the row was saved and never loaded again (#872, #873). The value its converter writes,
/// where it is one of the library's range or range set types, is checked in its place.
/// </para>
/// </remarks>
internal sealed class ValueRangesSaveChangesInterceptor : ISaveChangesInterceptor
{
    public InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Check(eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void Check(DbContext? context)
    {
        if (context is null || !WritesCoveredRanges(context.Model)) return;

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified) || entry.Metadata.IsMappedToJson()) continue;

            // A modified entry writes only its modified columns, so an untouched property is left alone, as the row
            // already holds it (#733).
            var modifiedOnly = entry.State == EntityState.Modified;

            foreach (var property in entry.Properties)
                if (!modifiedOnly || property.IsModified)
                    Check(property);

            foreach (var complex in entry.ComplexProperties)
                Check(complex, modifiedOnly);
        }
    }

    private static void Check(ComplexPropertyEntry complex, bool modifiedOnly)
    {
        if (complex.Metadata.ComplexType.IsMappedToJson()) return;

        foreach (var property in complex.Properties)
            if (!modifiedOnly || property.IsModified)
                Check(property);

        foreach (var nested in complex.ComplexProperties)
            Check(nested, modifiedOnly);
    }

    /// <summary>
    /// Whether <paramref name="model"/> maps a property to a date range a value passed may be refused for, so that a
    /// context without one is not walked: with the infinity conversions on only an <c>NpgsqlRange&lt;DateTime&gt;</c> on a
    /// <c>daterange</c> is (#976).
    /// </summary>
    private static bool WritesCoveredRanges(IModel model)
        => (bool)s_writesCoveredRanges.GetValue(model, static built => (object)built.GetEntityTypes().Any(Writes));

    private static readonly ConditionalWeakTable<IModel, object> s_writesCoveredRanges = new();

    private static bool Writes(ITypeBase type)
        => type.GetProperties().Any(property => HeldDateRanges.Of(property.FindRelationalTypeMapping(), property.ClrType) is { } held && LastDateRefusal.Covers(held.Element))
        || type.GetComplexProperties().Any(complex => Writes(complex.ComplexType));

    /// <summary>
    /// What the property writes into its column is what is checked: its value as its mapping's converter makes it, where
    /// the mapping writes a date range that may be refused. A range a converter stores as something else, such as text,
    /// is not: its column holds the converter's form, which loads.
    /// </summary>
    private static void Check(PropertyEntry property)
        => LastDateRefusal.Check(property.CurrentValue, property.Metadata.FindRelationalTypeMapping());
}
