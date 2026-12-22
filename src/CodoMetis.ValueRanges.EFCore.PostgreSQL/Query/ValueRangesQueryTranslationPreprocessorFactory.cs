using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.DependencyInjection;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Wraps the provider's <see cref="IQueryTranslationPreprocessorFactory"/> to tell <see cref="TemporalOrigin"/> what a
/// query holds at the moment EF Core starts to translate it (#1011). It changes nothing in the query.
/// </summary>
/// <remarks>
/// EF Core preprocesses a query after every interceptor has run and right before it translates it, so a query an
/// application's interceptor compiled in between, on the same thread, has been and gone. Told by
/// <see cref="ValueRangesQueryExpressionInterceptor"/> alone, the outer query was translated as the inner one, and EF Core
/// cached that SQL. The interceptor still tells, for a context whose factory another package replaced.
/// </remarks>
internal sealed class ValueRangesQueryTranslationPreprocessorFactory(
    IQueryTranslationPreprocessorFactory     inner,
    QueryTranslationPreprocessorDependencies dependencies
) : IQueryTranslationPreprocessorFactory
{
    /// <inheritdoc />
    public QueryTranslationPreprocessor Create(QueryCompilationContext queryCompilationContext)
        => new Preprocessor(inner.Create(queryCompilationContext), dependencies, queryCompilationContext);

    /// <summary>
    /// Replaces the registered <see cref="IQueryTranslationPreprocessorFactory"/> with this decorator around it.
    /// Idempotent; called after <see cref="ValueRangesParameterBasedSqlProcessorFactory.Decorate"/>, which registers the
    /// Npgsql provider's services when they are not there yet.
    /// </summary>
    internal static void Decorate(IServiceCollection services)
    {
        var existing = services.Last(d => d.ServiceType == typeof(IQueryTranslationPreprocessorFactory));
        if (existing.ImplementationFactory?.Target is Decoration) return;

        services.Remove(existing);
        services.Add(new ServiceDescriptor(typeof(IQueryTranslationPreprocessorFactory), new Decoration(existing).Create, existing.Lifetime));
    }

    /// <summary>Builds the decorator around whatever the replaced descriptor would have produced.</summary>
    private sealed class Decoration(ServiceDescriptor inner)
    {
        public object Create(IServiceProvider provider)
            => new ValueRangesQueryTranslationPreprocessorFactory(
                (IQueryTranslationPreprocessorFactory)(
                    inner.ImplementationInstance
                 ?? inner.ImplementationFactory?.Invoke(provider)
                 ?? ActivatorUtilities.CreateInstance(provider, inner.ImplementationType!)),
                provider.GetRequiredService<QueryTranslationPreprocessorDependencies>());
    }

    private sealed class Preprocessor(
        QueryTranslationPreprocessor             inner,
        QueryTranslationPreprocessorDependencies dependencies,
        QueryCompilationContext                  queryCompilationContext
    ) : QueryTranslationPreprocessor(dependencies, queryCompilationContext)
    {
        public override Expression Process(Expression query)
        {
            // A part of a bound whose SQL cannot give memory's answer stays in memory, as in 10.7.0 (#1081).
            var processed = DatePartInMemory.Mark(LocalClockValue.Mark(inner.Process(query)), QueryCompilationContext.Model);
            // The query filters are in it by now.
            TemporalOrigin.Compiling(processed, model: null);
            return processed;
        }

        public override Expression NormalizeQueryableMethod(Expression expression) => inner.NormalizeQueryableMethod(expression);
    }
}
