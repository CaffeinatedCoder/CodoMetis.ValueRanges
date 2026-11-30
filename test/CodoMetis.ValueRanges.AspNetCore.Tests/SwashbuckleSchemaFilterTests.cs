using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace CodoMetis.ValueRanges.AspNetCore.Tests;

/// <summary>
/// Swashbuckle describes a type from its public properties, so a range, multirange or value set is an
/// object holding <c>LowerBound</c>, <c>Values</c> and the like, which is not what the API sends. The
/// documented <see cref="ValueRangesSchemaFilter"/> describes them as they are on the wire (#49). These
/// tests generate a real document both ways, and hold the documented snippet to this project's copy.
/// </summary>
[TestClass]
public sealed class SwashbuckleSchemaFilterTests
{
    private static async Task<JsonNode> GenerateDocument(Action<SwaggerGenOptions> configure)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(configure);

        await using var app = builder.Build();
        app.UseSwagger();
        app.MapPost("/booking", (Booking booking) => booking);
        app.MapGet("/period", (DateRange period) => period);
        await app.StartAsync();

        var json = await app.GetTestClient().GetStringAsync("/swagger/v1/swagger.json");
        return JsonNode.Parse(json)!;
    }

    /// <summary>Follows a <c>$ref</c> into <c>components/schemas</c>, or returns the inline schema.</summary>
    private static JsonNode Resolve(JsonNode document, JsonNode schema)
        => schema["$ref"]?.GetValue<string>() is { } reference
               ? document["components"]!["schemas"]![reference.Split('/')[^1]]!
               : schema;

    private static JsonNode BookingProperty(JsonNode document, string name)
    {
        var booking = Resolve(document, document["paths"]!["/booking"]!["post"]!["requestBody"]!["content"]!["application/json"]!["schema"]!);
        return Resolve(document, booking["properties"]![name]!);
    }

    /// <summary>The finding the filter exists for: without it a range is an object of its properties.</summary>
    [TestMethod]
    public async Task WithoutTheFilter_ARangeIsDescribedAsAnObject()
    {
        var document = await GenerateDocument(_ => { });

        var period = BookingProperty(document, "period");

        Assert.AreNotEqual("string", period["type"]?.GetValue<string>(), period.ToJsonString());
        Assert.IsNull(period["pattern"], period.ToJsonString());
    }

    [TestMethod]
    public async Task ARange_IsAStringWithTheLiteralPattern()
    {
        var document = await GenerateDocument(o => o.SchemaFilter<ValueRangesSchemaFilter>());

        var period = BookingProperty(document, "period");

        Assert.AreEqual("string", period["type"]?.GetValue<string>(), period.ToJsonString());
        Assert.AreEqual(PatternOf("RangePattern"), period["pattern"]?.GetValue<string>(), period.ToJsonString());
        Assert.IsNull(period["properties"], period.ToJsonString());
        StringAssert.Contains(period["description"]!.GetValue<string>(), "range literal over DateOnly");
    }

    [TestMethod]
    public async Task AMultirange_IsAStringWithTheMultirangePattern()
    {
        var document = await GenerateDocument(o => o.SchemaFilter<ValueRangesSchemaFilter>());

        var blocks = BookingProperty(document, "blocks");

        Assert.AreEqual("string", blocks["type"]?.GetValue<string>(), blocks.ToJsonString());
        Assert.AreEqual(PatternOf("MultirangePattern"), blocks["pattern"]?.GetValue<string>(), blocks.ToJsonString());
        Assert.IsNull(blocks["properties"], blocks.ToJsonString());
        Assert.IsNull(blocks["items"], blocks.ToJsonString());
        StringAssert.Contains(blocks["description"]!.GetValue<string>(), "multirange literal over DateOnly");
    }

    [TestMethod]
    public async Task AValueSet_IsAnArrayOfUniqueElements()
    {
        var document = await GenerateDocument(o => o.SchemaFilter<ValueRangesSchemaFilter>());

        var tags = BookingProperty(document, "tags");

        Assert.AreEqual("array", tags["type"]?.GetValue<string>(), tags.ToJsonString());
        Assert.IsTrue(tags["uniqueItems"]?.GetValue<bool>(), tags.ToJsonString());
        Assert.IsNull(tags["properties"], tags.ToJsonString());
        Assert.AreEqual("string", Resolve(document, tags["items"]!)["type"]?.GetValue<string>(), tags.ToJsonString());
    }

    /// <summary>The filter and the transformer must accept the same literals, so their patterns are one text.</summary>
    [TestMethod]
    [DataRow("RangePattern")]
    [DataRow("MultirangePattern")]
    public void ThePatterns_AreTheTransformers(string field)
        => Assert.AreEqual(Constant(typeof(ValueRangesSchemaTransformer), field), PatternOf(field));

    private static string PatternOf(string field) => Constant(typeof(ValueRangesSchemaFilter), field);

    private static string Constant(Type type, string field)
        => (string)type.GetField(field, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                       .GetRawConstantValue()!;

    /// <summary>
    /// docs/serialization.md carries the filter for users to copy. This file is the copy that is compiled
    /// and tested; the documented one must be the same text, from its summary to its last brace.
    /// </summary>
    [TestMethod]
    public void DocumentedSnippet_IsThisFile()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "CodoMetis.ValueRanges.slnx")))
            root = root.Parent;
        Assert.IsNotNull(root, "Repository root (CodoMetis.ValueRanges.slnx) not found above the test output.");

        static string Normalize(string text) => text.Replace("\r\n", "\n");

        var source = Normalize(File.ReadAllText(Path.Combine(
            root.FullName, "test", "CodoMetis.ValueRanges.AspNetCore.Tests", "ValueRangesSchemaFilter.cs")));
        var snippet = source[source.IndexOf("/// <summary>", StringComparison.Ordinal)..].TrimEnd();
        var docs    = Normalize(File.ReadAllText(Path.Combine(root.FullName, "docs", "serialization.md")));

        Assert.IsTrue(docs.Contains(snippet, StringComparison.Ordinal),
            "docs/serialization.md no longer carries ValueRangesSchemaFilter verbatim. Copy the class "
          + "from test/CodoMetis.ValueRanges.AspNetCore.Tests/ValueRangesSchemaFilter.cs into the doc — "
          + "that copy is the one the tests compile and run.");
    }
}
