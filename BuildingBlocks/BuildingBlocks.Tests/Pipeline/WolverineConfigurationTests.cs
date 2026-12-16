using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Infrastructure.Wolverine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;
using Wolverine;
using Wolverine.Runtime;

namespace BuildingBlocks.Tests.Pipeline;

/// <summary>
/// Configuration facts of UseBuildingBlocksPipeline that have no observable behaviour in a fast test:
/// which chains carry retry rules, and which types the broker-routing predicate (IsIntegrationEvent) accepts.
/// The predicate is checked in isolation; broker routing itself needs a real broker.
/// </summary>
[TestClass]
public class WolverineConfigurationTests
{
    [TestMethod]
    public async Task OnlyIntegrationEventChains_Should_HaveFailureRules()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddLogging();
        builder.UseWolverine(options =>
        {
            options.Durability.Mode = DurabilityMode.MediatorOnly;
            options.ApplicationAssembly = typeof(WolverineConfigurationTests).Assembly;
            options.UseBuildingBlocksPipeline(typeof(WolverineConfigurationTests).Assembly);
        });
        using var host = builder.Build();
        await host.StartAsync();

        var chains = ((WolverineRuntime)host.Services.GetRequiredService<IWolverineRuntime>()).Handlers.Chains;

        var integrationEventChains = chains.Where(c => c.MessageType.IsAssignableTo(typeof(IIntegrationEvent))).ToList();
        integrationEventChains.ShouldNotBeEmpty();
        integrationEventChains.ShouldAllBe(c => c.Failures.Any());

        var inProcessChains = chains.Where(c => !c.MessageType.IsAssignableTo(typeof(IIntegrationEvent))).ToList();
        inProcessChains.ShouldContain(c => c.MessageType == typeof(CreateThing));
        inProcessChains.ShouldContain(c => c.MessageType == typeof(ThingExists));
        inProcessChains.ShouldAllBe(c => !c.Failures.Any());

        await host.StopAsync();
    }

    [TestMethod]
    public void IsIntegrationEvent_Should_MatchOnlyIntegrationEvents()
    {
        WolverineExtensions.IsIntegrationEvent(typeof(ThingImported)).ShouldBeTrue();
        WolverineExtensions.IsIntegrationEvent(typeof(TestIntegrationEvent)).ShouldBeTrue();

        WolverineExtensions.IsIntegrationEvent(typeof(CreateThing)).ShouldBeFalse();
        WolverineExtensions.IsIntegrationEvent(typeof(ThingExists)).ShouldBeFalse();
        WolverineExtensions.IsIntegrationEvent(typeof(TestDomainEvent)).ShouldBeFalse();
        WolverineExtensions.IsIntegrationEvent(typeof(Command<int>)).ShouldBeFalse();
    }
}
