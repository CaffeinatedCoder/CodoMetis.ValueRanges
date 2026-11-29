using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime.Tests;

/// <summary>
/// A NodaTime set member called on a value whose type is a set interface gives the SQL of the same call
/// on the set type (#578). The rewrite is the core EF package's; this holds it for a set type a satellite
/// registers.
/// </summary>
[TestClass]
public sealed class InterfaceTypedRangeSetQueryTranslationTests
{
    [TestMethod]
    public void ALocalDateRangeSet_ThroughItsInterfaces_TranslatesAsTheSetType()
    {
        using var context = new NodaTestDbContext();
        var reservations = context.Reservations;

        LocalDateRangeSet set                               = LocalDateRangeSet.Parse("{[2026-03-01,2026-03-05)}", null);
        IRangeSet<LocalDateRange, LocalDate> declared      = set;
        IRangeSetOperations<LocalDateRangeSet> operations = set;

        string[] throughTheInterface =
        [
            reservations.Where(r => declared.Contains(r.Day)).ToQueryString().Replace("@declared", "@set"),
            reservations.Where(r => operations.Contains(r.BlockedDays)).ToQueryString().Replace("@operations", "@set"),
            reservations.Where(r => ((IRangeSet<LocalDateRange, LocalDate>)r.BlockedDays).Contains(r.Day)).ToQueryString(),
            reservations.Where(r => ((IRangeSetOperations<LocalDateRangeSet>)r.BlockedDays).Contains(set)).ToQueryString()
        ];

        string[] onTheSetType =
        [
            reservations.Where(r => set.Contains(r.Day)).ToQueryString(),
            reservations.Where(r => set.Contains(r.BlockedDays)).ToQueryString(),
            reservations.Where(r => r.BlockedDays.Contains(r.Day)).ToQueryString(),
            reservations.Where(r => r.BlockedDays.Contains(set)).ToQueryString()
        ];

        for (var index = 0; index < onTheSetType.Length; index++)
        {
            StringAssert.Contains(onTheSetType[index], "FROM \"Reservations\"", $"query {index} did not reach the table");
            Assert.AreEqual(onTheSetType[index], throughTheInterface[index], $"query {index}");
        }
    }
}
