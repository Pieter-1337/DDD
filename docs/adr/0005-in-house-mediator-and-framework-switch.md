# In-house mediator instead of MediatR; the MassTransit/Wolverine switch stays

[ADR-0004](0004-wolverine-only-messaging-and-mediator.md) replaced MediatR **and** MassTransit with Wolverine, making Wolverine both the in-process mediator and the messaging framework. This ADR reverses the second half. **MediatR is replaced by a small in-house mediator with the same shape, and the `MessagingFramework` switch between MassTransit and Wolverine is restored** exactly as [ADR-0001](0001-message-broker-selection.md) and [ADR-0003](0003-native-wolverine-flow-and-framework-alignment.md) left it.

## Why

- **The switch is the point.** Moving to (commercial) MassTransit has to stay a configuration change. With Wolverine as the mediator, every command and query runs through Wolverine: handler shapes, DI scopes, retries and code generation are all Wolverine's. Switching would then be a rewrite, not a transport swap.
- **Wolverine and MassTransit are two full frameworks** (each has a mediator and a bus). Using Wolverine's mediator next to a MassTransit transport would put two retry models, two outboxes and two scope models in one process. A neutral mediator under both keeps each framework on the broker edge only, which is what MediatR did before.
- **MediatR itself is not an option**: v13+ is commercial and 12.x is frozen (ADR-0004).
- **The pipeline is application policy.** Transaction, logging, validation and performance behaviours belong in `BuildingBlocks.Application`, framework-free and overridable (`virtual` hooks). Under ADR-0004 they had become Wolverine middleware in Infrastructure.

## What changed (relative to the code before ADR-0004)

| Before ADR-0004 | Now |
| --- | --- |
| MediatR package (Domain, Application, EfCore, test projects) | none; `BuildingBlocks.Application/Mediation` |
| `MediatR.IRequest<T>`, `IRequestHandler<,>`, `IPipelineBehavior<,>`, `RequestHandlerDelegate<T>`, `IMediator.Send` | same names and signatures in `BuildingBlocks.Application.Mediation`; handlers, behaviours and controllers changed only their `using` |
| `services.AddMediatR(...)` in `AddBoundedContext` | `AddBoundedContext` registers `IMediator` and every `IRequestHandler<,>` itself (public or internal) |
| `IDomainEvent : INotification`, `INotificationHandler<T>`, `IMediator.Publish` | `IDomainEvent` has no dependency; `IDomainEventHandler<T>` + `IDomainEventDispatcher` (kept from ADR-0004) |

Everything else is as before ADR-0004: the MassTransit infrastructure project and consumers, `MessagingFrameworkSelector`, the AppHost `messaging-framework` parameter, the MassTransit↔Wolverine interop helpers, the global Wolverine retry policy, the pipeline order (Transaction → Logging → Validation → Performance → UnhandledException → handler), and `ValidationException` being kept out of the error logs.

### The mediator

`IMediator.Send` resolves the handler and every `IPipelineBehavior<TRequest, TResponse>` from the **caller's** service scope and wraps them so the first registered behaviour is outermost. That is MediatR's model, and it matters:

- A nested `Send` from inside a handler shares the caller's `DbContext` and unit of work, so a nested command joins the outer transaction (depth counting and rollback-only in `EfCoreUnitOfWork`, from #35). ADR-0004's rejection guards (`TransactionMiddleware` nesting check, `QueryInsideTransactionGuard`) are gone because the problem they guarded (a second scope and connection) no longer exists.
- No code generation, no service-location policy, no runtime compilation.

Proven by `MediatorTests` (behaviour order, caller's scope for nested sends, missing handler, exception propagation).

## Kept from ADR-0004 (framework-independent fixes)

| Fix | Where |
| --- | --- |
| Durable outbox: Wolverine sender endpoints are durable, so the outgoing envelope is a row in the command's transaction instead of an in-memory buffer | `opts.Policies.UseDurableOutboxOnAllSendingEndpoints()` in `AddWolverineEventBus`; `MapWolverineEnvelopeStorage` in both DbContexts; `WolverineOutboxDurabilityTests` (LocalDB, fails without the policy) |
| A redelivered `PatientCreatedIntegrationEvent` is a successful no-op | no `ERR_CONFLICT` rule on `CreateBillingProfileCommand`; `PatientCreatedIntegrationEventHandlerTests` |
| Unique index on `BillingProfiles.PatientId` | migration `AddUniquePatientIndexToBillingProfile` |
| A forbidden caller learns only `ERR_FORBIDDEN` | `ValidationBehavior` |
| `Command.SkipTransaction` is `protected init` | `Command<TResponse>` |
| `MessageBroker` defaults to `RabbitMq` in both WebApi `appsettings.json` | |
| Handler tests run the real pipeline (validation, transactions) with an all-roles test user; integration events are recorded | `TestBase<TContext>` (`AddDefaultPipelineBehaviors`, `PublishedIntegrationEvents`) |
| Domain events through a framework-free dispatcher, in the caller's unit of work | `IDomainEventDispatcher`, `DomainEventDispatcherTests` |

**Found during verification: `EventId` did not survive the broker.** `IntegrationEventBase.EventId` and `OccurredOn` were get-only, so the serializer could not set them and every consumer saw a fresh id (same on both frameworks, and already so before ADR-0004). They are `init` now; `IntegrationEventSerializationTests` round-trips an event through `System.Text.Json`, and a live MassTransit run showed the same `EventId` in Scheduling and Billing.

**Not kept: the durable inbox.** The outbox gives at-least-once delivery; duplicates are handled by idempotent consumers (the no-op above plus the unique index). Wolverine's inbox de-duplication would not be atomic with the handler's own transaction anyway, because the unit of work owns that transaction.

## Migrations

- `RestoreMassTransitOutboxTables` (Scheduling and Billing) re-creates `<Context>_InboxState`, `<Context>_OutboxMessage` and `<Context>_OutboxState`. It is the exact inverse of ADR-0004's `RemoveMassTransitOutboxTables`, which stays in the history so databases that already applied it migrate forward cleanly.
- `MapWolverineEnvelopeStorage` is a migration with an empty `Up`/`Down` in Scheduling only (`Core/Scheduling/Scheduling.Infrastructure/Persistence/Migrations/20261216231453_MapWolverineEnvelopeStorage.cs`). Billing calls `MapWolverineEnvelopeStorage` in its model (`Core/Billing/Billing.Infrastructure/Persistence/BillingDbContext.cs`) but has no migration of that name; the comment there says Wolverine provisions those tables itself.
- `AddUniquePatientIndexToBillingProfile` (Billing) stays; it creates `IX_BillingProfiles_PatientId` as a unique index.

## Open points

- The `MessagingFramework` default is **Wolverine** (selector, AppHost and both `appsettings.json`), not MassTransit as before ADR-0004: Wolverine is the framework we use; MassTransit is the switchable alternative. Both services must run the same framework; the AppHost fans one `messaging-framework` parameter out to both.
- MassTransit v8 stays Apache 2.0 but reportedly receives only critical fixes until the end of 2026. Moving to v9 needs a commercial license; the switch makes that a deployment decision.
- The Azure Service Bus emulator path was not re-run for this change.

## Status

accepted. Supersedes [ADR-0004](0004-wolverine-only-messaging-and-mediator.md) except for the fixes listed under "Kept from ADR-0004".
