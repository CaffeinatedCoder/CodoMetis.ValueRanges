using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.DependencyInjection;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Wraps the provider's <see cref="IQueryTranslationPreprocessorFactory"/> so that <see cref="StoredInfinityPartRewriter"/>
/// runs over the query EF Core is about to translate (#1011), rather than over the one that was written.
/// </summary>
/// <remarks>
/// <para>
/// EF Core's own preprocessing moves a member into a subquery (<c>rows.First().Day.Month</c>) and into the arms of a
/// condition, and adds the query filters of the model. A part wrapped before that, in
/// <see cref="ValueRangesQueryExpressionInterceptor"/>, stopped the first two, which changed the SQL of plain columns, and
/// never saw the third.
/// </para>
/// <para>
/// The provider's registration is decorated rather than replaced (see <see cref="Decorate"/>), as
/// <see cref="ValueRangesParameterBasedSqlProcessorFactory"/> does. A context whose factory another package replaced has no
/// decorator, so the interceptor runs the step itself (<see cref="RunsIn"/>): only the SQL's shape differs then.
/// </para>
/// </remarks>
internal sealed class ValueRangesQueryTranslationPreprocessorFactory(
    IQueryTranslationPreprocessorFactory     inner,
    QueryTranslationPreprocessorDependencies dependencies
) : IQueryTranslationPreprocessorFactory
{
    /// <inheritdoc />
    public QueryTranslationPreprocessor Create(QueryCompilationContext queryCompilationContext)
        => new Preprocessor(inner.Create(queryCompilationContext), dependencies, queryCompilationContext);

    /// <summary>Whether <paramref name="context"/>'s queries pass this decorator.</summary>
    internal static bool RunsIn(DbContext? context)
        => context?.GetService<IQueryTranslationPreprocessorFactory>() is ValueRangesQueryTranslationPreprocessorFactory;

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
        services.Add(new ServiceDescriptor(
            typeof(IQueryTranslationPreprocessorFactory),
            new Decoration(existing).Create,
            existing.Lifetime));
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
        public override Expression Process(Expression query) => StoredInfinityPartRewriter.Rewrite(inner.Process(query));

        public override Expression NormalizeQueryableMethod(Expression expression) => inner.NormalizeQueryableMethod(expression);
    }
}
