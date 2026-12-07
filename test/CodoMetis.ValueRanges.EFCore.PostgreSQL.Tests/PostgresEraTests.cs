using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// The text a SQL literal carries for a year before 1 (#626): PostgreSQL's era form for the date and
/// timestamp types, and nothing changed for any other type or year. <c>EraLiteralParityTests</c>
/// (integration) runs it against a server.
/// </summary>
[TestClass]
public sealed class PostgresEraTests
{
    [TestMethod]
    [DataRow("[0000-12-01,0000-12-31]", "daterange", "[0001-12-01 BC,0001-12-31 BC]")]
    [DataRow("{[-0001-01-01,0001-01-01)}", "datemultirange", "{[0002-01-01 BC,0001-01-01)}")]
    [DataRow("-4713-11-24", "date", "4714-11-24 BC")]
    [DataRow("-0001-01-01T12:30:00Z", "timestamp with time zone", "0002-01-01T12:30:00Z BC")]
    [DataRow("[0000-01-01T12:30:00.123456,)", "tsrange", "[0001-01-01T12:30:00.123456 BC,)")]
    [DataRow("0000-06-01T00:00:00+05:30", "timestamp with time zone[]", "0001-06-01T00:00:00+05:30 BC")]
    [DataRow("[2024-06-15,2024-06-20)", "daterange", "[2024-06-15,2024-06-20)")]
    [DataRow("0001-01-01", "date", "0001-01-01")]
    [DataRow("-infinity", "date", "-infinity")]
    [DataRow("(,infinity)", "tstzrange", "(,infinity)")]
    [DataRow("0000-01-01", "text[]", "0000-01-01")]
    [DataRow("[-1000,5)", "int4range", "[-1000,5)")]
    public void Literal_WritesTheEraFormForAYearBeforeOne_AndNothingElse(string text, string storeType, string expected)
        => Assert.AreEqual(expected, PostgresEra.Literal(text, storeType));
}
