using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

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
/// date is <c>infinity</c> and nothing registers a check, so the interceptor does nothing. <c>ExecuteUpdate</c>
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
        if (context is null || !LastDateRefusal.Any) return;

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

    /// <summary>What the property writes into its column: its value, or what its own converter makes of it.</summary>
    /// <remarks>
    /// A converter runs here only where it writes a value the check reads: one of the library's range or range set
    /// types, or Npgsql's own <c>NpgsqlRange&lt;T&gt;</c> over a refused date type (#891). An unrelated converter is
    /// not run a second time. One that throws here is left to throw where EF Core runs it, inside
    /// <c>DbUpdateException</c>, as it did before this check ran it. A range a converter stores as something else, such
    /// as text, is not checked: its column holds the converter's form, which loads.
    /// </remarks>
    private static void Check(PropertyEntry property)
    {
        if (property.Metadata.GetValueConverter() is not { } converter)
        {
            LastDateRefusal.Check(property.CurrentValue);
            return;
        }

        if (property.CurrentValue is not { } value || !LastDateRefusal.Reads(converter.ProviderClrType)) return;

        object? written;
        try
        {
            written = converter.ConvertToProvider(value);
        }
        catch (Exception)
        {
            // EF Core runs the converter again when it writes the row, and reports what it throws there.
            return;
        }

        LastDateRefusal.Check(written);
    }
}
