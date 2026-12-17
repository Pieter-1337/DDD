# Integration Events - Publishing and Consuming

## Overview

Integration events enable asynchronous communication between bounded contexts through the configured messaging framework (Wolverine by default, or MassTransit) over the configured broker (RabbitMQ by default, or Azure Service Bus).

This document covers:
- Defining integration events
- Publishing via domain event handlers (the recommended pattern)
- Consuming in bounded contexts
- The publish-subscribe pattern

**Key Pattern:** Command handlers are kept clean (just entity operations + save). Domain event handlers listen for domain events through `IDomainEventDispatcher` and queue integration events for cross-BC communication.

---

## Architecture

```
+-----------------------------------------------------------------------------+
|                         EVENT ARCHITECTURE                                   |
+-----------------------------------------------------------------------------+

Domain Events (Internal)                Integration Events (External)
+-----------------------------------+   +-----------------------------------+
| - Raised by entities               |   | - Published to the message broker |
| - Dispatched in-process            |   | - Cross bounded context           |
| - IDomainEventHandler<T>          |   | - Queued by domain event handlers |
| - Internal side effects            |-->| - Written to outbox in SaveChanges, sent after commit |
|   (logging, audit, etc.)           |   | - Discarded on rollback           |
| - Bridge to integration events     |   | - Durability, retry, DLQ          |
+-----------------------------------+   +-----------------------------------+

Flow:
  Entity -> Domain Event -> Domain Event Handler -> Queue Integration Event -> message broker
```

### Project Location

Integration events live in a shared location accessible by all bounded contexts:

```
Shared/
+-- IntegrationEvents/
    +-- Scheduling/
    |   +-- PatientCreatedIntegrationEvent.cs
    |   +-- AppointmentScheduledIntegrationEvent.cs
    |   +-- AppointmentCancelledIntegrationEvent.cs
    +-- Billing/
        +-- InvoiceCreatedIntegrationEvent.cs
```

---

## Integration Event Design

### Principles

1. **Self-contained** - Include all data consumers need (avoid callbacks)
2. **Immutable** - Events are facts, they don't change
3. **Past tense** - Name describes what happened: `PatientCreated`, not `CreatePatient`
4. **Versioned** - Plan for schema evolution from the start

### Anatomy of an Integration Event

```csharp
// Shared/IntegrationEvents/Scheduling/PatientCreatedIntegrationEvent.cs
namespace IntegrationEvents.Scheduling;

/// <summary>
/// Integration event published when a new patient is created.
/// This is the public contract for cross-bounded-context communication.
/// </summary>
public record PatientCreatedIntegrationEvent(
    Guid PatientId,
    string FirstName,
    string LastName,
    string Email,
    DateTime DateOfBirth
) : IntegrationEventBase;
```

`EventId` and `OccurredOn` come from `IntegrationEventBase` (`BuildingBlocks/BuildingBlocks.Application/Messaging/IntegrationEventBase.cs`); they are `init` so the consumer sees the sender's values.

### What Data to Include?

```
+---------------------------------------------------------------------+
|                    INCLUDE IN EVENT                                  |
+---------------------------------------------------------------------+
|  [x] IDs that other contexts need to correlate                      |
|  [x] Data that consumers need to do their job                       |
|  [x] Timestamps for ordering and debugging                          |
|  [x] Correlation IDs for distributed tracing                        |
+---------------------------------------------------------------------+

+---------------------------------------------------------------------+
|                    AVOID IN EVENT                                    |
+---------------------------------------------------------------------+
|  [ ] Internal implementation details                                 |
|  [ ] Sensitive data (passwords, tokens)                             |
|  [ ] Large blobs (files, images)                                    |
|  [ ] Data that changes frequently (cache it instead)                |
|  [ ] Circular references                                             |
+---------------------------------------------------------------------+
```

---

## Publishing Integration Events

### The Pattern: Domain Event Handlers Queue Integration Events

Integration events are queued by **domain event handlers**, not directly in command handlers. This keeps command handlers clean and focused on the core domain operation.

**Flow:**
1. Entity raises domain event during state change
2. Command handler saves changes (triggers domain event dispatch)
3. Domain event handler receives the event and queues integration event
4. Integration events are written to the outbox inside the transaction and reach the broker only after the commit

```
Entity.Create() -> AddDomainEvent(PatientCreatedEvent)
    |
    v
SaveChangesAsync()
    |
    +-- 1. DispatchDomainEventsAsync() -> IDomainEventDispatcher (rounds)
    |       |
    |       +-- PatientCreatedEventHandler
    |               +-- Logs event
    |               +-- _uow.QueueIntegrationEvent(PatientCreatedIntegrationEvent)
    |
    +-- 2. PublishIntegrationEventsToOutboxAsync() (inside the transaction)
    |
    +-- 3. _context.SaveChangesAsync() (DB save)
    |
    +-- 4. [commit, then outbox flush] -> message broker
            |
            +-- Billing context receives event
            +-- Notifications context receives event
```

**Why this matters:**
- Command handlers stay clean and focused
- Events are never published for rolled-back operations
- Consumers only see events for data that is actually persisted
- Provides transactional consistency between DB and message broker

### Step 1: Command Handler (Clean)

Command handlers focus only on entity operations and saving:

```csharp
// Core/Scheduling/Scheduling.Application/Patients/Commands/CreatePatientCommandHandler.cs (simplified)
internal class CreatePatientCommandHandler : IRequestHandler<CreatePatientCommand, CreatePatientCommandResponse>
{
    private readonly IUnitOfWork _uow;

    public CreatePatientCommandHandler(IUnitOfWork unitOfWork)
    {
        _uow = unitOfWork;
    }

    public async Task<CreatePatientCommandResponse> Handle(CreatePatientCommand cmd, CancellationToken cancellationToken)
    {
        var request = cmd.Patient;
        var status = PatientStatus.FromName(request.Status);

        // Raises PatientCreatedEvent inside the aggregate
        var patient = Patient.Create(request.FirstName, request.LastName, request.Email, request.DateOfBirth, request.PhoneNumber, status);
        _uow.RepositoryFor<Patient>().Add(patient);

        // Dispatches the domain event (which queues the integration event), writes the outbox, then saves
        await _uow.SaveChangesAsync(cancellationToken);

        return new CreatePatientCommandResponse { Success = true, Message = "...", PatientId = patient.Id };
    }
}
```

### Step 2: Domain Event Handler (Queues Integration Event)

Domain event handlers listen for domain events and queue integration events:

```csharp
// Core/Scheduling/Scheduling.Application/Patients/EventHandlers/PatientCreatedEventHandler.cs (simplified)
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

Domain-event handlers queue integration events. Command handlers do not. The queued event goes to the outbox inside the same `SaveChangesAsync`.

### Flow Diagram (With TransactionBehavior)

```
+-----------------------------------------------------------------------------+
|                         CREATE PATIENT FLOW                                  |
+-----------------------------------------------------------------------------+

     API Request
          |
          v
+------------------+
|   Controller     |
|   POST /patients |
+--------+---------+
         | IMediator.Send()
         v
+------------------+
| TransactionBehavior                                                         |
+--------+---------+
         |
         +-- BeginTransactionAsync()
         |
         v
+------------------+
| CreatePatient    |
| CommandHandler   |  <- Clean: just entity ops + save
+--------+---------+
         |
         v
+--------------------------------------------------+
| 1. Patient.Create()                              |
|       +-- AddDomainEvent(PatientCreatedEvent)    |
| 2. _uow.RepositoryFor<Patient>().Add(patient)    |
+---------+----------------------------------------+
         |
         v
+--------------------------------------------------+
| UnitOfWork.SaveChangesAsync()                    |
|   +-- DispatchDomainEventsAsync() [BEFORE save]  |
|   |       +-- PatientCreatedEventHandler         |
|   |               +-- Log event                  |
|   |               +-- QueueIntegrationEvent()    |
|   +-- PublishIntegrationEventsToOutboxAsync()    |
|   |       +-- one at a time, dequeued after each |
|   +-- _context.SaveChangesAsync() [in txn]       |
+---------+----------------------------------------+
         |
         v
+--------------------------------------------------+
| TransactionBehavior.CloseTransactionAsync()      |
|   +-- CommitAsync()                              |
|   +-- FlushAfterCommitAsync() (Wolverine)        |
|           +-- failure is logged, not thrown      |
|   (any exception: rollback, queue cleared)       |
+---------+----------------------------------------+
         |
         v
         +---------------------------+
         |     Message broker        |
         | PatientCreatedIntegration |
         |         Event             |
         +---------------------------+
                    |
           +--------+--------+
           v        v        v
        Billing   Notif.   Analytics
        Consumer  Consumer  Consumer
```

**Note:** If the transaction rolls back (due to any exception, including `ValidationException`), queued integration events are discarded and nothing is published to the broker. A publish that fails inside `SaveChangesAsync()` is not swallowed: the exception propagates and the command rolls back. Only a failure of the post-commit flush is logged and not rethrown. The committed messages stay in the outbox and are sent later. On Wolverine, a persistent flush failure can leave them unsent until the node restarts (see [08b](./08b-transactional-outbox-wolverine.md#atomicity-flow)).

### Automatic Logging

The `EfCoreUnitOfWork` logs every integration event as it is written to the outbox (`EfCoreUnitOfWork.cs:127`):

```
info: BuildingBlocks.Infrastructure.EfCore.EfCoreUnitOfWork[0]
      Writing integration event PatientCreatedIntegrationEvent with EventId 2046b276-be9f-4945-b3ee-315053a0e969 to outbox
```

A failed flush after commit is logged at error level and not rethrown (`FlushAfterCommitAsync` in `BuildingBlocks/BuildingBlocks.Infrastructure.EfCore/EfCoreUnitOfWork.cs`). The data is already committed, so the command still succeeds, and the messages stay in the outbox to be sent later. The log text is the code's wording; with Wolverine, a persistent failure can leave messages unsent until the node restarts:

```
err: BuildingBlocks.Infrastructure.EfCore.EfCoreUnitOfWork[0]
     Flushing committed outbox messages failed. The messages are durable in the outbox and will be sent later (Wolverine: possibly only after a restart).
```

A failed publish during `SaveChangesAsync()` is not logged here as a separate event. It rolls the command back, and the exception reaches the caller.

This provides visibility into all integration events leaving your bounded context without adding logging to each handler.

### IntegrationEventHandler Base Class (MassTransit)

On the MassTransit path, handlers inherit from `IntegrationEventHandler<TEvent>`, which provides automatic logging on the consumer side. The Wolverine path has no base class (see the Wolverine note below):

```csharp
// Simplified — the MassTransit path's base class. Current file: BuildingBlocks/BuildingBlocks.Infrastructure.MassTransit/ (IntegrationEventHandler<TEvent>)
public abstract class IntegrationEventHandler<TEvent> : IConsumer<TEvent>
    where TEvent : class, IIntegrationEvent
{
    protected readonly ILogger Logger;

    public async Task Consume(ConsumeContext<TEvent> context)
    {
        Logger.LogInformation("Handling {EventType} with EventId {EventId}", ...);

        try
        {
            await HandleAsync(context.Message, context.CancellationToken);
            Logger.LogInformation("Handled {EventType} with EventId {EventId}", ...);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error handling {EventType} with EventId {EventId}", ...);
            throw;
        }
    }

    protected abstract Task HandleAsync(TEvent message, CancellationToken cancellationToken);
}
```

**Log output:**
```
info: Scheduling.Infrastructure.Consumers.MassTransit.PatientCreatedIntegrationEventHandler[0]
      Handling PatientCreatedIntegrationEvent with EventId 2046b276-be9f-4945-b3ee-315053a0e969
info: Scheduling.Infrastructure.Consumers.MassTransit.PatientCreatedIntegrationEventHandler[0]
      Processing patient 2046b276-be9f-4945-b3ee-315053a0e969 - John Doe (john.doe@example.com)
info: Scheduling.Infrastructure.Consumers.MassTransit.PatientCreatedIntegrationEventHandler[0]
      Handled PatientCreatedIntegrationEvent with EventId 2046b276-be9f-4945-b3ee-315053a0e969
```

> **Wolverine Note:** Wolverine has no equivalent of `IntegrationEventHandler<T>` base class. Handlers are plain classes discovered by convention. If you need shared behavior (like standard logging), use a Wolverine middleware policy instead of a base class. See [Wolverine Middleware documentation](https://wolverine.netlify.app/guide/handlers/middleware.html) for details.

### Why This Pattern?

| Benefit | Description |
|---------|-------------|
| **Clean command handlers** | Just entity operations + save, no side effect logic |
| **Transactional safety** | Events reach the broker only from committed outbox data |
| **Rollback protection** | Failed transactions discard queued events automatically |
| **Single responsibility** | Domain event handlers handle side effects |
| **Easy to extend** | Add new handlers without modifying command handlers |
| **Testable** | Each handler can be tested in isolation |

---

## Consuming Integration Events

### Creating a Handler (MassTransit)

Handlers inherit from `IntegrationEventHandler<TEvent>` which provides automatic logging:

```csharp
// Billing.Infrastructure/Consumers/MassTransit/PatientCreatedIntegrationEventHandler.cs
using BuildingBlocks.Infrastructure.MassTransit;
using IntegrationEvents.Scheduling;
using Microsoft.Extensions.Logging;

namespace Billing.Infrastructure.Consumers.MassTransit;

public class PatientCreatedIntegrationEventHandler
    : IntegrationEventHandler<PatientCreatedIntegrationEvent>
{
    private readonly IMediator _mediator;

    public PatientCreatedIntegrationEventHandler(
        IMediator mediator,
        ILogger<PatientCreatedIntegrationEventHandler> logger) : base(logger)
    {
        _mediator = mediator;
    }

    protected override async Task HandleAsync(
        PatientCreatedIntegrationEvent message,
        CancellationToken cancellationToken)
    {
        // Business logic only - logging is automatic via base class
        var command = new CreateBillingProfileCommand(new CreateBillingProfileRequest
        {
            PatientId = message.PatientId,
            Email = message.Email,
            FullName = $"{message.FirstName} {message.LastName}"
        });

        await _mediator.Send(command, cancellationToken);
    }
}
```

The real file is `Core/Billing/Billing.Infrastructure/Consumers/MassTransit/PatientCreatedIntegrationEventHandler.cs`.

### Creating a Handler (Wolverine Alternative)

Wolverine handlers are plain classes with no interface or base class. The framework discovers them by convention:

```csharp
// Core/Billing/Billing.Infrastructure/Consumers/Wolverine/PatientCreatedIntegrationEventHandler.cs (current file)
namespace Billing.Infrastructure.Consumers.Wolverine;

public class PatientCreatedIntegrationEventHandler
{
    public async Task Handle(
        PatientCreatedIntegrationEvent message,
        IMediator mediator,
        ILogger<PatientCreatedIntegrationEventHandler> logger,
        CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Creating billing profile for patient {PatientId} ({FullName})",
            message.PatientId,
            $"{message.FirstName} {message.LastName}");

        var command = new CreateBillingProfileCommand(
            new CreateBillingProfileRequest
            {
                PatientId = message.PatientId,
                Email = message.Email,
                FullName = $"{message.FirstName} {message.LastName}"
            });

        await mediator.Send(command, cancellationToken);
    }
}
```

**Key differences from MassTransit:**
- No `IntegrationEventHandler<T>` base class needed
- No wrapper `HandleAsync` method - just a plain `Handle` method
- Dependencies are method-injected directly (message, mediator, logger, cancellationToken)
- Logging is inline rather than in a base class
- Wolverine discovers handlers by scanning assemblies for any public class with a public `Handle(TMessage, ...)` method

### Registering Handlers (MassTransit)

Handlers are registered in MassTransit configuration:

```csharp
// Simplified — current file: WebApplications/Billing.WebApi/Program.cs (MassTransit branch)
builder.Services.AddMassTransitEventBus<BillingDbContext>(builder.Configuration, configure =>
{
    // Auto-register all consumers from assembly
    configure.AddConsumers(typeof(Billing.Infrastructure.ServiceCollectionExtensions).Assembly);

    // Or register explicitly
    configure.AddConsumer<PatientCreatedIntegrationEventHandler>();
});
```

### Registering Handlers (Wolverine Alternative)

Wolverine discovers handlers by scanning assemblies - no explicit registration per handler:

```csharp
// Simplified — current files: WebApplications/Billing.WebApi/Program.cs and
// BuildingBlocks/BuildingBlocks.Infrastructure.Wolverine/WolverineExtensions.cs (AddWolverineEventBus)
builder.AddWolverineEventBus<BillingDbContext>(connectionString, "wolverine_billing", opts =>
{
    opts.Discovery.IncludeAssembly(typeof(Billing.Infrastructure.ServiceCollectionExtensions).Assembly);
});
```

`AddWolverineEventBus` itself picks the broker (`MessageBroker`) and calls `opts.Discovery.CustomizeHandlerDiscovery(...)`. That excludes any type with no public `Handle`/`HandleAsync` whose first parameter implements `IIntegrationEvent`.

> **Key differences:**
> - No `AddConsumer<T>()` calls needed
> - Discovery is filtered to only find handlers whose first parameter implements `IIntegrationEvent`
> - This prevents accidental handler registration for non-event types
> - Any public class with a `Handle(TEvent, ...)` method where `TEvent : IIntegrationEvent` is automatically registered

---

## Multiple Handlers

Multiple bounded contexts can handle the same event:

```csharp
// Illustrative (MassTransit path). Each class is a separate consumer.
// In Billing context
public class PatientCreatedIntegrationEventHandler_Billing
    : IntegrationEventHandler<PatientCreatedIntegrationEvent>
{
    public PatientCreatedIntegrationEventHandler_Billing(
        ILogger<PatientCreatedIntegrationEventHandler_Billing> logger) : base(logger) { }

    protected override Task HandleAsync(
        PatientCreatedIntegrationEvent message, CancellationToken ct)
    {
        // Create billing profile (logging is automatic)
        return Task.CompletedTask;
    }
}

// In Notification context
public class PatientCreatedIntegrationEventHandler_Notification
    : IntegrationEventHandler<PatientCreatedIntegrationEvent>
{
    public PatientCreatedIntegrationEventHandler_Notification(
        ILogger<PatientCreatedIntegrationEventHandler_Notification> logger) : base(logger) { }

    protected override Task HandleAsync(
        PatientCreatedIntegrationEvent message, CancellationToken ct)
    {
        // Send welcome email (logging is automatic)
        return Task.CompletedTask;
    }
}

// In Analytics context
public class PatientCreatedIntegrationEventHandler_Analytics
    : IntegrationEventHandler<PatientCreatedIntegrationEvent>
{
    public PatientCreatedIntegrationEventHandler_Analytics(
        ILogger<PatientCreatedIntegrationEventHandler_Analytics> logger) : base(logger) { }

    protected override Task HandleAsync(
        PatientCreatedIntegrationEvent message, CancellationToken ct)
    {
        // Track signup metric (logging is automatic)
        return Task.CompletedTask;
    }
}
```

Each handler gets its own queue:

```
Exchange: PatientCreatedIntegrationEvent
    |
    +-- Queue: billing-patient-created ------> Billing Handler
    |
    +-- Queue: notification-patient-created -> Notification Handler
    |
    +-- Queue: analytics-patient-created ----> Analytics Handler
```

> **Wolverine Note:** Multiple handlers for the same event type are discovered automatically. If two classes both have `Handle(PatientCreatedIntegrationEvent, ...)` methods in different assemblies (or even the same assembly with different class names), Wolverine will invoke both handlers. The pub-sub behavior is the same as MassTransit - each handler gets its own queue.

---

## Handler Definition (Advanced Configuration)

### MassTransit Configuration

For fine-grained control, use handler definitions:

```csharp
public class PatientCreatedIntegrationEventHandlerDefinition
    : ConsumerDefinition<PatientCreatedIntegrationEventHandler>
{
    public PatientCreatedIntegrationEventHandlerDefinition()
    {
        // Custom endpoint name
        EndpointName = "billing-patient-created";

        // Concurrent message limit
        ConcurrentMessageLimit = 10;
    }

    protected override void ConfigureConsumer(
        IReceiveEndpointConfigurator endpointConfigurator,
        IConsumerConfigurator<PatientCreatedIntegrationEventHandler> consumerConfigurator,
        IRegistrationContext context)
    {
        // Retry policy for this consumer
        endpointConfigurator.UseMessageRetry(r => r.Intervals(100, 500, 1000));

        // Circuit breaker
        endpointConfigurator.UseCircuitBreaker(cb =>
        {
            cb.TrackingPeriod = TimeSpan.FromMinutes(1);
            cb.TripThreshold = 15;
            cb.ActiveThreshold = 10;
            cb.ResetInterval = TimeSpan.FromMinutes(5);
        });
    }
}
```

### Wolverine Endpoint Configuration

Wolverine provides fluent configuration for endpoints:

```csharp
builder.UseWolverine(opts =>
{
    // Listen to RabbitMQ queue with durability and concurrency control
    opts.ListenToRabbitQueue("patient-created")
        .UseDurableInbox()            // Durable inbox for reliability
        .MaximumParallelMessages(5);   // Concurrency control

    // Publishing configuration
    opts.PublishMessage<PatientCreatedIntegrationEvent>()
        .ToRabbitExchange("patient-events");

    // Retry policy for all handlers (can also be handler-specific)
    opts.OnException<SqlException>()
        .RetryTimes(3);

    // Circuit breaker policy
    opts.OnException<HttpRequestException>()
        .RetryWithCooldown(50.Milliseconds(), 250.Milliseconds(), 500.Milliseconds());
});
```

**MassTransit vs Wolverine mapping:**

| MassTransit | Wolverine |
|-------------|-----------|
| `cfg.ReceiveEndpoint("queue", e => { ... })` | `opts.ListenToRabbitQueue("queue")` |
| `e.PrefetchCount = 16` | `.MaximumParallelMessages(16)` |
| `e.UseMessageRetry(r => r.Interval(3, 1000))` | `opts.OnException<T>().RetryTimes(3)` |
| `cfg.Message<T>(x => x.SetEntityName("exchange"))` | `opts.PublishMessage<T>().ToRabbitExchange("exchange")` |
| `ConcurrentMessageLimit = 10` | `.MaximumParallelMessages(10)` |
| Circuit breaker middleware | `opts.OnException<T>().RetryWithCooldown(...)` |

---

## Request-Response (Optional)

Sometimes you need a response. Use `IRequestClient`:

```csharp
// Define request and response
public record GetPatientRequest
{
    public Guid PatientId { get; init; }
}

public record GetPatientResponse
{
    public Guid PatientId { get; init; }
    public string FullName { get; init; }
    public string Email { get; init; }
}

// Handler responds
// Note: Request/response handlers use IConsumer<T> directly since they need
// ConsumeContext.RespondAsync() - IntegrationEventHandler<T> is for fire-and-forget events
public class GetPatientRequestHandler : IConsumer<GetPatientRequest>
{
    private readonly ILogger<GetPatientRequestHandler> _logger;

    public GetPatientRequestHandler(ILogger<GetPatientRequestHandler> logger)
    {
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<GetPatientRequest> context)
    {
        _logger.LogInformation(
            "Processing request for patient {PatientId}",
            context.Message.PatientId);

        var patient = await _repository.GetById(context.Message.PatientId);

        await context.RespondAsync(new GetPatientResponse
        {
            PatientId = patient.Id,
            FullName = patient.FullName,
            Email = patient.Email
        });
    }
}

// Client makes request
public class SomeService
{
    private readonly IRequestClient<GetPatientRequest> _client;

    public async Task<GetPatientResponse> GetPatient(Guid patientId)
    {
        var response = await _client.GetResponse<GetPatientResponse>(
            new GetPatientRequest { PatientId = patientId });

        return response.Message;
    }
}
```

> Note: Prefer events over request-response. Request-response creates coupling.

---

## Common Integration Events for Healthcare Domain

```csharp
// Shared/IntegrationEvents/Scheduling/

// Patient events
public record PatientCreatedIntegrationEvent : IntegrationEventBase { ... }
public record PatientSuspendedIntegrationEvent : IntegrationEventBase { ... }
public record PatientActivatedIntegrationEvent : IntegrationEventBase { ... }
public record PatientDeletedIntegrationEvent : IntegrationEventBase { ... }

// Appointment events
public record AppointmentScheduledIntegrationEvent : IntegrationEventBase
{
    public required Guid AppointmentId { get; init; }
    public required Guid PatientId { get; init; }
    public required Guid DoctorId { get; init; }
    public required DateTime ScheduledAt { get; init; }
    public required TimeSpan Duration { get; init; }
}

public record AppointmentCancelledIntegrationEvent : IntegrationEventBase
{
    public required Guid AppointmentId { get; init; }
    public required string CancellationReason { get; init; }
}

public record AppointmentCompletedIntegrationEvent : IntegrationEventBase
{
    public required Guid AppointmentId { get; init; }
    public required Guid PatientId { get; init; }
    public required DateTime CompletedAt { get; init; }
}

// Shared/IntegrationEvents/Billing/

// Billing events (from Billing context)
public record InvoiceCreatedIntegrationEvent : IntegrationEventBase
{
    public required Guid InvoiceId { get; init; }
    public required Guid PatientId { get; init; }
    public required decimal Amount { get; init; }
}

public record PaymentReceivedIntegrationEvent : IntegrationEventBase
{
    public required Guid PaymentId { get; init; }
    public required Guid InvoiceId { get; init; }
    public required decimal Amount { get; init; }
}
```

---

## Verification Checklist

- [ ] Integration events defined with `required` properties
- [ ] Events inherit from `IntegrationEventBase`
- [ ] Events located in `Shared/IntegrationEvents/{BoundedContext}/`
- [ ] Domain event handlers queue integration events via `_uow.QueueIntegrationEvent()`
- [ ] Domain event handlers implement `IDomainEventHandler<TDomainEvent>`
- [ ] Command handlers are clean (just entity ops + save)
- [ ] Handlers registered in MassTransit
- [ ] Each handler has its own queue (verified in RabbitMQ UI)
- [ ] Handler logs message receipt and processing
- [ ] Integration events visible in RabbitMQ Management UI

---

## Additional Example: Appointment Domain Event Handler

```csharp
// Core/Scheduling/Scheduling.Application/Appointments/EventHandlers/AppointmentScheduledEventHandler.cs
using BuildingBlocks.Application.DomainEvents;
using BuildingBlocks.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Scheduling.Domain.Appointments.Events;
using Shared.IntegrationEvents.Scheduling;

namespace Scheduling.Application.Appointments.EventHandlers;

public class AppointmentScheduledEventHandler : IDomainEventHandler<AppointmentScheduledEvent>
{
    private readonly ILogger<AppointmentScheduledEventHandler> _logger;
    private readonly IUnitOfWork _unitOfWork;

    public AppointmentScheduledEventHandler(
        ILogger<AppointmentScheduledEventHandler> logger,
        IUnitOfWork unitOfWork)
    {
        _logger = logger;
        _unitOfWork = unitOfWork;
    }

    public Task Handle(AppointmentScheduledEvent notification, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Appointment scheduled: {AppointmentId} for patient {PatientId}",
            notification.AppointmentId,
            notification.PatientId);

        _unitOfWork.QueueIntegrationEvent(new AppointmentScheduledIntegrationEvent
        {
            AppointmentId = notification.AppointmentId,
            PatientId = notification.PatientId,
            DoctorId = notification.DoctorId,
            ScheduledAt = notification.ScheduledAt,
            Duration = notification.Duration
        });

        return Task.CompletedTask;
    }
}
```

---

## Common Mistakes

| Mistake | Problem | Solution |
|---------|---------|----------|
| Publishing before commit | Data might not persist (txn could rollback) | The publish only writes to the outbox inside the transaction; the broker flush runs after CommitAsync |
| Huge event payloads | Slow, memory issues | Include only necessary data |
| Synchronous request-response | Defeats async benefits | Use events, cache data locally |
| No event ID | Can't ensure idempotency | Always include unique EventId (IntegrationEventBase provides this) |
| Queueing in command handler | Mixes concerns, harder to maintain | Use domain event handlers to queue integration events |
| Publishing in non-transactional flow | Events may publish before data is committed | Use Command<T> base type to ensure TransactionBehavior wraps the handler |
| Missing domain event handler | Other BCs don't get notified | Create domain event handler that queues integration event |
| Bus unavailable | A failed publish inside `SaveChangesAsync()` rolls the command back; a failed post-commit flush is logged only | Expect a command failure and retry at the caller. Committed-but-unsent messages stay in the outbox and are sent later (on Wolverine, possibly only after a node restart if the flush keeps failing) |

---

> Next: [05-idempotency-error-handling.md](./05-idempotency-error-handling.md) - Making handlers safe and resilient
