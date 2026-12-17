# Domain Events

## What Are Domain Events?

Domain events are notifications that something significant happened in the domain. They capture **facts** about state changes within your bounded context.

```
Domain Event = "Something happened that domain experts care about"
```

**Examples:**
- `PatientCreatedEvent` - A new patient was registered
- `PatientSuspendedEvent` - A patient's status changed to suspended
- `PatientActivatedEvent` - A patient's status changed to active
- `PatientDeletedEvent` - A patient was soft-deleted
- `AppointmentScheduledEvent` - An appointment was booked
- `AppointmentCancelledEvent` - An appointment was cancelled

---

## Why Domain Events?

### The Problem: Tightly Coupled Side Effects

Without domain events, behavior methods become polluted with side effects:

```csharp
// Bad: Entity knows too much
public class Patient
{
    public void Suspend(
        IEmailService emailService,       // Dependency on infrastructure
        IAuditLogger auditLogger,         // Another dependency
        IBillingService billingService)   // Yet another
    {
        Status = PatientStatus.Suspended;

        // Side effects mixed with domain logic
        emailService.SendSuspensionNotice(this);
        auditLogger.Log($"Patient {Id} suspended");
        billingService.PauseInvoicing(Id);
    }
}
```

**Problems:**
- Entity depends on infrastructure services
- Hard to test (must mock everything)
- Adding new reactions requires changing the entity
- Violates Single Responsibility Principle

### The Solution: Domain Events for Decoupling

With domain events, the entity just records what happened:

```csharp
// Good: Entity raises event, handlers react
public class Patient : Entity, IHasDomainEvents
{
    private readonly List<IDomainEvent> _domainEvents = [];
    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    public void Suspend(string reason)
    {
        if (Status == PatientStatus.Suspended)
            return;

        Status = PatientStatus.Suspended;

        // Just record what happened
        AddDomainEvent(new PatientSuspendedEvent(Id, reason));
    }

    protected void AddDomainEvent(IDomainEvent domainEvent)
    {
        _domainEvents.Add(domainEvent);
    }

    public void ClearDomainEvents() => _domainEvents.Clear();
}
```

Handlers react to the event independently:

```csharp
// Each handler does one thing
public class SendSuspensionNoticeHandler : IDomainEventHandler<PatientSuspendedEvent>
{
    public Task Handle(PatientSuspendedEvent evt, CancellationToken ct)
    {
        // Send email notification
    }
}

public class AuditPatientSuspensionHandler : IDomainEventHandler<PatientSuspendedEvent>
{
    public Task Handle(PatientSuspendedEvent evt, CancellationToken ct)
    {
        // Log audit entry
    }
}

public class PauseBillingHandler : IDomainEventHandler<PatientSuspendedEvent>
{
    public Task Handle(PatientSuspendedEvent evt, CancellationToken ct)
    {
        // Pause invoicing
    }
}

public class SendActivationNoticeHandler : IDomainEventHandler<PatientActivatedEvent>
{
    public Task Handle(PatientActivatedEvent evt, CancellationToken ct)
    {
        // Send email notification
    }
}

public class AuditPatientActivationHandler : IDomainEventHandler<PatientActivatedEvent>
{
    public Task Handle(PatientActivatedEvent evt, CancellationToken ct)
    {
        // Log audit entry
    }
}

public class ResumeBillingHandler : IDomainEventHandler<PatientActivatedEvent>
{
    public Task Handle(PatientActivatedEvent evt, CancellationToken ct)
    {
        // Resume invoicing
    }
}
```

**Benefits:**
- Entity stays focused on domain logic
- Easy to add new reactions (just add a handler)
- Each handler is independently testable
- Follows Open/Closed Principle

---

## Domain Events Infrastructure

### IDomainEvent Interface

```csharp
// BuildingBlocks/BuildingBlocks.Domain/Events/IDomainEvent.cs
namespace BuildingBlocks.Domain.Events;

/// <summary>
/// Marker interface for domain events.
/// Domain events are dispatched in-process by IDomainEventDispatcher (BuildingBlocks.Application).
/// </summary>
public interface IDomainEvent
{
    /// <summary>
    /// When the event occurred
    /// </summary>
    DateTime OccurredOn { get; }
}
```

### IHasDomainEvents Interface

```csharp
// BuildingBlocks/BuildingBlocks.Domain/Events/IHasDomainEvents.cs
namespace BuildingBlocks.Domain.Events;

/// <summary>
/// Indicates an entity can raise domain events.
/// </summary>
public interface IHasDomainEvents
{
    IReadOnlyList<IDomainEvent> DomainEvents { get; }
    void ClearDomainEvents();
    void RemoveDomainEvent(IDomainEvent domainEvent);
}
```

### No Base Event Class

There is no `DomainEventBase`. Each event is a record that implements `IDomainEvent` and sets `OccurredOn` itself:

```csharp
public record PatientActivatedEvent(Guid PatientId) : IDomainEvent
{
    public DateTime OccurredOn { get; } = DateTime.UtcNow;
}
```

---

## Implementing Domain Events in Entities

### Step 1: Entity Raises Events

```csharp
// Core/Scheduling/Scheduling.Domain/Patients/Patient.cs (abridged)
using BuildingBlocks.Domain;

namespace Scheduling.Domain.Patients;

// The event list, AddDomainEvent, ClearDomainEvents and RemoveDomainEvent live in the Entity base class
public class Patient : Entity
{
    public string FirstName { get; private set; }
    public string LastName { get; private set; }
    public string Email { get; private set; }
    public PatientStatus Status { get; private set; }

    private Patient() { }

    public static Patient Create(
        string firstName,
        string lastName,
        string email,
        DateTime dateOfBirth,
        string? phoneNumber = null,
        PatientStatus? status = null)
    {
        var patient = new Patient
        {
            Id = Guid.NewGuid(),
            FirstName = firstName.Trim(),
            LastName = lastName.Trim(),
            Email = email.Trim().ToLowerInvariant(),
            DateOfBirth = dateOfBirth,
            Status = status ?? PatientStatus.Active
        };

        // Raise domain event
        patient.AddDomainEvent(new PatientCreatedEvent(
            patient.Id, patient.FirstName, patient.LastName, patient.Email, patient.DateOfBirth));

        return patient;
    }

    public void Suspend(string reason = "")
    {
        if (Status == PatientStatus.Suspended)
            return;

        Status = PatientStatus.Suspended;

        // Raise domain event
        AddDomainEvent(new PatientSuspendedEvent(Id, reason));
    }

    public void Activate()
    {
        if (Status == PatientStatus.Active)
            return;

        Status = PatientStatus.Active;

        // Raise domain event
        AddDomainEvent(new PatientActivatedEvent(Id));
    }

    public void Delete()
    {
        if (Status == PatientStatus.Deleted)
            return;

        Status = PatientStatus.Deleted;

        // Raise domain event
        AddDomainEvent(new PatientDeletedEvent(Id));
    }
}
```

### Step 2: Define Domain Events

```csharp
// Core/Scheduling/Scheduling.Domain/Patients/Events/PatientCreatedEvent.cs
using BuildingBlocks.Domain.Events;

namespace Scheduling.Domain.Patients.Events;

public record PatientCreatedEvent(
    Guid PatientId,
    string FirstName,
    string LastName,
    string Email,
    DateTime DateOfBirth) : IDomainEvent
{
    public DateTime OccurredOn { get; } = DateTime.UtcNow;
}
```

```csharp
// Core/Scheduling/Scheduling.Domain/Patients/Events/PatientSuspendedEvent.cs
using BuildingBlocks.Domain.Events;

namespace Scheduling.Domain.Patients.Events;

public record PatientSuspendedEvent(
    Guid PatientId,
    string Reason) : IDomainEvent
{
    public DateTime OccurredOn { get; } = DateTime.UtcNow;
}
```

`PatientActivatedEvent` and `PatientDeletedEvent` follow the same shape with only `Guid PatientId` as their parameter.

### Step 3: Handle Domain Events

Domain event handlers implement `IDomainEventHandler<T>` (`BuildingBlocks.Application/DomainEvents`). They run in the unit of work that raised the event. Handlers are responsible for:
- Internal side effects (logging, auditing, cache invalidation)
- Queueing integration events for cross-bounded context communication

```csharp
// Core/Scheduling/Scheduling.Application/Patients/EventHandlers/PatientCreatedEventHandler.cs
using BuildingBlocks.Application.DomainEvents;
using BuildingBlocks.Application.Interfaces;
using IntegrationEvents.Scheduling;
using Microsoft.Extensions.Logging;
using Scheduling.Domain.Patients.Events;

namespace Scheduling.Application.Patients.EventHandlers;

internal class PatientCreatedEventHandler : IDomainEventHandler<PatientCreatedEvent>
{
    private readonly ILogger<PatientCreatedEventHandler> _logger;
    private readonly IUnitOfWork _unitOfWork;

    public PatientCreatedEventHandler(ILogger<PatientCreatedEventHandler> logger, IUnitOfWork unitOfWork)
    {
        _logger = logger;
        _unitOfWork = unitOfWork;
    }

    public Task Handle(PatientCreatedEvent notification, CancellationToken cancellationToken)
    {
        // Internal side effect: logging
        _logger.LogInformation("Patient created: {PatientId} - {FirstName} {LastName}",
            notification.PatientId, notification.FirstName, notification.LastName);

        // Queue integration event for cross-BC communication
        _unitOfWork.QueueIntegrationEvent(new PatientCreatedIntegrationEvent(
            notification.PatientId,
            notification.FirstName,
            notification.LastName,
            notification.Email,
            notification.DateOfBirth));

        return Task.CompletedTask;
    }
}
```

---

## Domain Events vs Integration Events

| Aspect | Domain Events | Integration Events |
|--------|---------------|-------------------|
| **Scope** | Within bounded context | Across bounded contexts |
| **Transport** | In-memory (`IDomainEventDispatcher`) | Message broker (RabbitMQ) |
| **Durability** | Not durable | Durable (persisted in queue) |
| **Timing** | Dispatched inside `SaveChangesAsync()`, before the database save | Written to the outbox inside the save; delivered to the broker after the commit |
| **Handlers** | `IDomainEventHandler<T>` | Consumers: `IConsumer<T>` (MassTransit) or a Wolverine handler |
| **Location** | `Core/<BC>/<BC>.Domain/<Aggregate>/Events/` | `Shared/IntegrationEvents/` |

### When to Use Each

```
Domain Events:
- Internal side effects within the same context
- Audit logging
- Cache invalidation
- Sending notifications
- Triggering internal workflows

Integration Events:
- Cross-context communication
- Notifying other microservices
- External system integration
- Event sourcing across boundaries
```

---

## Folder Structure

```
Core/Scheduling/
+-- Scheduling.Domain/
|   +-- Patients/
|       +-- Patient.cs              <- Entity with AddDomainEvent()
|       +-- PatientStatus.cs
|       +-- Events/
|           +-- PatientCreatedEvent.cs
|           +-- PatientSuspendedEvent.cs
|           +-- PatientActivatedEvent.cs
|           +-- PatientDeletedEvent.cs
|
+-- Scheduling.Application/
    +-- Patients/
        +-- EventHandlers/
            +-- PatientCreatedEventHandler.cs
            +-- PatientSuspendedEventHandler.cs
            +-- PatientActivatedEventHandler.cs
            +-- PatientDeletedEventHandler.cs
```

---

## The Full Picture

Domain events and integration events work together. The complete flow:

```
Entity.Create() -> AddDomainEvent(PatientCreatedEvent)
    |
    v
SaveChangesAsync()
    |
    +-- 1. DispatchDomainEventsAsync() -> IDomainEventDispatcher
    |       |
    |       +-- PatientCreatedEventHandler
    |               +-- Logs event
    |               +-- _uow.QueueIntegrationEvent(PatientCreatedIntegrationEvent)
    |
    +-- 2. Integration events handed to the bus/outbox (inside the transaction)
    |
    +-- 3. _context.SaveChangesAsync() (DB save)
    |
    +-- 4. [after commit, outbox flush] -> RabbitMQ
            |
            +-- Billing context receives event
            +-- Notifications context receives event
```

**Key points:**
- Entity raises domain event during state change
- Domain event handler performs internal side effects AND queues integration event
- Integration events reach the broker only after the transaction commits (see [Phase 2: Domain Event Dispatching](../phase-2-ef-core/04-domain-event-dispatching.md))
- This keeps command handlers clean while ensuring cross-BC communication

---

## Current Project Implementation

This project uses **domain event handlers to queue integration events**. Command handlers are kept clean, focusing only on entity operations:

```csharp
// Command handler - clean and focused
public async Task<Guid> Handle(CreatePatientCommand cmd, CancellationToken ct)
{
    var patient = Patient.Create(
        cmd.FirstName,
        cmd.LastName,
        cmd.Email,
        cmd.DateOfBirth);

    _uow.RepositoryFor<Patient>().Add(patient);
    await _uow.SaveChangesAsync(ct);  // Triggers domain event dispatch
    return patient.Id;
}
```

Domain event handlers listen in-process and queue integration events. `PatientCreatedEventHandler` is shown in Step 3 above.

**Benefits of this approach:**
- Command handlers stay simple and focused on the core operation
- Side effects are handled in dedicated, testable handlers
- Easy to add new reactions without modifying command handlers
- Clear separation between domain operations and integration concerns

---

## Verification Checklist

- [ ] `IDomainEvent` interface created (marker, no package dependency)
- [ ] `IHasDomainEvents` interface created (`BuildingBlocks.Domain.Events`)
- [ ] Each domain event implements `IDomainEvent` and sets `OccurredOn`
- [ ] `Entity` implements `IHasDomainEvents` and has `AddDomainEvent()`
- [ ] Domain events defined in `Core/<BC>/<BC>.Domain/<Aggregate>/Events/`
- [ ] Event handlers implement `IDomainEventHandler<T>`

---

> Next: [05-repository-pattern.md](./05-repository-pattern.md) - Repository pattern for persistence abstraction
