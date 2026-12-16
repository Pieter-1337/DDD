---
name: 'ddd-domain-event'
description: >
  Add a domain event to an aggregate in a bounded context (Core/<Context>/).
  Define the event as a record implementing IDomainEvent (in
  <Context>.Domain/<Aggregates>/Events), raise it from a static Create factory or
  a named mutator on the aggregate via AddDomainEvent, and write an internal
  IDomainEventHandler<TEvent> in <Context>.Application/<Aggregates>/EventHandlers.
  Events dispatch in-process through IDomainEventDispatcher inside
  EfCoreUnitOfWork.SaveChangesAsync, before the DB save. They do not go through the
  message bus. Use when an aggregate state change needs an in-context reaction
  (or to bridge to an integration event — see ddd-integration-event).
paths: Core/**
---

# DDD Domain Event

Adds a domain event + its handler to an existing aggregate. A domain event records *something that happened inside this bounded context*; handlers react in-process. The canonical example is `PatientCreatedEvent` (`Core/Scheduling/Scheduling.Domain/Patients/Events/`) and `PatientCreatedEventHandler` (`Core/Scheduling/Scheduling.Application/Patients/EventHandlers/`).

## How dispatch works (read this first)

Domain events are **not** dispatched by an EF interceptor, and not by Wolverine. `EfCoreUnitOfWork<TContext>.SaveChangesAsync` (`BuildingBlocks/BuildingBlocks.Infrastructure.EfCore/EfCoreUnitOfWork.cs`) does it explicitly:

1. `DispatchDomainEventsAsync` scans the `ChangeTracker` for `IHasDomainEvents` entities with pending events. For each event it calls `IDomainEventDispatcher.DispatchAsync`, and removes the event from the entity only after the handlers succeed.
2. It repeats until no events are left, so cascading events (a handler raising another event) are handled. The loop is capped at 100 rounds; past that it throws.
3. Integration events queued during step 1 are written to the outbox.
4. `_context.SaveChangesAsync()` saves the data and the outbox rows together.

`DomainEventDispatcher` (`BuildingBlocks/BuildingBlocks.Application/DomainEvents/DomainEventDispatcher.cs`) resolves the `IDomainEventHandler<TEvent>` services from the **caller's own scope**. Handlers therefore share the unit of work's `DbContext` and transaction.

Consequences:
- Handlers run synchronously, in the same transaction, before the save. A throwing handler aborts the save.
- Events fire only for entities the context tracks at save time (added or modified through a repository).
- Handlers for one event run one after another. Their order is not a contract.
- Don't dispatch domain events through `IMessageBus`. Wolverine runs every message in its own scope, so the handler would get a different unit of work and its changes would be lost (ADR-0004).

## Conventions

- **Event**: a `record` implementing `IDomainEvent` (`BuildingBlocks.Domain.Events`). The interface has only `DateTime OccurredOn { get; }`, so the record carries `public DateTime OccurredOn { get; } = DateTime.UtcNow;`. Payload is a flat set of primitives and IDs, never entity references. Past tense, named `<Aggregate><PastTenseVerb>Event`.
- **Location**: `Core/<Context>/<Context>.Domain/<Aggregates>/Events/<Event>.cs`.
- **Raising**: from inside the aggregate. The `Entity` base exposes `protected void AddDomainEvent(IDomainEvent)`. Raise in the static `Create` factory (creation) or a named mutator (state change), never from outside the aggregate.
- **Handler**: `internal class <Event>Handler : IDomainEventHandler<<Event>>` (`BuildingBlocks.Application.DomainEvents`) in `Core/<Context>/<Context>.Application/<Aggregates>/EventHandlers/`, with `Task Handle(<Event> domainEvent, CancellationToken cancellationToken)`. `AddBoundedContext` registers it as a scoped service, scanning the assembly for `IDomainEventHandler<>`. Wolverine excludes these types from message discovery, so they don't need the `Handler`-as-message convention that commands use.
- Keep handlers idempotent-friendly and side-effect-light. Cross-aggregate writes go through `IUnitOfWork`.

## Step 1 — Clarify
- Which aggregate, which bounded context.
- What just happened (creation vs a specific state change)? That decides which factory or mutator raises it.
- What should react? An in-context side effect (logging, another aggregate), a cross-BC integration event (then also run `ddd-integration-event`), or both.
- Payload: which IDs and values the handler needs (flat, no entity refs).

## Step 2 — Define the event

`Core/<Context>/<Context>.Domain/<Aggregates>/Events/<Aggregate>SuspendedEvent.cs`:

```csharp
using BuildingBlocks.Domain.Events;

namespace <Context>.Domain.<Aggregates>.Events;

public record <Aggregate>SuspendedEvent(
    Guid <Aggregate>Id,
    string Reason) : IDomainEvent
{
    public DateTime OccurredOn { get; } = DateTime.UtcNow;
}
```

## Step 3 — Raise it from the aggregate

In `<Context>.Domain/<Aggregates>/<Aggregate>.cs`, raise from the relevant mutator (mirrors `Patient.Suspend`):

```csharp
public void Suspend(string reason = "")
{
    if (Status == <Aggregate>Status.Suspended)
        return; // guard: don't raise on a no-op

    Status = <Aggregate>Status.Suspended;

    AddDomainEvent(new <Aggregate>SuspendedEvent(Id, reason));
}
```

For creation events, raise inside the static `Create` factory after building the instance (see `Patient.Create`).

## Step 4 — Write the handler

`Core/<Context>/<Context>.Application/<Aggregates>/EventHandlers/<Aggregate>SuspendedEventHandler.cs`:

```csharp
using BuildingBlocks.Application.DomainEvents;
using Microsoft.Extensions.Logging;
using <Context>.Domain.<Aggregates>.Events;

namespace <Context>.Application.<Aggregates>.EventHandlers;

internal class <Aggregate>SuspendedEventHandler : IDomainEventHandler<<Aggregate>SuspendedEvent>
{
    private readonly ILogger<<Aggregate>SuspendedEventHandler> _logger;

    public <Aggregate>SuspendedEventHandler(ILogger<<Aggregate>SuspendedEventHandler> logger)
    {
        _logger = logger;
    }

    public Task Handle(<Aggregate>SuspendedEvent domainEvent, CancellationToken cancellationToken)
    {
        _logger.LogInformation("<Aggregate> {Id} suspended: {Reason}",
            domainEvent.<Aggregate>Id, domainEvent.Reason);

        return Task.CompletedTask;
    }
}
```

To bridge to another bounded context, inject `IUnitOfWork` and call `_unitOfWork.QueueIntegrationEvent(...)` here, as `PatientCreatedEventHandler` does. See **ddd-integration-event**.

## Step 5 — Test

Use **ddd-backend-unit-test**:
- Domain test: call the mutator or factory and assert the event is in `aggregate.DomainEvents` with the right payload (no base class).
- Handler test: construct the handler with mocks and assert its effect (log, queued integration event). Handlers are `internal`; the Application csproj grants the test project access via `InternalsVisibleTo`.

For an end-to-end check that the event actually dispatches on save, use **ddd-backend-integration-test**: `InvokeAsync(command)` exercises the real `SaveChangesAsync` dispatch path.

## Step 6 — Verify

```
dotnet build
dotnet test
```

Checklist: the event is a past-tense `record : IDomainEvent` with `OccurredOn`; it is raised only from inside the aggregate; the mutator guards against no-op raises; the handler is `IDomainEventHandler<T>` in `EventHandlers/`, not dispatched through the bus; the payload is flat (no entity refs).
