using BuildingBlocks.Domain.Events;

namespace BuildingBlocks.Application.DomainEvents;

/// <summary>
/// Handles a domain event in-process, inside the unit of work that raised it: same scope,
/// same DbContext, same transaction. Runs during <c>IUnitOfWork.SaveChangesAsync</c>, before the save.
/// </summary>
public interface IDomainEventHandler<in TEvent> where TEvent : IDomainEvent
{
    Task Handle(TEvent domainEvent, CancellationToken cancellationToken);
}
