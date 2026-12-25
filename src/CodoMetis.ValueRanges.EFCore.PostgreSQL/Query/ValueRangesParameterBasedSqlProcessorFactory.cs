using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.DependencyInjection;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Wraps the provider's <see cref="IRelationalParameterBasedSqlProcessorFactory"/> so that every
/// processor it creates runs <see cref="EmptyCollectionRewriter"/>, <see cref="ValueSetSqlGuard"/> and
/// <see cref="MultirangeCount"/> over its result — the guard is also what turns a translated <c>Union</c>
/// into <c>array_cat</c> and builds <c>ToRangeSet()</c> (#487), and <see cref="MultirangeCount"/> what builds
/// a range set's <c>Count</c>, so a query that bypasses this decorator fails on the server instead of
/// skipping any of them.
/// </summary>
/// <remarks>
/// <para>
/// The parameter-based processor is the last step before SQL generation, and the only one every
/// command passes through: queries, <c>ExecuteUpdate</c> and <c>ExecuteDelete</c> each build a
/// <c>RelationalCommandCache</c> that calls it. The tree it returns is final — projections applied,
/// null semantics expanded — so the guard judges exactly what will be sent.
/// </para>
/// <para>
/// EF Core offers no plugin seam at this stage, so the provider's registration is decorated rather
/// than replaced (see <see cref="Decorate"/>): the provider's own processing runs unchanged, and the
/// guard only reads its output. No EF-internal API is involved — the overridden
/// <c>Process(Expression, ParametersCacheDecorator)</c> is the public extension point.
/// </para>
/// </remarks>
internal sealed class ValueRangesParameterBasedSqlProcessorFactory(
    IRelationalParameterBasedSqlProcessorFactory   inner,
    RelationalParameterBasedSqlProcessorDependencies dependencies,
    IModel                                           model
) : IRelationalParameterBasedSqlProcessorFactory
{
    /// <inheritdoc />
    public RelationalParameterBasedSqlProcessor Create(RelationalParameterBasedSqlProcessorParameters parameters)
        => new GuardedProcessor(inner.Create(parameters), dependencies, parameters, model);

    /// <summary>
    /// Replaces the registered <see cref="IRelationalParameterBasedSqlProcessorFactory"/> with this
    /// decorator around it. Idempotent; registers the Npgsql provider services first when they are
    /// not there yet, so there is always a provider factory to wrap.
    /// </summary>
    internal static void Decorate(IServiceCollection services)
    {
        var existing = services.LastOrDefault(d => d.ServiceType == typeof(IRelationalParameterBasedSqlProcessorFactory));
        if (existing is null)
        {
            services.AddEntityFrameworkNpgsql();
            existing = services.Last(d => d.ServiceType == typeof(IRelationalParameterBasedSqlProcessorFactory));
        }

        if (existing.ImplementationFactory?.Target is Decoration) return;

        services.Remove(existing);
        services.Add(new ServiceDescriptor(
            typeof(IRelationalParameterBasedSqlProcessorFactory),
            new Decoration(existing).Create,
            existing.Lifetime));
    }

    /// <summary>Builds the decorator around whatever the replaced descriptor would have produced.</summary>
    private sealed class Decoration(ServiceDescriptor inner)
    {
        public object Create(IServiceProvider provider)
            => new ValueRangesParameterBasedSqlProcessorFactory(
                (IRelationalParameterBasedSqlProcessorFactory) (
                    inner.ImplementationInstance
                 ?? inner.ImplementationFactory?.Invoke(provider)
                 ?? ActivatorUtilities.CreateInstance(provider, inner.ImplementationType!)),
                provider.GetRequiredService<RelationalParameterBasedSqlProcessorDependencies>(),
                provider.GetRequiredService<IModel>());
    }

    private sealed class GuardedProcessor(
        RelationalParameterBasedSqlProcessor            inner,
        RelationalParameterBasedSqlProcessorDependencies dependencies,
        RelationalParameterBasedSqlProcessorParameters   parameters,
        IModel                                           model
    ) : RelationalParameterBasedSqlProcessor(dependencies, parameters)
    {
        // The provider expands a captured collection into VALUES rows here; an empty one becomes
        // EF Core's SELECT of bare NULLs under WHERE FALSE, which PostgreSQL types as text, so the
        // NULLs are given the column type every operator on them needs before the guard judges the
        // final tree (#290).
        // A range set's Count is built here too, after EF Core's alias pass, so it can't be skipped silently either (#484),
        // and so is a question asked of a value set's elements (#95).
        // An ExecuteUpdate that writes a date range PostgreSQL would store unreadable is refused here, as SaveChanges
        // refuses it (#627, #710).
        // A value an ExecuteUpdate writes into a float range, range set or set column raises where it holds a NaN or
        // an infinity (#827).
        // A column passed to a float range or set operator is decided here, where its table is known: left bare if a
        // mapped table stores it, tested if it is computed (#827). It runs first, so no later step meets the placeholder.
        // A statement that asks a float range or set computes float in real throughout, as .NET does, before that decision is made (#1016).
        // A double or float a query converts to decimal beside a decimal or float range or set has the value .NET converts it to (#1078).
        // It runs after the floats are computed in real and before the guard builds an element's array.
        // A value compared with a float length through a widening conversion is typed as the length meets it, so NaN is
        // refused there too (#734).
        // A query that multiplies or divides a TimeSpan or Duration length is refused before any SQL is written, and a Total* of
        // one that Npgsql translated because the length came through a column is computed as memory computes it (#967).
        // A bound or an element EF Core compared with a timestamptz value is converted in UTC, not in the session's zone (#1026).
        // Npgsql's processor has made a DELETE its own node, which shows a visitor neither its table nor its USING items:
        // every step gets EF Core's node back, and the provider its own after the last one (#849).
        // A root of any other kind is refused before the steps run, so none of them passes it unseen (#871).
        // EF Core renumbers table aliases and drops the table's column, or a function's mapping, from what it renumbers: each
        // gets it back before the first step, so a step that asks for a column's property is answered in every statement (#1060).
        // A range or range set an ExecuteUpdate writes into a JSON document is printed as under the defaults, whatever the
        // session's DateStyle, TimeZone or extra_float_digits says (#938). It runs after the guards, which know to_jsonb(range).
        // A placeholder none of the steps replaced is refused by name instead of failing on the server (#1018).
        public override Expression Process(Expression queryExpression, ParametersCacheDecorator parametersDecorator)
            => DeleteStatement.Close(Placeholder.Refuse(SetElementSubquery.Expand(
                MultirangeCount.Expand(
                    JsonRangeText.Rewrite(
                        ValueSetSqlGuard.Check(
                            EmptyCollectionRewriter.Rewrite(
                                FiniteFloatSql.Setters(
                                    LastDateUpdateRefusal.Check(
                                        FloatLengthWidening.Retype(
                                            FiniteFloatSql.Columns(DecimalConversion.Rewrite(FloatArithmetic.Rewrite(SpanLength.Check(TimestampAtUtc.Rewrite(TableColumns.Restore(Statement.Known(DeleteStatement.Open(inner.Process(queryExpression, parametersDecorator))), model), Dependencies.SqlExpressionFactory, Dependencies.TypeMappingSource), Dependencies.SqlExpressionFactory, Dependencies.TypeMappingSource), Dependencies.TypeMappingSource), Dependencies.TypeMappingSource), Dependencies.SqlExpressionFactory, Dependencies.TypeMappingSource),
                                            Dependencies.TypeMappingSource),
                                        parametersDecorator),
                                    Dependencies.SqlExpressionFactory,
                                    Dependencies.TypeMappingSource),
                                Dependencies.SqlExpressionFactory),
                            Dependencies.TypeMappingSource),
                        Dependencies.TypeMappingSource),
                    Dependencies.SqlExpressionFactory),
                Dependencies.SqlExpressionFactory,
                Dependencies.TypeMappingSource)));
    }
}
