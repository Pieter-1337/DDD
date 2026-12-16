---
name: 'ddd-integration-event'
description: >
  Publish a cross-bounded-context integration event and consume it in another context.
  Define the event as a record : IntegrationEventBase in Shared/IntegrationEvents/<Context>,
  bridge to it from a domain-event handler via IUnitOfWork.QueueIntegrationEvent (written to
  the Wolverine outbox in the same transaction), and write a consumer in the consuming
  context's Infrastructure/Consumers: a public class with a Handle method that Wolverine
  discovers. Use for event-driven communication between contexts over RabbitMQ or Azure
  Service Bus (chosen by MessageBroker).
paths: Core/**, Shared/**, WebApplications/**
---

# DDD Integration Event

Wires one bounded context's domain event to a reaction in another context, over the message broker, through the transactional outbox. The canonical flow is **Scheduling → Billing**: `PatientCreatedEvent` (domain) → `PatientCreatedEventHandler` queues `PatientCreatedIntegrationEvent` → outbox → Billing consumer `PatientCreatedIntegrationEventHandler` (`Core/Billing/Billing.Infrastructure/Consumers/`) dispatches `CreateBillingProfileCommand`.

Three moving parts: **(A)** the event contract in `Shared`, **(B)** the publish bridge in the producing context, **(C)** the consumer in the consuming context. Registration is one `AddWolverineMessaging` call in the WebApi, which is already there.

## How it flows (read this first)

1. A domain-event handler in the **producing** context calls `IUnitOfWork.QueueIntegrationEvent(...)`. It never publishes to the broker directly.
2. `EfCoreUnitOfWork.SaveChangesAsync` (`PublishIntegrationEventsToOutboxAsync`) hands each queued event to `IEventBus.PublishAsync`. With Wolverine that is `WolverineDbContextEventBus<TDbContext>`, which writes to Wolverine's outbox in the DbContext's transaction. On rollback the queue is discarded, so no phantom messages are sent.
3. Commands are wrapped by `TransactionMiddleware`, which commits after the handler. The commit is followed by `ICommitStrategy`, which flushes the outbox to the broker. Wolverine's durability agent recovers envelopes that were not sent.
4. The **consuming** context's consumer receives the message and dispatches a command with `IMessageBus.InvokeCommandAsync`. The consumer has no transaction of its own; the command it dispatches does.

**Broker:** each WebApi's `MessageBroker` setting selects RabbitMQ or Azure Service Bus (`BrokerSelector`). Producer and consumer must point at the same broker. Only types implementing `IIntegrationEvent` are routed to it.

## Part A — Define the contract (Shared)

`Shared/IntegrationEvents/<ProducingContext>/<Event>IntegrationEvent.cs`:

```csharp
using BuildingBlocks.Application.Messaging;

namespace IntegrationEvents.<ProducingContext>;

/// <summary>
/// Public cross-bounded-context contract. Other contexts consume this.
/// </summary>
public record <Aggregate>CreatedIntegrationEvent(
    Guid <Aggregate>Id,
    string FirstName,
    string LastName,
    string Email,
    DateTime DateOfBirth
) : IntegrationEventBase;
```

- `IntegrationEventBase` (`BuildingBlocks.Application.Messaging`) supplies `Guid EventId` and `DateTime OccurredOn`.
- This is a **published contract**: keep the payload flat and stable. Treat schema changes as versioning. Add fields as nullable or additive, and don't repurpose existing ones. The namespace is `IntegrationEvents.<Context>` (the `Shared/IntegrationEvents` project), shared by producer and consumer.

## Part B — Bridge from a domain-event handler (producing context)

In the producing context's domain-event handler, inject `IUnitOfWork` and queue the integration event. Mirror `PatientCreatedEventHandler` (`Core/Scheduling/Scheduling.Application/Patients/EventHandlers/`):

```csharp
using BuildingBlocks.Application.DomainEvents;
using BuildingBlocks.Application.Interfaces;
using IntegrationEvents.<ProducingContext>;
using Microsoft.Extensions.Logging;
using <ProducingContext>.Domain.<Aggregates>.Events;

namespace <ProducingContext>.Application.<Aggregates>.EventHandlers;

internal class <Aggregate>CreatedEventHandler : IDomainEventHandler<<Aggregate>CreatedEvent>
{
    private readonly ILogger<<Aggregate>CreatedEventHandler> _logger;
    private readonly IUnitOfWork _unitOfWork;

    public <Aggregate>CreatedEventHandler(ILogger<<Aggregate>CreatedEventHandler> logger, IUnitOfWork unitOfWork)
    {
        _logger = logger;
        _unitOfWork = unitOfWork;
    }

    public Task Handle(<Aggregate>CreatedEvent domainEvent, CancellationToken cancellationToken)
    {
        _unitOfWork.QueueIntegrationEvent(new <Aggregate>CreatedIntegrationEvent(
            domainEvent.<Aggregate>Id,
            domainEvent.FirstName,
            domainEvent.LastName,
            domainEvent.Email,
            domainEvent.DateOfBirth));

        return Task.CompletedTask;
    }
}
```

If the producing aggregate or domain event doesn't exist yet, run **ddd-domain-event** first.

The producing WebApi wires the outbox and the bus with `builder.AddWolverineMessaging<TDbContext>(connectionString, "wolverine_<context>", [...assemblies])`. Scheduling's is in `WebApplications/Scheduling.WebApi/Program.cs`. It registers `IEventBus` and the SQL Server outbox.

**Required in the DbContext.** Any context that publishes or consumes integration events must map Wolverine's envelope tables in `OnModelCreating`:

```csharp
modelBuilder.MapWolverineEnvelopeStorage("wolverine_<context>");
```

Scheduling (`SchedulingDbContext.cs`) and Billing (`BillingDbContext.cs`) already do. Without the mapping, the envelope row is not saved by the aggregate's `SaveChanges`, so the outbox is not transactional.

**Durable by default.** `AddWolverineMessaging` sets `UseDurableOutboxOnAllSendingEndpoints()` and `UseDurableInboxOnAllListeners()` (`WolverineExtensions.cs`) for every endpoint and listener. Do not add per-endpoint overrides; the outbox and inbox are global. The inbox de-duplicates redeliveries by message id only, so the consumer still needs its own idempotency check (below).

## Part C — Consume it (consuming context)

Write the consumer under `Core/<ConsumingContext>/<ConsumingContext>.Infrastructure/Consumers/<Event>Handler.cs`. It's a plain public class with a `Handle` method. Wolverine injects the parameters, and the `IMessageBus` extension comes from `BuildingBlocks.Infrastructure.Wolverine`. The live Billing consumer has this shape:

```csharp
using BuildingBlocks.Infrastructure.Wolverine;
using IntegrationEvents.<ProducingContext>;
using Microsoft.Extensions.Logging;
using Wolverine;
using <ConsumingContext>.Application.<Aggregates>.Commands;

namespace <ConsumingContext>.Infrastructure.Consumers;

public class <Aggregate>CreatedIntegrationEventHandler
{
    public async Task Handle(
        <Aggregate>CreatedIntegrationEvent message,
        IMessageBus bus,
        ILogger<<Aggregate>CreatedIntegrationEventHandler> logger,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Reacting to {Aggregate} {Id}", nameof(<Aggregate>), message.<Aggregate>Id);

        var command = new Create<Thing>Command(new Create<Thing>Request { /* map from message */ });
        await bus.InvokeCommandAsync(command, cancellationToken);
    }
}
```

**Idempotency is your responsibility.** Delivery is at-least-once, so the same event may arrive twice. The live Billing command handles this itself: `CreateBillingProfileCommandHandler` returns the existing profile when one exists for the patient, and its validator has no "already exists" rule on purpose (see the comment in `CreateBillingProfileCommand.cs`; ADR-0004 decision 7). Do the same in new consumers:

- Check the natural key in the handler and return the existing row as a success. Do not reject it with a validation error: that sends the redelivery to the error queue.
- Back the check with a unique index on the natural key. Two deliveries can race past the check; `BillingProfiles.PatientId` has `IsUnique()` (`BillingProfileConfiguration.cs:21`), so the second insert fails and the retry finds the existing row.

**Failure handling** (`BuildingBlocks/BuildingBlocks.Infrastructure.Wolverine/IntegrationEventErrorPolicy.cs`) applies to integration-event consumers only:
- `ValidationException` and `ArgumentException` go straight to the error queue.
- Anything else is retried with cooldowns of 1 s, 5 s, 15 s and 30 s.
- Commands and queries are never retried.

## Part D — Registration

Nothing per event goes in `Program.cs`. Wolverine finds the consumer's `Handle` method in the assemblies passed to `AddWolverineMessaging`. `Billing.WebApi/Program.cs` passes `Billing.Infrastructure`, so a new consumer there is found automatically. Routing is conventional and limited to `IIntegrationEvent` types, so the broker gets one destination per event type without any per-event setup in the WebApi.

```csharp
builder.AddWolverineMessaging<BillingDbContext>(connectionString, BillingDbContext.WolverineSchema,
[
    typeof(Billing.Application.ServiceCollectionExtensions).Assembly,
    typeof(Billing.Infrastructure.ServiceCollectionExtensions).Assembly
]);
```

## Step-by-step
1. **Define** the contract in `Shared/IntegrationEvents/<ProducingContext>` (Part A).
2. **Bridge** from the producing domain-event handler with `QueueIntegrationEvent` (Part B; run `ddd-domain-event` first if needed).
3. **Consume**: write the Wolverine consumer in the consuming context (Part C).
4. **Register**: make sure the consumer's assembly is in the consuming WebApi's `AddWolverineMessaging` list (Part D). Usually it already is.
5. **Make it idempotent**: check the natural key before writing, so a duplicate delivery is a no-op, and add a unique index on that key (a migration via `ddd-ef-migration`).
6. **Map the envelope storage** in the DbContext if the context is new (`MapWolverineEnvelopeStorage("wolverine_<context>")`).

## Verify

```
dotnet build
```

Then run end to end under Aspire (which starts the broker): create a patient and confirm the consuming context reacts (a billing profile appears). Check that the Wolverine outbox drains and that the consumer logs the "Handling … / Handled …" pair. Test the duplicate-delivery path once with a unit test on the consumer (`Core/Billing/Billing.Tests/InfrastructureTests/ConsumerTests/PatientCreatedIntegrationEventHandlerTests.cs` is the existing example). Keep producer and consumer on the same `MessageBroker`.
