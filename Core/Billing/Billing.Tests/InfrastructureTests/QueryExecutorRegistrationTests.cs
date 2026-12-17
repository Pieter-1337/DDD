using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Infrastructure.EfCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Billing.Infrastructure;
using Shouldly;

namespace Billing.Tests.InfrastructureTests;

[TestClass]
public class QueryExecutorRegistrationTests
{
    [TestMethod]
    public void AddBillingInfrastructure_Should_RegisterQueryExecutor()
    {
        var services = new ServiceCollection();
        services.AddBillingInfrastructure("Server=(localdb)\\mssqllocaldb;Database=Unused");

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IQueryExecutor>().ShouldBeOfType<EfCoreQueryExecutor>();
    }
}
