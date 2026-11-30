using CodoMetis.ValueRanges.Core;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace CodoMetis.ValueRanges.AspNetCore.Tests;

// docs/serialization.md carries the class below verbatim, from its <summary> to its closing brace;
// SwashbuckleSchemaFilterTests.DocumentedSnippet_IsThisFile fails when the two drift apart.

/// <summary>
/// Describes CodoMetis.ValueRanges types in Swashbuckle's OpenAPI document as they appear on the
/// wire. Without it a range, multirange or value set is described as an object with the type's
/// properties, which is not what the API sends. Register it with
/// <c>builder.Services.AddSwaggerGen(o => o.SchemaFilter&lt;ValueRangesSchemaFilter&gt;());</c>
/// </summary>
public sealed class ValueRangesSchemaFilter : ISchemaFilter
{
    // Mirrors what the parsers accept: surrounding whitespace, "empty" in any case, quoted bounds.
    private const string RangePattern      = @"^\s*([Ee][Mm][Pp][Tt][Yy]|[\[(][\s\S]*,[\s\S]*[\])])\s*$";
    private const string MultirangePattern = @"^\s*\{[\s\S]*\}\s*$";

    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        // The properties are only mutable on the concrete type.
        if (schema is not OpenApiSchema target) return;

        if (context.Type.IsGenericType && context.Type.GetGenericTypeDefinition() == typeof(RangeSet<,>))
        {
            var element = context.Type.GetGenericArguments()[1];
            Replace(target, JsonSchemaType.String);
            target.Pattern     = MultirangePattern;
            target.Description = $"A PostgreSQL multirange literal over {element.Name}: ranges in braces, "
                               + "e.g. {[1,5],[7,10]}, or {} for none.";
        }
        else if (FactoryElement(context.Type, typeof(IRangeFactory<,>)) is { } rangeElement)
        {
            Replace(target, JsonSchemaType.String);
            target.Pattern     = RangePattern;
            target.Description = $"A PostgreSQL range literal over {rangeElement.Name}: [ ] include a bound, "
                               + "( ) exclude it, an omitted bound is unbounded, e.g. [1,10) or [5,); "
                               + "or 'empty'.";
        }
        else if (FactoryElement(context.Type, typeof(IValueSetFactory<,>)) is { } setElement)
        {
            Replace(target, JsonSchemaType.Array);
            target.UniqueItems = true;
            target.Items       = context.SchemaGenerator.GenerateSchema(setElement, context.SchemaRepository);
            target.Description = $"A set of distinct {setElement.Name} values.";
        }
    }

    // Swashbuckle describes the type from its public properties, or a range set as a list of ranges;
    // none of that is on the wire.
    private static void Replace(OpenApiSchema schema, JsonSchemaType type)
    {
        schema.Type                        = type;
        schema.Items                       = null;
        schema.Properties                  = null;
        schema.Required                    = null;
        schema.AdditionalProperties        = null;
        schema.AdditionalPropertiesAllowed = true;
    }

    // A range variant (DateRange.Finite, …) inherits its union's IRangeFactory, so it is described too.
    private static Type? FactoryElement(Type type, Type openFactory)
        => Array.Find(type.GetInterfaces(), i => i.IsGenericType && i.GetGenericTypeDefinition() == openFactory)
               ?.GetGenericArguments()[1];
}
