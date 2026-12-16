using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// The SQL processor refuses a statement its steps are not written for, before any of them runs (#871).
/// </summary>
/// <remarks>
/// Each step decides by the root's node type which statement it looks at, and one that names none of the three passed
/// it unseen: Npgsql's own <c>DELETE</c> node did until #849. EF Core 11 sends no other root, so the test hands the
/// processor one through the provider's processor it decorates.
/// </remarks>
[TestClass]
public sealed class StatementKindRefusalTests
{
    [TestMethod]
    public void ARootNoStepIsWrittenFor_IsRefusedByName_BeforeAnyStepRuns()
    {
        using var context = new GuardContext();
        var dependencies = context.GetService<RelationalParameterBasedSqlProcessorDependencies>();
        var processor = new ValueRangesParameterBasedSqlProcessorFactory(new UnknownRootFactory(dependencies), dependencies, context.Model)
                        .Create(new RelationalParameterBasedSqlProcessorParameters(useRelationalNulls: false, ParameterTranslationMode.Parameter));

        var refusal = Assert.Throws<InvalidOperationException>(
            () => processor.Process(new UnknownStatement(), new ParametersCacheDecorator([])));

        StringAssert.Contains(refusal.Message, nameof(UnknownStatement));
        StringAssert.Contains(refusal.Message, "do not know the statement");
    }

    /// <summary>A statement node of a kind EF Core does not have.</summary>
    private sealed class UnknownStatement : Expression
    {
        public override ExpressionType NodeType => ExpressionType.Extension;

        public override Type Type => typeof(object);

        protected override Expression VisitChildren(ExpressionVisitor visitor) => this;
    }

    private sealed class UnknownRootFactory(RelationalParameterBasedSqlProcessorDependencies dependencies) : IRelationalParameterBasedSqlProcessorFactory
    {
        public RelationalParameterBasedSqlProcessor Create(RelationalParameterBasedSqlProcessorParameters parameters)
            => new PassThrough(dependencies, parameters);
    }

    private sealed class PassThrough(RelationalParameterBasedSqlProcessorDependencies dependencies, RelationalParameterBasedSqlProcessorParameters parameters)
        : RelationalParameterBasedSqlProcessor(dependencies, parameters)
    {
        public override Expression Process(Expression queryExpression, ParametersCacheDecorator parametersDecorator) => queryExpression;
    }

    private sealed class GuardContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost", npgsql => npgsql.UseValueRanges());
    }
}
