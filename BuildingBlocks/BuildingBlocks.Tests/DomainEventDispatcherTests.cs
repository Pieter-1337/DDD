using BuildingBlocks.Application;
using BuildingBlocks.Application.DomainEvents;
using BuildingBlocks.Domain.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;

namespace BuildingBlocks.Tests;

/// <summary>
/// Tests for the in-scope domain-event dispatcher and its registration through AddBoundedContext.
/// </summary>
[TestClass]
public class DomainEventDispatcherTests
{
    private ServiceProvider _provider = null!;

    [TestInitialize]
    public void Setup()
    {
        var services = new ServiceCollection();
        services.AddScoped<DispatchLog>();
        services.AddBoundedContext(typeof(DomainEventDispatcherTests).Assembly);
        _provider = services.BuildServiceProvider(validateScopes: true);
    }

    [TestCleanup]
    public void Cleanup() => _provider.Dispose();

    [TestMethod]
    public async Task DispatchAsync_Should_InvokeEveryHandlerOfTheRuntimeType_InTheCallersScope()
    {
        using var scope = _provider.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IDomainEventDispatcher>();
        IDomainEvent domainEvent = new DispatchedEvent("a");

        await dispatcher.DispatchAsync(domainEvent);

        scope.ServiceProvider.GetRequiredService<DispatchLog>().Entries
            .ShouldBe(["first:a", "second:a"], ignoreOrder: true);
    }

    [TestMethod]
    public async Task DispatchAsync_Should_DoNothing_WhenNoHandlerIsRegistered()
    {
        using var scope = _provider.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IDomainEventDispatcher>();

        await dispatcher.DispatchAsync(new UnhandledEvent());

        scope.ServiceProvider.GetRequiredService<DispatchLog>().Entries.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task DispatchAsync_Should_PropagateAHandlerFailure()
    {
        using var scope = _provider.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IDomainEventDispatcher>();

        await Should.ThrowAsync<InvalidOperationException>(async () => await dispatcher.DispatchAsync(new FailingEvent()));
    }

    [TestMethod]
    public void AddBoundedContext_Should_NotRegisterHandlersTwice_WhenCalledTwice()
    {
        var services = new ServiceCollection();
        services.AddBoundedContext(typeof(DomainEventDispatcherTests).Assembly);
        services.AddBoundedContext(typeof(DomainEventDispatcherTests).Assembly);

        services.Count(d => d.ServiceType == typeof(IDomainEventHandler<DispatchedEvent>)).ShouldBe(2);
        services.Count(d => d.ServiceType == typeof(IDomainEventDispatcher)).ShouldBe(1);
    }

    internal sealed class DispatchLog
    {
        public List<string> Entries { get; } = [];
    }

    internal sealed record DispatchedEvent(string Name) : IDomainEvent
    {
        public DateTime OccurredOn { get; } = DateTime.UtcNow;
    }

    internal sealed record UnhandledEvent : IDomainEvent
    {
        public DateTime OccurredOn { get; } = DateTime.UtcNow;
    }

    internal sealed record FailingEvent : IDomainEvent
    {
        public DateTime OccurredOn { get; } = DateTime.UtcNow;
    }

    internal sealed class FirstDispatchedEventHandler(DispatchLog log) : IDomainEventHandler<DispatchedEvent>
    {
        public Task Handle(DispatchedEvent domainEvent, CancellationToken cancellationToken)
        {
            log.Entries.Add($"first:{domainEvent.Name}");
            return Task.CompletedTask;
        }
    }

    internal sealed class SecondDispatchedEventHandler(DispatchLog log) : IDomainEventHandler<DispatchedEvent>
    {
        public Task Handle(DispatchedEvent domainEvent, CancellationToken cancellationToken)
        {
            log.Entries.Add($"second:{domainEvent.Name}");
            return Task.CompletedTask;
        }
    }

    internal sealed class FailingEventHandler : IDomainEventHandler<FailingEvent>
    {
        public Task Handle(FailingEvent domainEvent, CancellationToken cancellationToken)
            => throw new InvalidOperationException("handler failed");
    }
}
