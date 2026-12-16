# Domain Event Dispatching

> **Historical material.** This page was written when the repo used MediatR. MediatR was removed in issue #37 because version 13+ is commercially licensed and 12.x is frozen; Wolverine is now the in-process mediator. The concepts here still apply, but the code does not match the repo any more. For the current model see [Wolverine as the Mediator](../phase-3-cqrs/06-wolverine-mediator.md) and [ADR-0004](../adr/0004-wolverine-only-messaging-and-mediator.md).

## Overview

This document explains how domain events are dispatched via MediatR during `SaveChangesAsync()`, and how the unit of work hands integration events to the bus. Domain events enable internal decoupling within a bounded context and serve as the bridge to integration events.

**Pattern:** Command handlers are kept clean (just entity operations + save). Domain event handlers listen for domain events via MediatR and queue integration events for cross-bounded context communication.

---

## Architecture

### With TransactionBehavior (Commands)

When a command is wrapped in a transaction by `TransactionBehavior`, integration events are handed to the bus inside the transaction. They reach the broker only from committed data (see the outbox flush in [Step 1](#step-1-efcoreunitofwork-with-domain-event-dispatching)).

```
TransactionBehavior.Handle()
  |
  +-- BeginTransactionAsync()                    (depth 0 -> 1 starts the DB transaction)
  |
  +-- Handler runs
  |     |
  |     +-- Entity.DoSomething()
  |     |       +-- AddDomainEvent(SomethingHappenedEvent)
  |     |
  |     +-- _uow.QueueIntegrationEvent(SomethingHappenedIntegrationEvent)
  |     |
  |     +-- _uow.SaveChangesAsync()
  |           |
  |           +-- 1. DispatchDomainEventsAsync() via MediatR (BEFORE DB save, in rounds)
  |           |       +-- Handler 1 (audit logging)
  |           |       +-- Handler 2 (send notification)
  |           |       +-- Handler 3 (raises more domain events -> picked up in the next round)
  |           |
  |           +-- (integration events queued by handlers are not drained here; step 2 hands them to the bus after all rounds)
  |           |
  |           +-- 2. PublishIntegrationEventsToOutboxAsync()
  |           |       +-- IEventBus.PublishAsync() per queued event, dequeued after each
  |           |
  |           +-- 3. _context.SaveChangesAsync() (DB save, in transaction)
  |
  +-- CloseTransactionAsync()
        |
        +-- Exception of any type (including ValidationException)?
        |     -> RollbackAndDiscardAsync()
        |          +-- clear queued integration events and the change tracker
        |          +-- rollback (a failing rollback is logged; the original exception is rethrown)
        |
        +-- No exception, outermost (depth 0) -> CommitAsync()
              +-- FlushAfterCommitAsync() (Wolverine commit strategy; a failure is logged, not thrown)
```

### Without Transaction (Queries, Non-Command Flows)

When there is no active transaction, the `SaveChangesAsync()` call is its own commit:

```
SaveChangesAsync() (no transaction)
    |
    +-- 1. DispatchDomainEventsAsync() via MediatR (rounds)
    |
    +-- 2. PublishIntegrationEventsToOutboxAsync() (one at a time)
    |
    +-- 3. _context.SaveChangesAsync() (DB save = commit)
    |
    +-- 4. FlushAfterCommitAsync() if a flush is pending (Wolverine only)
```

### Key Design Decisions

| Decision | Rationale |
|----------|-----------|
| Domain events dispatch BEFORE DB save | Handlers can modify state that the same `SaveChangesAsync()` persists |
| Domain events are drained in rounds (max 100) | Handlers may raise more domain events. The cap stops a handler cycle; hitting it throws `InvalidOperationException` |
| An event is removed only after its handler succeeds | A throwing handler leaves the event on the entity. Without a command transaction, a retry in the same scope still sees it. Under a command transaction, rollback clears the change tracker, so the event is gone |
| Integration events go to the bus before the DB save, one at a time | A failed publish stops the loop and leaves the rest queued. The exception then rolls the command back |
| Any exception rolls back | The caller is told the command failed, so nothing may commit. This includes `ValidationException` |
| Rollback clears the queue and the change tracker | Nothing from the failed unit of work can be published or saved later in the same scope |
| Commit comes before the broker flush | Data is committed first. A flush failure is logged, not thrown, because commands are not idempotent. The persisted messages stay in the outbox and are sent later. On Wolverine, a persistent flush failure can leave them unsent until the node restarts |
| Automatic logging on outbox write | Every integration event is logged with EventType and EventId when written to the outbox |
| No transaction = the save is the commit | The flush still runs after that save if a flush is pending, including one left over from an earlier failed save |

---

## Implementation

### Step 1: EfCoreUnitOfWork with Domain Event Dispatching

The UnitOfWork collects domain events from entities, dispatches them via MediatR, hands integration events to the bus, and owns the transaction and the post-commit flush.

Location: `BuildingBlocks/BuildingBlocks.Infrastructure.EfCore/EfCoreUnitOfWork.cs`

> **Note (updated for #35):** Earlier revisions of this page showed integration events published after `CommitAsync()`, publish failures caught and logged, and `ValidationException` committing. None of that holds now. The listing below is abridged from the current source; the constructor and the bodies of the integration-event loop and transaction methods are left out.

```csharp
public class EfCoreUnitOfWork<TContext> : IUnitOfWork where TContext : DbContext
{
    private readonly List<IIntegrationEvent> _queuedIntegrationEvents = [];
    private IDbContextTransaction? _transaction;
    private int _transactionDepth;
    private bool _flushPending;                       // persisted outbox envelopes not yet handed to the transport
    private bool _rollbackOnly;                       // set when a nested command failed
    private const int MaxDomainEventRounds = 100;

    // ctor(TContext, IEventBus?, ICommitStrategy?, IMediator?, ILogger?) - see source

    public void QueueIntegrationEvent(IIntegrationEvent integrationEvent)
        => _queuedIntegrationEvents.Add(integrationEvent);

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await DispatchDomainEventsAsync(cancellationToken);
        if (await PublishIntegrationEventsToOutboxAsync(cancellationToken))
        {
            _flushPending = true;   // outlives a failed EF save: envelopes stay tracked, events are already dequeued
        }

        var result = await _context.SaveChangesAsync(cancellationToken);

        if (_flushPending && _transactionDepth == 0)
        {
            await FlushAfterCommitAsync();
        }

        return result;
    }

    private async Task DispatchDomainEventsAsync(CancellationToken cancellationToken)
    {
        if (_mediator is null) return;

        for (var round = 0; round < MaxDomainEventRounds; round++)
        {
            var entitiesWithEvents = _context.ChangeTracker
                .Entries<IHasDomainEvents>()
                .Where(e => e.Entity.DomainEvents.Count > 0)
                .Select(e => e.Entity)
                .ToList();

            if (entitiesWithEvents.Count == 0) return;

            foreach (var entity in entitiesWithEvents)
            {
                foreach (var domainEvent in entity.DomainEvents.ToList())
                {
                    await _mediator.Publish(domainEvent, cancellationToken);
                    entity.RemoveDomainEvent(domainEvent);   // only after a successful publish
                }
            }
        }

        throw new InvalidOperationException(
            $"Domain events were still being raised after {MaxDomainEventRounds} dispatch rounds; ...");
    }

    // PublishIntegrationEventsToOutboxAsync: while the queue is non-empty, call
    // IEventBus.PublishAsync<T>(queue[0]) via reflection, then RemoveAt(0).

    // BeginTransactionAsync / CloseTransactionAsync: see "Nested Transaction Support" below.
}
```

Key points:
- Domain events dispatch BEFORE the database save, in rounds. Each round publishes everything pending, and the loop ends when no entity has events left. The cap is `MaxDomainEventRounds` (`EfCoreUnitOfWork.cs:26`).
- A domain event is removed from its entity only after its handler returns. A failing handler leaves that event, and the ones after it, on the entity.
- Integration events go to `IEventBus.PublishAsync` one at a time, inside `SaveChangesAsync()`, before the database save. An event leaves the queue only after its publish returns. Nothing is sent to RabbitMQ from this call. With Wolverine the message is buffered in the outbox. With MassTransit the call is `IPublishEndpoint.Publish`, which is what the bus outbox intercepts (see [08a](../phase-5-event-driven/08a-transactional-outbox-masstransit.md)).
- Any exception from the unit of work rolls back, including `ValidationException`.
- Rollback clears the queue and the change tracker first. If the rollback itself throws, the failure is logged and the original exception is kept.
- Commit comes first. The Wolverine flush runs after the commit. If it fails, the error is logged with `LogError` and not thrown.

---

## Nested Transaction Support

When a command handler calls another command via MediatR, both go through `TransactionBehavior`. `EfCoreUnitOfWork` keeps a depth counter. The database transaction starts at depth 0 -> 1, and is committed or rolled back only when the depth returns to 0.

### How Nesting Works

```csharp
// In EfCoreUnitOfWork (abridged)
public async Task BeginTransactionAsync(CancellationToken cancellationToken = default)
{
    if (_transactionDepth > 0)
    {
        _transactionDepth++;
        return;
    }

    // Depth is raised only after the transaction really started
    _transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
    _transactionDepth = 1;
    _rollbackOnly = false;
}

public async Task CloseTransactionAsync(Exception? exception = null, CancellationToken cancellationToken = default)
{
    if (_transactionDepth <= 0 || _transaction is null)
    {
        _transactionDepth = 0;
        return;
    }

    if (exception is not null)
    {
        _rollbackOnly = true;                         // a nested failure dooms the shared transaction
    }

    _transactionDepth--;
    if (_transactionDepth > 0) return;

    // Outermost close: roll back if _rollbackOnly (throws InvalidOperationException when this
    // close had no exception of its own); otherwise CommitAsync(), then FlushAfterCommitAsync().
}
```

**Why a depth counter, and why rollback-only?**

The depth counter tracks how many levels are open. Only the outermost close commits or rolls back. A nested failure sets `_rollbackOnly`, so the outer close rolls back even if the caller caught the nested exception and carried on. If the outer close has no exception of its own, it throws `InvalidOperationException` rather than committing silently: the caller has to learn that the work was discarded. The fix is to let the nested exception propagate.

### Key Behaviors

| Scenario | Behavior |
|----------|----------|
| First command calls `BeginTransactionAsync()` | Starts transaction, depth = 1 |
| Nested command calls `BeginTransactionAsync()` | Reuses the transaction, depth++ |
| Nested command closes without an exception | depth--, nothing else |
| Nested command closes with an exception | depth--, marks rollback-only; the outer close rolls back |
| Outer close, no exception, not rollback-only | Commit, then Wolverine flush (a failure is logged) |
| Outer close with an exception | Rollback; queue and change tracker cleared |
| Outer close, rollback-only, no exception | Rollback; throws `InvalidOperationException` |
| Integration events | Handed to the bus in every `SaveChangesAsync()`, at any depth, before the DB save |

For detailed examples and usage guidance, see [Pipeline Behaviors - Nested Transaction Handling](../phase-3-cqrs/05-pipeline-behaviors.md#nested-transaction-handling).

---

## Domain Event Handlers

Domain event handlers implement MediatR's `INotificationHandler<T>`. They are responsible for:
1. Internal side effects (logging, auditing, cache invalidation)
2. Queueing integration events for cross-bounded context communication

### Example: PatientCreatedEventHandler

```csharp
// Scheduling.Application/Patients/EventHandlers/PatientCreatedEventHandler.cs
using BuildingBlocks.Application.Interfaces;
using MediatR;
using Microsoft.Extensions.Logging;
using Scheduling.Domain.Patients.Events;
using Shared.IntegrationEvents.Scheduling;

namespace Scheduling.Application.Patients.EventHandlers;

public class PatientCreatedEventHandler : INotificationHandler<PatientCreatedEvent>
{
    private readonly ILogger<PatientCreatedEventHandler> _logger;
    private readonly IUnitOfWork _unitOfWork;

    public PatientCreatedEventHandler(
        ILogger<PatientCreatedEventHandler> logger,
        IUnitOfWork unitOfWork)
    {
        _logger = logger;
        _unitOfWork = unitOfWork;
    }

    public Task Handle(PatientCreatedEvent notification, CancellationToken cancellationToken)
    {
        // 1. Internal side effect: logging
        _logger.LogInformation("Patient created: {PatientId}", notification.PatientId);

        // 2. Queue integration event for cross-BC communication
        _unitOfWork.QueueIntegrationEvent(new PatientCreatedIntegrationEvent
        {
            PatientId = notification.PatientId,
            Email = notification.Email,
            FullName = $"{notification.FirstName} {notification.LastName}",
            DateOfBirth = notification.DateOfBirth
        });

        return Task.CompletedTask;
    }
}
```

### Example: PatientSuspendedEventHandler

```csharp
// Scheduling.Application/Patients/EventHandlers/PatientSuspendedEventHandler.cs
using BuildingBlocks.Application.Interfaces;
using MediatR;
using Microsoft.Extensions.Logging;
using Scheduling.Domain.Patients.Events;
using Shared.IntegrationEvents.Scheduling;

namespace Scheduling.Application.Patients.EventHandlers;

public class PatientSuspendedEventHandler : INotificationHandler<PatientSuspendedEvent>
{
    private readonly ILogger<PatientSuspendedEventHandler> _logger;
    private readonly IUnitOfWork _unitOfWork;

    public PatientSuspendedEventHandler(
        ILogger<PatientSuspendedEventHandler> logger,
        IUnitOfWork unitOfWork)
    {
        _logger = logger;
        _unitOfWork = unitOfWork;
    }

    public Task Handle(PatientSuspendedEvent notification, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Handling PatientSuspendedEvent for patient {PatientId}",
            notification.PatientId);

        // Internal side effect: audit log, cache invalidation, etc.

        // Queue integration event for cross-BC communication
        _unitOfWork.QueueIntegrationEvent(new PatientSuspendedIntegrationEvent
        {
            PatientId = notification.PatientId,
            SuspendedAt = notification.OccurredAt
        });

        return Task.CompletedTask;
    }
}
```

### Example: PatientActivatedEventHandler

```csharp
// Scheduling.Application/Patients/EventHandlers/PatientActivatedEventHandler.cs
using BuildingBlocks.Application.Interfaces;
using MediatR;
using Microsoft.Extensions.Logging;
using Scheduling.Domain.Patients.Events;
using Shared.IntegrationEvents.Scheduling;

namespace Scheduling.Application.Patients.EventHandlers;

public class PatientActivatedEventHandler : INotificationHandler<PatientActivatedEvent>
{
    private readonly ILogger<PatientActivatedEventHandler> _logger;
    private readonly IUnitOfWork _unitOfWork;

    public PatientActivatedEventHandler(
        ILogger<PatientActivatedEventHandler> logger,
        IUnitOfWork unitOfWork)
    {
        _logger = logger;
        _unitOfWork = unitOfWork;
    }

    public Task Handle(PatientActivatedEvent notification, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Handling PatientActivatedEvent for patient {PatientId}",
            notification.PatientId);

        // Internal side effect: audit log, cache invalidation, etc.

        // Queue integration event for cross-BC communication
        _unitOfWork.QueueIntegrationEvent(new PatientActivatedIntegrationEvent
        {
            PatientId = notification.PatientId,
            ActivatedAt = notification.OccurredAt
        });

        return Task.CompletedTask;
    }
}
```

### Example: PatientDeletedEventHandler

```csharp
// Scheduling.Application/Patients/EventHandlers/PatientDeletedEventHandler.cs
using BuildingBlocks.Application.Interfaces;
using MediatR;
using Microsoft.Extensions.Logging;
using Scheduling.Domain.Patients.Events;
using Shared.IntegrationEvents.Scheduling;

namespace Scheduling.Application.Patients.EventHandlers;

public class PatientDeletedEventHandler : INotificationHandler<PatientDeletedEvent>
{
    private readonly ILogger<PatientDeletedEventHandler> _logger;
    private readonly IUnitOfWork _unitOfWork;

    public PatientDeletedEventHandler(
        ILogger<PatientDeletedEventHandler> logger,
        IUnitOfWork unitOfWork)
    {
        _logger = logger;
        _unitOfWork = unitOfWork;
    }

    public Task Handle(PatientDeletedEvent notification, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Handling PatientDeletedEvent for patient {PatientId}",
            notification.PatientId);

        // Queue integration event for cross-BC communication
        _unitOfWork.QueueIntegrationEvent(new PatientDeletedIntegrationEvent(notification.PatientId));

        return Task.CompletedTask;
    }
}
```

**Key principle:** Domain event handlers bridge the gap between internal domain events and external integration events. This keeps command handlers clean and focused on the core domain operation.

---

## Current Pattern: Domain Event Handlers Queue Integration Events

This project uses domain event handlers to queue integration events. This keeps command handlers clean and separates concerns appropriately.

### The Pattern

```csharp
// 1. Entity raises domain event during state change
public static Patient Create(string firstName, string lastName, string email, DateTime dateOfBirth)
{
    var patient = new Patient { /* ... */ };
    patient.AddDomainEvent(new PatientCreatedEvent(
        patient.Id, email, firstName, lastName, dateOfBirth));
    return patient;
}

// 2. Command handler is clean - just entity operations + save
public async Task<Guid> Handle(CreatePatientCommand cmd, CancellationToken ct)
{
    var patient = Patient.Create(
        cmd.FirstName, cmd.LastName, cmd.Email, cmd.DateOfBirth);

    _uow.RepositoryFor<Patient>().Add(patient);
    await _uow.SaveChangesAsync(ct);  // Triggers domain event dispatch
    return patient.Id;
}

// 3. Domain event handler queues integration event
public class PatientCreatedEventHandler : INotificationHandler<PatientCreatedEvent>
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
        _logger.LogInformation("Patient created: {PatientId}", notification.PatientId);

        _unitOfWork.QueueIntegrationEvent(new PatientCreatedIntegrationEvent
        {
            PatientId = notification.PatientId,
            Email = notification.Email,
            FullName = $"{notification.FirstName} {notification.LastName}",
            DateOfBirth = notification.DateOfBirth
        });

        return Task.CompletedTask;
    }
}
```

### Benefits

| Benefit | Description |
|---------|-------------|
| Clean command handlers | Just entity operations + save, no side effect logic |
| Single responsibility | Each handler has one job |
| Easy to extend | Add new handlers without modifying existing code |
| Testable | Each handler can be tested in isolation |
| Clear separation | Domain events vs integration events have distinct purposes |

---

## Complete Flow Diagram

### Domain Event Handler Pattern (Current Approach)

```
Entity.Create() -> AddDomainEvent(PatientCreatedEvent)
    |
    v
SaveChangesAsync()
    |
    +-- 1. DispatchDomainEventsAsync() -> MediatR (rounds, until no events remain)
    |       |
    |       +-- PatientCreatedEventHandler
    |               +-- Logs event
    |               +-- _uow.QueueIntegrationEvent(PatientCreatedIntegrationEvent)
    |
    +-- 2. PublishIntegrationEventsToOutboxAsync() (one at a time, dequeued after each)
    |
    +-- 3. _context.SaveChangesAsync() (DB save)
    |
    +-- 4. [commit, then outbox flush] -> RabbitMQ
            |
            +-- Billing context receives event
            +-- Notifications context receives event
```

### Full Request Flow (With TransactionBehavior)

```
POST /patients
    |
    v
TransactionBehavior
    |
    +-- BeginTransactionAsync()
    |
    +-- CreatePatientCommandHandler
    |       |
    |       +-- Patient.Create(...)
    |       |       +-- AddDomainEvent(PatientCreatedEvent)
    |       |
    |       +-- _uow.RepositoryFor<Patient>().Add(patient)
    |       |
    |       +-- _uow.SaveChangesAsync()
    |               |
    |               +-- DispatchDomainEventsAsync() [BEFORE DB save, in rounds]
    |               |       +-- PatientCreatedEventHandler
    |               |               +-- Log (internal side effect)
    |               |               +-- QueueIntegrationEvent() (queued)
    |               |
    |               +-- PublishIntegrationEventsToOutboxAsync() [inside the transaction]
    |               |
    |               +-- _context.SaveChangesAsync() [DB save in transaction]
    |
    +-- CloseTransactionAsync()
            |
            +-- CommitAsync()
            |
            +-- FlushAfterCommitAsync() [Wolverine: outbox -> RabbitMQ]
                    +-- Billing, Notifications
```

**Key timing:**
1. Domain events dispatch BEFORE the database save (handlers can modify state).
2. Integration events are handed to the bus inside the transaction. The broker sees them only after the commit, through the outbox flush.

### Rollback Scenario

```
POST /patients/{id}/suspend
    |
    v
TransactionBehavior
    |
    +-- BeginTransactionAsync()
    |
    +-- SuspendPatientCommandHandler
    |       |
    |       +-- patient.Suspend()
    |       +-- _uow.QueueIntegrationEvent(...)
    |       +-- _uow.SaveChangesAsync() --> EXCEPTION!
    |
    +-- CloseTransactionAsync(exception)
            |
            +-- RollbackAsync()
            |
            +-- queue and ChangeTracker cleared [events DISCARDED]
            |
            +-- [nothing published to RabbitMQ]
```

---

## Testing Considerations

### Testing Domain Event Handlers

```csharp
[TestMethod]
public async Task Handle_ShouldQueueIntegrationEvent()
{
    // Arrange
    var mockUow = new Mock<IUnitOfWork>();
    var handler = new PatientSuspendedEventHandler(_logger, mockUow.Object);

    var domainEvent = new PatientSuspendedEvent(Guid.NewGuid());

    // Act
    await handler.Handle(domainEvent, CancellationToken.None);

    // Assert
    mockUow.Verify(
        x => x.QueueIntegrationEvent(It.IsAny<PatientSuspendedIntegrationEvent>()),
        Times.Once);
}

[TestMethod]
public async Task PatientActivatedEventHandler_ShouldQueueIntegrationEvent()
{
    // Arrange
    var mockUow = new Mock<IUnitOfWork>();
    var handler = new PatientActivatedEventHandler(_logger, mockUow.Object);

    var domainEvent = new PatientActivatedEvent(Guid.NewGuid());

    // Act
    await handler.Handle(domainEvent, CancellationToken.None);

    // Assert
    mockUow.Verify(
        x => x.QueueIntegrationEvent(It.IsAny<PatientActivatedIntegrationEvent>()),
        Times.Once);
}

[TestMethod]
public async Task PatientDeletedEventHandler_ShouldQueueIntegrationEvent()
{
    // Arrange
    var mockUow = new Mock<IUnitOfWork>();
    var handler = new PatientDeletedEventHandler(_logger, mockUow.Object);

    var domainEvent = new PatientDeletedEvent(Guid.NewGuid());

    // Act
    await handler.Handle(domainEvent, CancellationToken.None);

    // Assert
    mockUow.Verify(
        x => x.QueueIntegrationEvent(It.IsAny<PatientDeletedIntegrationEvent>()),
        Times.Once);
}
```

### Testing Integration Event Publishing

```csharp
[TestMethod]
public async Task SaveChangesAsync_ShouldPublishQueuedEvents()
{
    // Arrange
    var mockEventBus = new Mock<IEventBus>();
    var uow = new EfCoreUnitOfWork<TestContext>(_context, mockEventBus.Object, mediator: _mediator);

    var integrationEvent = new PatientSuspendedIntegrationEvent { PatientId = Guid.NewGuid() };
    uow.QueueIntegrationEvent(integrationEvent);

    // Act
    await uow.SaveChangesAsync();

    // Assert
    mockEventBus.Verify(
        x => x.PublishAsync(integrationEvent, It.IsAny<CancellationToken>()),
        Times.Once);
}
```

---

## Folder Structure

```
BuildingBlocks/
+-- BuildingBlocks.Domain/
|   +-- IDomainEvent.cs              <- Marker interface
|   +-- IHasDomainEvents.cs          <- Interface for entities with events
|   +-- DomainEventBase.cs           <- Base record
|
+-- BuildingBlocks.Application/
|   +-- Interfaces/
|   |   +-- IUnitOfWork.cs           <- Includes QueueIntegrationEvent()
|   +-- Messaging/
|       +-- IEventBus.cs             <- Integration event publisher
|       +-- IIntegrationEvent.cs     <- Integration event marker
|
+-- BuildingBlocks.Infrastructure.EfCore/
    +-- EfCoreUnitOfWork.cs          <- Dispatches domain & integration events

Core/Scheduling/
+-- Scheduling.Domain/
|   +-- Patients/
|       +-- Patient.cs               <- Implements IHasDomainEvents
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

Shared/
+-- IntegrationEvents/
    +-- Scheduling/
        +-- PatientCreatedIntegrationEvent.cs
        +-- PatientSuspendedIntegrationEvent.cs
        +-- PatientActivatedIntegrationEvent.cs
        +-- PatientDeletedIntegrationEvent.cs
```

---

## Verification Checklist

- [ ] `EfCoreUnitOfWork` collects domain events from entities
- [ ] Domain events removed from entities only after their handler succeeds
- [ ] Domain events dispatched via MediatR before the save, until none remain
- [ ] Integration events handed to `IEventBus` during `SaveChangesAsync()`, after domain events
- [ ] Domain event handlers can queue integration events
- [ ] A failing handler or a `ValidationException` rolls the command back

---

## Phase 2 Complete!

You now have:
- EF Core DbContext with proper configuration
- Generic Repository and UnitOfWork
- Database migrations
- **Domain event dispatching via MediatR**
- **Integration event publishing via MassTransit**

**Next: Phase 3 - CQRS Pattern**

We'll implement:
- Commands and Command Handlers
- Queries and Query Handlers
- MediatR pipeline behaviors
- Validation with FluentValidation
