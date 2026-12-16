using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Infrastructure;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Storage;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

// ReSharper disable once CheckNamespace — conventional namespace for service collection extensions.
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// CodoMetis.ValueRanges extension method for <see cref="IServiceCollection"/>.
/// </summary>
public static class NpgsqlValueRangesServiceCollectionExtensions
{
    /// <summary>
    /// Adds the services required for CodoMetis.ValueRanges support to an external service
    /// provider used as the EF Core internal service provider. Most applications do not call
    /// this directly — use
    /// <see cref="Microsoft.EntityFrameworkCore.NpgsqlValueRangesDbContextOptionsBuilderExtensions.UseValueRanges"/>
    /// instead.
    /// </summary>
    /// <param name="serviceCollection">The service collection to add services to.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddEntityFrameworkNpgsqlValueRanges(this IServiceCollection serviceCollection)
    {
        ArgumentNullException.ThrowIfNull(serviceCollection);

        new EntityFrameworkNpgsqlServicesBuilder(serviceCollection)
           .TryAdd<IRelationalTypeMappingSourcePlugin, ValueRangesTypeMappingSourcePlugin>()
           .TryAdd<IRelationalTypeMappingSourcePlugin, ValueSetsTypeMappingSourcePlugin>()
           .TryAdd<IMethodCallTranslatorPlugin, ValueRangesMethodCallTranslatorPlugin>()
           .TryAdd<IMethodCallTranslatorPlugin, ValueSetsMethodCallTranslatorPlugin>()
           .TryAdd<IMemberTranslatorPlugin, ValueRangesMemberTranslatorPlugin>()
           .TryAdd<IMemberTranslatorPlugin, ValueSetsMemberTranslatorPlugin>()
           .TryAdd<IAggregateMethodCallTranslatorPlugin, ValueRangesAggregateMethodCallTranslatorPlugin>()
           .TryAdd<IInterceptor, ValueRangesQueryExpressionInterceptor>()
           .TryAdd<IInterceptor, ValueRangesSaveChangesInterceptor>()
           .TryAdd<IEvaluatableExpressionFilterPlugin, ArraySpanConversionFilterPlugin>()
           .TryAdd<IConventionSetPlugin, ValueRangesConventionSetPlugin>();

        // No plugin seam exists after translation, so the final-SQL check decorates the provider's
        // parameter-based processor rather than replacing it. It also computes the Total* members of a length as memory
        // does where another translator wrote them (SpanLength.Check): Npgsql's NodaTime plugin, registered first by
        // UseNodaTime(), takes Duration's ahead of this package's member translator and rounds twice (#967, #1008).
        ValueRangesParameterBasedSqlProcessorFactory.Decorate(serviceCollection);

        // A part of a bound or an element is this package's before it is another translator's (#940, #1011).
        StoredInfinityPartTranslator.Register(serviceCollection);
        ValueRangesQueryTranslationPreprocessorFactory.Decorate(serviceCollection);

        return serviceCollection;
    }
}
