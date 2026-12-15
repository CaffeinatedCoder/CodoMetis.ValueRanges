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

        // The length's member translator goes ahead of every other plugin's, so the Total* members of a Duration length are
        // its own, where Npgsql's NodaTime plugin, registered first by UseNodaTime(), would round them twice (#967). It
        // answers only for the members it knows, so going first takes nothing else from another plugin.
        MoveFirst<IMemberTranslatorPlugin, ValueRangesMemberTranslatorPlugin>(serviceCollection);

        // No plugin seam exists after translation, so the final-SQL check decorates the provider's
        // parameter-based processor rather than replacing it.
        ValueRangesParameterBasedSqlProcessorFactory.Decorate(serviceCollection);

        return serviceCollection;
    }

    private static void MoveFirst<TService, TImplementation>(IServiceCollection services)
    {
        var ours  = services.LastOrDefault(d => d.ServiceType == typeof(TService) && d.ImplementationType == typeof(TImplementation));
        var first = services.FirstOrDefault(d => d.ServiceType == typeof(TService));
        if (ours is null || first is null || ReferenceEquals(ours, first)) return;

        services.Remove(ours);
        services.Insert(services.IndexOf(first), ours);
    }
}
