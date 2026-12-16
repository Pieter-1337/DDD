# Event-Driven Architecture Overview

## What Is Event-Driven Architecture?

Event-Driven Architecture (EDA) is a pattern where systems communicate through **events** - notifications that something significant happened.

```
Traditional (Synchronous):
+---------+   HTTP/RPC   +---------+
| Service | -----------> | Service |   Tight coupling, blocking
|    A    | <----------- |    B    |
+---------+              +---------+

Event-Driven (Asynchronous):
+---------+              +-------------+              +---------+
| Service | --publish--> | Message Bus | --consume--> | Service |
|    A    |              | (RabbitMQ)  |              |    B    |
+---------+              +-------------+              +---------+
                               |
                               +--consume--> +---------+
                                             | Service |
                                             |    C    |
                                             +---------+
```

---

## Naming Conventions

Consistent naming makes it easy to find related classes using Ctrl+T:

| Type | Event Class | Handler Class |
|------|-------------|---------------|
| **Domain Events** | `PatientCreatedEvent` | `PatientCreatedEventHandler` |
| **Integration Events** | `PatientCreatedIntegrationEvent` | `PatientCreatedIntegrationEventHandler` |

**Pattern:** All event handlers use `{EventName}Handler` suffix.

This way, typing the event class name finds both the event and its handler.

---

## Two Types of Events

This project uses **two types of events** for different purposes:

| Type | Purpose | Transport | Scope |
|------|---------|-----------|-------|
| **Domain Events** | Internal decoupling within a bounded context | `IDomainEventDispatcher` (in-process) | Same process |
| **Integration Events** | Cross-bounded-context communication | Wolverine over the broker (RabbitMQ or Azure Service Bus) | Across services |

### The Full Event Flow (With TransactionMiddleware)

When using commands wrapped in `TransactionMiddleware` (Wolverine), the flow ensures transactional consistency:

```
TransactionMiddleware.BeforeAsync()
  |
  +-- BeginTransactionAsync()
  |
  +-- Handler runs
  |     |
  |     +-- Entity.Suspend()
  |     |       +-- AddDomainEvent(PatientSuspendedEvent)
  |     |
  |     +-- _uow.SaveChangesAsync()
  |           |
  |           +-- 1. DispatchDomainEventsAsync() -> IDomainEventDispatcher (BEFORE DB save)
  |           |       +-- AuditHandler (log the action)
  |           |       +-- NotificationHandler (send email)
  |           |       +-- Domain event handler -> QueueIntegrationEvent()
  |           |
  |           +-- 2. _context.SaveChangesAsync() (DB save, in transaction)
  |           |
  |           +-- 3. [integration events handed to the bus/outbox inside SaveChangesAsync, before the DB save]
  |
  +-- CloseTransactionAsync()
        |
        +-- CommitAsync() (transaction committed)
        |
        +-- Outbox delivery -> broker (after commit)
                +-- Billing context
                +-- Analytics context
```

**Key guarantees:**
- Domain events dispatch BEFORE DB save (handlers can modify state in same transaction)
- If a domain event handler throws, the entire transaction rolls back
- Integration events are written to the outbox inside the transaction and handed to the broker only after the commit
- On rollback, queued integration events are discarded (never published)
- A publish that fails inside the transaction rolls the command back. Only a failed post-commit flush (Wolverine) is logged, not thrown. Those messages stay durable in the outbox. A persistent flush failure can leave them unsent until the node restarts (see [08b](./08b-transactional-outbox-wolverine.md))

### Domain Events (Internal)

Domain events enable decoupling **within** a bounded context:

```csharp
// Entity raises domain event
public void Suspend()
{
    Status = PatientStatus.Suspended;
    AddDomainEvent(new PatientSuspendedEvent(Id));
}

public void Activate()
{
    Status = PatientStatus.Active;
    AddDomainEvent(new PatientActivatedEvent(Id));
}

// Handler reacts (in same process)
public class AuditPatientSuspensionHandler : IDomainEventHandler<PatientSuspendedEvent>
{
    public Task Handle(PatientSuspendedEvent evt, CancellationToken ct)
    {
        // Log audit entry
        return Task.CompletedTask;
    }
}

public class AuditPatientActivationHandler : IDomainEventHandler<PatientActivatedEvent>
{
    public Task Handle(PatientActivatedEvent evt, CancellationToken ct)
    {
        // Log audit entry
        return Task.CompletedTask;
    }
}
```

**Use for:**
- Audit logging
- Cache invalidation
- Sending notifications
- Internal workflow triggers

### Integration Events (External)

Integration events communicate **across** bounded contexts:

```csharp
// Queued in command handler or domain event handler
_uow.QueueIntegrationEvent(new PatientSuspendedIntegrationEvent
{
    PatientId = patient.Id,
    SuspendedAt = DateTime.UtcNow
});

_uow.QueueIntegrationEvent(new PatientActivatedIntegrationEvent
{
    PatientId = patient.Id,
    ActivatedAt = DateTime.UtcNow
});

// Consumed in another bounded context (MassTransit form, historical: the base class was removed with MassTransit; see the Wolverine handler below)
public class PatientSuspendedIntegrationEventHandler
    : IntegrationEventHandler<PatientSuspendedIntegrationEvent>
{
    public PatientSuspendedIntegrationEventHandler(
        ILogger<PatientSuspendedIntegrationEventHandler> logger) : base(logger) { }

    protected override Task HandleAsync(
        PatientSuspendedIntegrationEvent message,
        CancellationToken cancellationToken)
    {
        // Billing: pause invoicing (logging is automatic)
        return Task.CompletedTask;
    }
}

public class PatientActivatedIntegrationEventHandler
    : IntegrationEventHandler<PatientActivatedIntegrationEvent>
{
    public PatientActivatedIntegrationEventHandler(
        ILogger<PatientActivatedIntegrationEventHandler> logger) : base(logger) { }

    protected override Task HandleAsync(
        PatientActivatedIntegrationEvent message,
        CancellationToken cancellationToken)
    {
        // Billing: resume invoicing (logging is automatic)
        return Task.CompletedTask;
    }
}
```

**Use for:**
- Cross-context communication
- Microservice integration
- External system notifications

---

## Messages vs Events

Two types of communication through a message broker:

```
MESSAGE - "Do something" (point-to-point)
------------------------------------------

     Producer
         |
         | Send(SendWelcomeEmail)
         v
    +---------+
    |  Queue  | ------> One specific receiver
    +---------+

    - Sender knows the destination
    - Exactly ONE handler processes it
    - Examples: SendEmail, ProcessPayment


EVENT - "Something happened" (publish/subscribe)
-------------------------------------------------

     Producer
         |
         | Publish(PatientCreated)
         v
    +---------+
    |Exchange |
    +----+----+
         |
    +----+----+--------+  Only subscribers receive it
    v         v        v
  Queue1    Queue2   Queue3
    |         |        |
    v         v        v
 Billing   Notif   Analytics

    - Publisher doesn't know who's listening
    - Zero to many subscribers
    - Subscribers must opt-in (bind to exchange)
    - Examples: PatientCreated, OrderPlaced
```

| Aspect | Message | Event |
|--------|---------|-------|
| **Intent** | "Do this" | "This happened" |
| **Naming** | Imperative: `SendEmail` | Past tense: `EmailSent` |
| **Routing** | Point-to-point (one queue) | Broadcast (all subscribed queues) |
| **Receivers** | Exactly one | Zero to many |
| **Coupling** | Tighter (sender knows target) | Loose (sender doesn't care) |

**Messaging framework**: The broker (RabbitMQ or Azure Service Bus, chosen by `MessageBroker`) needs a .NET library to talk to it. **Wolverine** is the only framework (MassTransit was removed, see [ADR-0004](../adr/0004-wolverine-only-messaging-and-mediator.md)). It is also the in-process mediator. See [03-rabbitmq-wolverine-setup.md](./03-rabbitmq-wolverine-setup.md) for setup details.

### In MassTransit (historical)

```csharp
// MESSAGE - direct to one queue
var endpoint = await _bus.GetSendEndpoint(new Uri("queue:email-service"));
await endpoint.Send(new SendWelcomeEmail { ... });

// EVENT - broadcast to all subscribers
await _publishEndpoint.Publish(new PatientCreatedIntegrationEvent { ... });
```

### In Wolverine

Wolverine uses the same publish/send distinction but with a simpler API:

```csharp
// Publishing an event (fan-out to all subscribers)
await bus.PublishAsync(new PatientCreatedIntegrationEvent
{
    PatientId = patient.Id,
    FullName = patient.FullName.ToString()
});

// Sending a command (point-to-point to a specific handler)
await bus.InvokeAsync(new SendWelcomeEmail
{
    PatientId = patient.Id
});
```

`PublishAsync` = event (multiple subscribers), `InvokeAsync` = command (single handler, waits for completion). Wolverine also has `SendAsync` for fire-and-forget commands. In this repo, controllers dispatch commands and queries with `InvokeCommandAsync` / `InvokeQueryAsync` (see [06-wolverine-mediator](../phase-3-cqrs/06-wolverine-mediator.md)), and integration events are queued with `IUnitOfWork.QueueIntegrationEvent()`, not published from handler code.

---

## Why Event-Driven?

### Problems with Synchronous Communication

```csharp
// Scheduling service creates appointment
public async Task<Guid> CreateAppointment(CreateAppointmentCommand command)
{
    var appointment = Appointment.Create(...);
    await _repository.Add(appointment);

    // Direct calls to other services - tight coupling!
    await _billingService.CreateInvoice(appointment.Id);      // What if Billing is down?
    await _notificationService.SendConfirmation(appointment); // What if this times out?
    await _analyticsService.TrackAppointment(appointment);    // Do we really need to wait?

    return appointment.Id;
}
```

**Problems:**
- **Coupling** - Scheduling knows about Billing, Notifications, Analytics
- **Availability** - If any service is down, the whole operation fails
- **Latency** - Must wait for all services to respond
- **Scalability** - Can't scale services independently

### With Event-Driven

```csharp
// Scheduling service creates appointment
public async Task<Guid> CreateAppointment(CreateAppointmentCommand command)
{
    var appointment = Appointment.Create(...);
    _uow.RepositoryFor<Appointment>().Add(appointment);

    // Queue event - published after save
    _uow.QueueIntegrationEvent(new AppointmentCreatedIntegrationEvent
    {
        AppointmentId = appointment.Id,
        PatientId = appointment.PatientId,
        DoctorId = appointment.DoctorId,
        ScheduledAt = appointment.ScheduledAt
    });

    await _uow.SaveChangesAsync();
    return appointment.Id;
}
```

**Benefits:**
- **Decoupled** - Scheduling doesn't know who's listening
- **Resilient** - Other services can be temporarily down
- **Fast** - Returns immediately after publishing
- **Scalable** - Add more consumers without changing publisher

---

## Integration Events

Integration events enable cross-bounded-context communication. They:
- Live in `Shared/IntegrationEvents/`
- Are published to RabbitMQ via MassTransit
- Have durability, retry, and dead-letter queues

### Defining an Integration Event

```csharp
// Shared/IntegrationEvents/Scheduling/PatientCreatedIntegrationEvent.cs
public record PatientCreatedIntegrationEvent(
    Guid PatientId,
    string FirstName,
    string LastName,
    string Email,
    DateTime DateOfBirth
) : IntegrationEventBase;
```

### Publishing from Command Handlers

```csharp
public class CreatePatientCommandHandler
{
    private readonly IUnitOfWork _uow;

    public async Task<CreatePatientCommandResponse> Handle(CreatePatientCommand cmd, CancellationToken ct)
    {
        var request = cmd.Patient;
        var status = PatientStatus.FromName(request.Status);
        var patient = Patient.Create(request.FirstName, request.LastName, request.Email,
            request.DateOfBirth, request.PhoneNumber, status);

        _uow.RepositoryFor<Patient>().Add(patient);

        // Queue integration event (in the repo this is done by a domain-event handler)
        _uow.QueueIntegrationEvent(new PatientCreatedIntegrationEvent(
            patient.Id,
            request.FirstName,
            request.LastName,
            request.Email,
            request.DateOfBirth));

        // SaveChangesAsync writes queued events to the outbox; they are sent after the commit
        await _uow.SaveChangesAsync(ct);

        return new CreatePatientCommandResponse
        {
            Success = true,
            Message = "Patient successfully created",
            PatientId = patient.Id
        };
    }
}
```

### Consuming Integration Events

#### MassTransit Consumer (historical)

Handlers inherit from `IntegrationEventHandler<T>` which provides automatic logging (start, complete, error):

```csharp
// Scheduling.Infrastructure/Consumers/PatientCreatedIntegrationEventHandler.cs
public class PatientCreatedIntegrationEventHandler
    : IntegrationEventHandler<PatientCreatedIntegrationEvent>
{
    public PatientCreatedIntegrationEventHandler(
        ILogger<PatientCreatedIntegrationEventHandler> logger) : base(logger) { }

    protected override Task HandleAsync(
        PatientCreatedIntegrationEvent message,
        CancellationToken cancellationToken)
    {
        // Business logic only - start/end/error logging is automatic
        // React to the event: send email, create billing profile, etc.

        return Task.CompletedTask;
    }
}
```

#### Wolverine Handler

```csharp
// No interface, no base class — just a plain class with a Handle method
public class PatientCreatedHandler
{
    public async Task Handle(
        PatientCreatedIntegrationEvent message,
        IMessageBus bus,
        ILogger<PatientCreatedHandler> logger,
        CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Received PatientCreatedIntegrationEvent for {PatientId}",
            message.PatientId);

        await bus.InvokeCommandAsync(
            new CreateBillingProfileCommand(new CreateBillingProfileRequest
            {
                PatientId = message.PatientId,
                Email = message.Email,
                FullName = $"{message.FirstName} {message.LastName}"
            }),
            cancellationToken);
    }
}
```

Wolverine discovers handlers by convention — any public class with a `Handle(TMessage, ...)` method is automatically registered.

> **Framework**: Wolverine is the only framework. Handlers are plain classes with convention-based discovery and method injection. MassTransit handlers (`IConsumer<T>`) are historical (see [ADR-0004](../adr/0004-wolverine-only-messaging-and-mediator.md)).

---

## The Publishing Flow

```
+-----------------------------------------------------------------------------+
|                           SCHEDULING CONTEXT                                  |
|                                                                             |
|  +----------------------------------------------------------------------+   |
|  |   CreatePatientCommandHandler                                        |   |
|  |                                                                      |   |
|  |   1. var patient = Patient.Create(...);                              |   |
|  |                                                                      |   |
|  |   2. _uow.RepositoryFor<Patient>().Add(patient);                     |   |
|  |                                                                      |   |
|  |   3. _uow.QueueIntegrationEvent(                                     |   |
|  |         new PatientCreatedIntegrationEvent(...));                    |   |
|  |                                                                      |   |
|  |   4. await _uow.SaveChangesAsync();                                  |   |
|  |      // Publishes queued events to RabbitMQ after save               |   |
|  +----------------------------------------------------------------------+   |
|                                                                             |
+-----------------------------------------------------------------------------+
                                      |
                                      | Wolverine outbox (via IEventBus)
                                      v
                          +-----------------------+
                          |      RabbitMQ         |
                          |                       |
                          | PatientCreated        |
                          | IntegrationEvent      |
                          +-----------+-----------+
                                      |
                    +-----------------+-----------------+
                    |                 |                 |
                    v                 v                 v
+------------------------------+  +------------------------------+  +-----------------+
|      BILLING CONTEXT         |  |    NOTIFICATION CONTEXT      |  |   ANALYTICS     |
|                              |  |                              |  |                 |
|  Create billing profile      |  |  Send welcome email          |  |  Track signup   |
|  for new patient             |  |                              |  |                 |
+------------------------------+  +------------------------------+  +-----------------+
```

---

## Intra-Domain Messaging: Async Processing Within a Context

While integration events typically cross bounded context boundaries, you can also use messaging for **asynchronous processing within a single context**. The examples in that section use MassTransit `IConsumer<T>` and are historical. With Wolverine, only types that implement `IIntegrationEvent` are routed to the broker (see [ADR-0004](../adr/0004-wolverine-only-messaging-and-mediator.md)), so an internal message needs that interface to get a queue at all.

### The Problem: Not Everything Should Be Synchronous

```csharp
// Synchronous command - blocks until all 100,000 records are processed
public async Task Handle(MigratePatientRecordsCommand cmd, CancellationToken ct)
{
    foreach (var patientId in cmd.PatientIds) // 100,000 iterations
    {
        var patient = await _repository.GetById(patientId);
        patient.Migrate();
        await _repository.Update(patient);
    }
    // Caller is blocked for minutes/hours
}
```

### The Solution: Queue Work, Process Asynchronously

```csharp
// Step 1: Command queues work
public async Task Handle(InitiatePatientMigrationCommand cmd, CancellationToken ct)
{
    foreach (var patientId in cmd.PatientIds)
    {
        await _publishEndpoint.Publish(new MigratePatientMessage
        {
            PatientId = patientId
        }, ct);
    }
    // Returns immediately
}

// Step 2: Handler processes each patient independently
// Note: Internal messages use IConsumer<T> directly since IntegrationEventHandler<T>
// is specifically for integration events that implement IIntegrationEvent
public class MigratePatientMessageHandler : IConsumer<MigratePatientMessage>
{
    private readonly ILogger<MigratePatientMessageHandler> _logger;

    public MigratePatientMessageHandler(ILogger<MigratePatientMessageHandler> logger)
    {
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<MigratePatientMessage> context)
    {
        _logger.LogInformation(
            "Migrating patient {PatientId}",
            context.Message.PatientId);

        var patient = await _repository.GetById(context.Message.PatientId);
        patient.Migrate();
        await _unitOfWork.SaveChanges();
        // Each patient processed independently, with retry on failure
    }
}
```

**Benefits:**
- Non-blocking for caller
- Parallel processing
- Individual retry on failure
- Scalable (add more consumers)

---

## Message Delivery Guarantees

| Guarantee | Description | Use Case |
|-----------|-------------|----------|
| **At-most-once** | Message may be lost, never duplicated | Metrics, logs |
| **At-least-once** | Message never lost, may be duplicated | Most business events |
| **Exactly-once** | Message never lost, never duplicated | Financial transactions (hard) |

**RabbitMQ with the Wolverine outbox provides at-least-once** delivery by default. This means:
- Messages are persisted and acknowledged
- If consumer fails, message is redelivered
- **Your handlers must be idempotent** (safe to run multiple times)

---

## Error Handling Strategy

```
Message Published
       |
       v
+-----------------+
|    Consumer     |
|   Attempts      |
|   Processing    |
+--------+--------+
         |
    +----+----+
    | Success |----> Message acknowledged, removed from queue
    +----+----+
         |
    +----+----+
    | Failure |----> Retry with cooldowns (1s, 5s, 15s, 30s); ValidationException and ArgumentException go straight to the error queue
    +----+----+
         |
         v
+-----------------+
|  Retry Limit    |
|   Exceeded      |
+--------+--------+
         |
         v
+-----------------+
|   Dead Letter   |
|     Queue       |----> Manual inspection, reprocessing
+-----------------+
```

---

## What You'll Build in This Phase

1. **RabbitMQ + Wolverine Setup** - Infrastructure for messaging
2. **Integration Events** - Define events that cross boundaries
3. **Handlers** - Handle events from other contexts
4. **Idempotent Handlers** - Safe message processing
5. **Error Handling** - Retries and dead letter queues
6. **Saga Pattern** - Coordinate multi-step processes (optional/advanced; the saga page is historical, built on MassTransit state machines)
7. **Event Versioning** - Schema evolution strategies

---

## Docs in This Phase

1. **01-event-driven-overview.md** - This file
2. **02-rabbitmq-masstransit-setup.md** - Docker + MassTransit configuration (historical, see ADR-0004)
3. **03-rabbitmq-wolverine-setup.md** - RabbitMQ + Wolverine setup (current)
4. **04-integration-events.md** - Publishing and consuming events
5. **05-idempotency-error-handling.md** - DLQ, retries, idempotent handlers
6. **06-sagas-orchestration.md** - Saga pattern for distributed workflows
7. **07-event-versioning.md** - Schema evolution and backwards compatibility
8. **08-transactional-outbox.md** - Transactional Outbox Pattern (MassTransit EF Core Outbox, historical; Wolverine outbox, current)
9. **09-broker-framework-matrix.md** - Wolverine × broker matrix (current), with the historical two-framework matrix

---

> Next: [02-rabbitmq-masstransit-setup.md](./02-rabbitmq-masstransit-setup.md) - Setting up the message infrastructure
