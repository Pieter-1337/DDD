using BuildingBlocks.Domain.Events;

namespace BuildingBlocks.Application.DomainEvents;

/// <summary>
/// Dispatches a domain event to every <see cref="IDomainEventHandler{TEvent}"/> registered for its
/// runtime type, resolved from the caller's own service scope.
/// </summary>
public interface IDomainEventDispatcher
{
    Task DispatchAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default);
}
