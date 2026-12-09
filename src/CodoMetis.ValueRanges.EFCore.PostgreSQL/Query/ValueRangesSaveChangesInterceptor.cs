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
/// the row saved without an error and every later read of it threw. Each added or modified property that holds
/// such a range, or a range set holding one, now throws <see cref="InvalidOperationException"/> naming it. A
/// query is not refused: the server canonicalizes both sides of a comparison alike. A property inside a JSON
/// column is not refused either: its document keeps the literal, which loads. With the conversions on, the last
/// date is <c>infinity</c> and nothing registers a check, so the interceptor does nothing. <c>ExecuteUpdate</c>
/// bypasses the change tracker; <see cref="LastDateUpdateRefusal"/> checks its setters (#710).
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

            foreach (var property in entry.Properties)
                LastDateRefusal.Check(property.CurrentValue);

            foreach (var complex in entry.ComplexProperties)
                Check(complex);
        }
    }

    private static void Check(ComplexPropertyEntry complex)
    {
        if (complex.Metadata.ComplexType.IsMappedToJson()) return;

        foreach (var property in complex.Properties)
            LastDateRefusal.Check(property.CurrentValue);

        foreach (var nested in complex.ComplexProperties)
            Check(nested);
    }
}
