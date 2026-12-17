---
name: 'ddd-integration-event'
description: >
  Publish a cross-bounded-context integration event and consume it in another context.
  Define the event as a record : IntegrationEventBase in Shared/IntegrationEvents/<Context>,
  bridge to it from a domain-event handler via IUnitOfWork.QueueIntegrationEvent (written to
  the transactional outbox in EfCoreUnitOfWork.SaveChangesAsync), and write a consumer in the
  consuming context's Infrastructure/Consumers for BOTH MassTransit (IntegrationEventHandler<T>
  base) and Wolverine (plain Handle method). Register consumers in the consuming WebApi's
  Program.cs. Use for Phase 5/6 event-driven communication between contexts.
paths: Core/**, Shared/**, WebApplications/**
---

# DDD Integration Event

Wires one bounded context's domain event to a reaction in another context, over the message
broker, via the transactional outbox. The canonical flow is **Scheduling → Billing**:
`PatientCreatedEvent` (domain) → `PatientCreatedEventHandler` queues `PatientCreatedIntegrationEvent`
→ outbox → Billing consumer dispatches `CreateBillingProfileCommand`.

Three moving parts: **(A)** the event contract in `Shared`, **(B)** the publish bridge in the
producing context, **(C)** the consumer + registration in the consuming context.

## How it flows (read this first)

1. A domain event handler in the **producing** context calls `IUnitOfWork.QueueIntegrationEvent(...)`
   (it does *not* publish to the broker directly).
2. `EfCoreUnitOfWork.SaveChangesAsync` → `PublishIntegrationEventsToOutboxAsync` writes each queued
   event to the **outbox** (MassTransit: `<Context>_OutboxMessage` table; Wolverine: a durable row in
   `wolverine_<context>.wolverine_outgoing_envelopes`), in the same transaction as the domain data. On rollback the queue is discarded — no phantom messages.
3. The commit persists the data and the outbox row(s) atomically. Afterwards the framework sends them:
   Wolverine's `ICommitStrategy.FlushAsync` (`WolverineCommitStrategy`) hands the envelopes to the sender; MassTransit's
   bus-outbox delivery service ships them after commit, with a 5 s polling fallback (`QueryDelay`, `MassTransitExtensions.cs:54`).
4. The **consuming** context's consumer receives it and typically dispatches a command via `IMediator.Send`.

**Same-framework requirement:** producer and consumer must use the same messaging framework end-to-end
for a given flow (see `docs/` framework × broker matrix and the interop fail-fast guard). The repo's
default is configurable per WebApi via `MessagingFramework` (`"Wolverine"` when unset, or `"MassTransit"`);
`MessageBroker` selects RabbitMQ vs Azure Service Bus via `BrokerSelector`. Write **both** consumer
shapes (below) so the flow works whichever framework is selected.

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

- `IntegrationEventBase` (`BuildingBlocks.Application.Messaging`) supplies `Guid EventId` + `DateTime OccurredOn`.
- This is a **published contract** — keep the payload flat and stable. Treat schema changes as versioning
  events (add fields nullable/additive; don't repurpose). The namespace is `IntegrationEvents.<Context>`
  (the `Shared/IntegrationEvents` project), shared by producer and consumer.

## Part B — Bridge from a domain-event handler (producing context)

In the producing context's domain-event handler, inject `IUnitOfWork` and queue the integration event.
Mirror `PatientCreatedEventHandler` (`Core/Scheduling/Scheduling.Application/Patients/EventHandlers/`):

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

    public Task Handle(<Aggregate>CreatedEvent notification, CancellationToken cancellationToken)
    {
        _unitOfWork.QueueIntegrationEvent(new <Aggregate>CreatedIntegrationEvent(
            notification.<Aggregate>Id,
            notification.FirstName,
            notification.LastName,
            notification.Email,
            notification.DateOfBirth));

        return Task.CompletedTask;
    }
}
```

If the producing aggregate/domain event doesn't exist yet, run **ddd-domain-event** first.

The producing WebApi must register an event bus so the outbox exists. Both WebApis choose it with
`MessagingFrameworkSelector.Resolve(...)`: Wolverine (default) calls `AddWolverineEventBus<TContext>(connectionString, "wolverine_<ctx>", ...)`,
MassTransit calls `AddMassTransitEventBus<TContext>(builder.Configuration, ...)`. See Part D for the block.

## Part C — Consume it (consuming context)

Write **both** consumer shapes under `Core/<ConsumingContext>/<ConsumingContext>.Infrastructure/Consumers/`.

### MassTransit consumer — `Consumers/MassTransit/<Event>Handler.cs`

Derive from `IntegrationEventHandler<TEvent>` (`BuildingBlocks.Infrastructure.MassTransit`), which is an
`IConsumer<TEvent>` that wraps `HandleAsync` with start/complete/error logging:

```csharp
using BuildingBlocks.Application.Mediation;
using BuildingBlocks.Infrastructure.MassTransit;
using IntegrationEvents.<ProducingContext>;
using Microsoft.Extensions.Logging;
using <ConsumingContext>.Application.<Aggregates>.Commands;

namespace <ConsumingContext>.Infrastructure.Consumers.MassTransit;

public class <Aggregate>CreatedIntegrationEventHandler
    : IntegrationEventHandler<<Aggregate>CreatedIntegrationEvent>
{
    private readonly IMediator _mediator;

    public <Aggregate>CreatedIntegrationEventHandler(
        IMediator mediator,
        ILogger<<Aggregate>CreatedIntegrationEventHandler> logger) : base(logger)
    {
        _mediator = mediator;
    }

    protected override async Task HandleAsync(
        <Aggregate>CreatedIntegrationEvent message, CancellationToken cancellationToken)
    {
        Logger.LogInformation("Reacting to {Aggregate} {Id}", nameof(<Aggregate>), message.<Aggregate>Id);

        var command = new Create<Thing>Command(new Create<Thing>Request { /* map from message */ });
        await _mediator.Send(command, cancellationToken);
    }
}
```

### Wolverine consumer — `Consumers/Wolverine/<Event>Handler.cs`

A plain class with a public `Handle` method; Wolverine injects dependencies as method parameters:

```csharp
using BuildingBlocks.Application.Mediation;
using IntegrationEvents.<ProducingContext>;
using Microsoft.Extensions.Logging;
using <ConsumingContext>.Application.<Aggregates>.Commands;

namespace <ConsumingContext>.Infrastructure.Consumers.Wolverine;

public class <Aggregate>CreatedIntegrationEventHandler
{
    public async Task Handle(
        <Aggregate>CreatedIntegrationEvent message,
        IMediator mediator,
        ILogger<<Aggregate>CreatedIntegrationEventHandler> logger,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Reacting to {Aggregate} {Id}", nameof(<Aggregate>), message.<Aggregate>Id);

        var command = new Create<Thing>Command(new Create<Thing>Request { /* map from message */ });
        await mediator.Send(command, cancellationToken);
    }
}
```

**Idempotency is your responsibility.** Delivery is at-least-once — the same event may arrive twice.
Guard the command/handler: check the natural key first and return the existing row as success, not a validation error.
Back the check with a unique index on that key. Two deliveries can race past the check; the losing insert then fails and the retry finds the existing row.
Failures bubble up and hit the configured retry/dead-letter policy.

## Part D — Register the consumer (consuming WebApi `Program.cs`)

Mirror `Billing.WebApi/Program.cs`. The framework switch determines which consumer shape is active:

```csharp
var messagingFramework = MessagingFrameworkSelector.Resolve(builder.Configuration);

if (messagingFramework == MessagingFrameworkNames.Wolverine)
{
    builder.AddWolverineEventBus<<ConsumingContext>DbContext>(connectionString, "wolverine_<context>", opts =>
    {
        opts.Discovery.IncludeAssembly(typeof(<ConsumingContext>.Infrastructure.ServiceCollectionExtensions).Assembly);
    });
}
else
{
    builder.Services.AddMassTransitEventBus<<ConsumingContext>DbContext>(builder.Configuration, configure =>
    {
        configure.AddConsumers(typeof(<ConsumingContext>.Infrastructure.ServiceCollectionExtensions).Assembly);
    });
}
```

- `MessagingFrameworkSelector` (`BuildingBlocks.Application/Messaging`) reads `MessagingFramework`, defaults to Wolverine when unset, and throws on unknown values. Use the same block in every WebApi that hosts consumers.
- MassTransit discovers `IntegrationEventHandler<T>` via `AddConsumers(...assembly)`.
- Wolverine discovers handlers via `Discovery.IncludeAssembly(...)`, but only types with a **public** `Handle` or `HandleAsync` whose first parameter implements `IIntegrationEvent` (`WolverineExtensions.cs`, `CustomizeHandlerDiscovery` / `HasIntegrationEventHandlerMethod`). That is why the MassTransit consumer's `protected override HandleAsync` is never picked up by Wolverine. Queue bindings come from conventional routing (`UseConventionalRouting`); no per-event line is needed.
- `ListenToMassTransitQueue<TEvent>("queue-name")` is only for interop with MassTransit publishers on RabbitMQ, and it throws on Azure Service Bus (`GuardMassTransitInteropSupported`). Leave it out unless you are testing MassTransit → Wolverine interop; Billing keeps it commented out (`Billing.WebApi/Program.cs:57-59`).

## Step-by-step
1. **Define** the contract in `Shared/IntegrationEvents/<ProducingContext>` (Part A).
2. **Bridge** from the producing domain-event handler with `QueueIntegrationEvent` (Part B; run `ddd-domain-event` first if needed).
3. **Consume** — write both MassTransit and Wolverine handlers in the consuming context (Part C).
4. **Register** the consumer in the consuming WebApi's `Program.cs` (Part D).
5. **Make it idempotent** — guard the dispatched command against duplicate delivery.
6. **Test** — consumer and producer tests (see Test).

## Test

- **Consumer, no broker.** Put it in the consuming context's test project, e.g.
  `Core/Billing/Billing.Tests/InfrastructureTests/ConsumerTests/PatientCreatedIntegrationEventHandlerTests.cs`. Derive from the
  context's DB test base (`BillingDbTestBase`) and call the Wolverine shape directly:
  `new <Event>Handler().Handle(message, GetMediator(), NullLogger<<Event>Handler>.Instance, CancellationToken.None)`.
  Add a second test that delivers the same message twice and expects a no-op (at-least-once).
- **Producer.** Assert the bridge in the producing context's handler tests with `PublishedIntegrationEvents`
  (recorded by `TestBase<TContext>` in place of the broker), e.g. `Core/Scheduling/Scheduling.Domain.Tests/ApplicationTests/HandlerTests/CreatePatientCommandHandlerTests.cs:70`.

## Verify

```
dotnet build
```

Then run end-to-end under Aspire (which starts the broker): trigger the producing action (e.g. create a
patient) and confirm the consuming context reacts (e.g. a billing profile appears). Check the producer's outbox drains (MassTransit: `<Context>_OutboxMessage`; Wolverine:
`wolverine_<context>.wolverine_outgoing_envelopes`). Then check the consumer logs: MassTransit consumers log the
"Handling … / Handled …" pair from the `IntegrationEventHandler<T>` base; the Wolverine consumer logs its own line. Test the duplicate-delivery
path once to confirm idempotency. Keep producer and consumer on the **same** `MessagingFramework` for the flow.
