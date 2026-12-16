namespace BuildingBlocks.Domain.Events;

public interface IHasDomainEvents
{
    IReadOnlyList<IDomainEvent> DomainEvents { get; }
    void ClearDomainEvents();
    void RemoveDomainEvent(IDomainEvent domainEvent);
}
