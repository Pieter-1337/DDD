using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Infrastructure.EfCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Scheduling.Infrastructure;
using Shouldly;

namespace Scheduling.Tests.ApplicationTests;

[TestClass]
public class QueryExecutorRegistrationTests
{
    [TestMethod]
    public void AddSchedulingInfrastructure_Should_RegisterQueryExecutor()
    {
        var services = new ServiceCollection();
        services.AddSchedulingInfrastructure("Server=(localdb)\\mssqllocaldb;Database=Unused");

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IQueryExecutor>().ShouldBeOfType<EfCoreQueryExecutor>();
    }
}
