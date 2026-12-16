using System.Collections.Concurrent;
using BuildingBlocks.Domain.Events;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Application.DomainEvents;

/// <summary>
/// Scoped dispatcher: handlers come from the same scope as the unit of work, so they share its
/// DbContext and queue integration events on it. Deliberately not routed through the message bus,
/// which runs every message in a scope of its own (ADR-0004).
/// </summary>
internal sealed class DomainEventDispatcher : IDomainEventDispatcher
{
    private static readonly ConcurrentDictionary<Type, Invoker> Invokers = new();

    private readonly IServiceProvider _serviceProvider;

    public DomainEventDispatcher(IServiceProvider serviceProvider)
        => _serviceProvider = serviceProvider;

    public Task DispatchAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        var invoker = Invokers.GetOrAdd(
            domainEvent.GetType(),
            static type => (Invoker)Activator.CreateInstance(typeof(Invoker<>).MakeGenericType(type))!);

        return invoker.InvokeAsync(_serviceProvider, domainEvent, cancellationToken);
    }

    private abstract class Invoker
    {
        public abstract Task InvokeAsync(IServiceProvider serviceProvider, IDomainEvent domainEvent, CancellationToken cancellationToken);
    }

    private sealed class Invoker<TEvent> : Invoker where TEvent : IDomainEvent
    {
        public override async Task InvokeAsync(IServiceProvider serviceProvider, IDomainEvent domainEvent, CancellationToken cancellationToken)
        {
            foreach (var handler in serviceProvider.GetServices<IDomainEventHandler<TEvent>>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                await handler.Handle((TEvent)domainEvent, cancellationToken);
            }
        }
    }
}
