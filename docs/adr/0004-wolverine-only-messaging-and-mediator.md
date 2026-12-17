# Wolverine is the only messaging framework and the in-process mediator; MassTransit and MediatR are removed

> **Superseded by [ADR-0005](0005-in-house-mediator-and-framework-switch.md)** (2026-12-17): MediatR is replaced by an in-house mediator and the MassTransit/Wolverine switch is restored. The framework-independent fixes recorded here (durable outbox, idempotent `PatientCreated` handling, unique index, `ERR_FORBIDDEN`-only, `protected init`) are kept; see ADR-0005.

ADR-0001 and ADR-0003 kept two messaging frameworks (MassTransit, Wolverine) behind a `MessagingFramework` switch, with MediatR as the in-process mediator underneath both. This ADR removes the switch and both libraries: **Wolverine handles commands, queries and integration events**. The broker switch (`MessageBroker`: RabbitMQ or Azure Service Bus) and the multi-API deployment stay exactly as ADR-0001 left them. Implemented in issue #37, on top of the unit-of-work hardening of #35/#36.

## Why

- **MassTransit**: v9 is commercial. v8 stays Apache 2.0 but reportedly only receives security patches and critical fixes until the end of 2026.
- **MediatR**: v13+ is commercial; 12.x is frozen, so it will not follow newer .NET versions.
- **Wolverine**: MIT-licensed, already in the repo, already verified end to end on RabbitMQ and the Azure Service Bus emulator (ADR-0003), and it is a mediator as well as a message bus. One library replaces two.

## What changed

| Before | Now |
| --- | --- |
| `IMediator.Send(command)` | `IMessageBus.InvokeCommandAsync(command)` / `InvokeQueryAsync(query)` (typed helpers over `InvokeAsync<T>`) |
| `IRequestHandler<TRequest, TResponse>` | plain public class named `*Handler` with a `Handle(message, …)` method, discovered by convention |
| `IPipelineBehavior<,>` (Transaction, Logging, Validation, Performance, UnhandledException) | Wolverine middleware, applied by `UseBuildingBlocksPipeline` |
| `INotificationHandler<TDomainEvent>` + `IMediator.Publish` | `IDomainEventHandler<TDomainEvent>` + `IDomainEventDispatcher` (in-scope, see below) |
| `AddMassTransitEventBus` / `AddWolverineEventBus`, chosen by `MessagingFramework` | `AddWolverineMessaging<TDbContext>(connectionString, schema, handlerAssemblies)` |
| MassTransit consumer + Wolverine consumer per event | one Wolverine consumer per event |
| MassTransit inbox/outbox tables in each context | dropped (migration `RemoveMassTransitOutboxTables` in Scheduling and Billing); Wolverine keeps its own tables in the `wolverine_<context>` schema |
| AppHost `messaging-framework` parameter | removed; `messaging-broker` stays |
| `Command.SkipTransaction { get; init; }` | `protected init`: only the command type itself can opt out of its transaction |
| no constraint on `BillingProfiles.PatientId` | unique index (migration `AddUniquePatientIndexToBillingProfile`) |

`Command<TResponse>`, `Query<TResponse>`, `OrchestrationCommand<TResponse>`, `IUnitOfWork`, `IEventBus`, `ICommitStrategy`, `UserValidator<T>`, `ICurrentUser` and the `ValidationErrorWrapper` mapping (400, and 403 for `ERR_FORBIDDEN`) are unchanged for their callers. `BuildingBlocks.Domain` and `BuildingBlocks.Application` no longer reference any mediator or messaging package; everything Wolverine-specific lives in `BuildingBlocks.Infrastructure.Wolverine`.

## The pipeline

`UseBuildingBlocksPipeline(handlerAssemblies)` is the single place that configures handler discovery and middleware. The real hosts call it through `AddWolverineMessaging`; the test host calls it directly, so tests run the same pipeline. Order, outermost first:

1. `TransactionMiddleware`, only on `ICommand` chains, skipped when `SkipTransaction` is true
2. `LoggingMiddleware` ("Handling X" / "Handled X")
3. `PerformanceMiddleware` (warning above 500 ms)
4. `ValidationMiddleware` (every `IValidator<T>` registered for the message; throws `ValidationException` with all failures)
5. the handler

Transaction is outermost so that validators run inside the transaction and a validation failure rolls back like any other exception.

### The unit of work still owns the transaction

Wolverine has its own EF Core transaction middleware (`AutoApplyTransactions`). We do not use it. `TransactionMiddleware` calls `IUnitOfWork.BeginTransactionAsync` / `CloseTransactionAsync`, and the unit of work publishes integration events through Wolverine's `IDbContextOutbox<TDbContext>` and flushes them after the commit, exactly as it did for the Wolverine path before this change. Reasons:

- Handlers depend on `IUnitOfWork` / `IRepository<T>`, never on a `DbContext`, and they call `SaveChangesAsync` themselves. That call is where domain events are dispatched, before the save.
- The #35 failure-path semantics (below) are implemented and tested in `EfCoreUnitOfWork`. Keeping the transaction there keeps those tests meaningful and keeps the behaviour identical for code that uses the unit of work outside a handler.
- The test host needs no message store: the pipeline runs against SQLite with Wolverine in `MediatorOnly` mode.

Wolverine still provides the outbox itself (`UseEntityFrameworkCoreTransactions`, `PersistMessagesWithSqlServer`, the durability agent that recovers unsent envelopes).

### The outbox is durable because the endpoints are

Wolverine sender endpoints are buffered in memory by default. With such an endpoint `IDbContextOutbox.PublishAsync` writes nothing to the database: the envelope waits in memory for the flush, and a crash or broker outage between the commit and the flush loses the event. `AddWolverineMessaging` therefore sets `UseDurableOutboxOnAllSendingEndpoints()` and `UseDurableInboxOnAllListeners()`, and every `DbContext` that publishes maps the envelope tables (`MapWolverineEnvelopeStorage("wolverine_<context>")`), so the envelope row is saved by the same `SaveChanges` as the aggregate. The durable inbox also de-duplicates redelivered messages by id.

`WolverineOutboxDurabilityTests` (SQL Server LocalDB, `[TestCategory("Integration")]`, broker stubbed) proves it with the production wiring: inside a command's transaction the outgoing envelope row exists before the commit, and it is gone when the command rolls back. Without the durable-endpoint policy that test sees no row.

## Where Wolverine behaves differently, and what we decided

### 1. Every dispatched message runs in its own DI scope

MediatR resolved handlers from the caller's scope, so a controller, its handler, nested handlers and domain-event handlers all shared one `DbContext` and one unit of work. Wolverine generates a handler per message type that creates **its own scope** for every message, including messages dispatched from inside another handler. Within one message, the middleware, the validators and the handler share that scope (and therefore one unit of work). `ICurrentUser` still works because it reads the `HttpContext` through `IHttpContextAccessor`, which is ambient.

Two consequences follow.

**Domain events do not go through the bus.** A domain-event handler must see the unit of work that raised the event: it queues integration events on it and may change other aggregates in the same transaction. Dispatched through `IMessageBus`, it would get a different unit of work and its changes would be lost. So `EfCoreUnitOfWork` dispatches domain events through `IDomainEventDispatcher`, a small scoped service that resolves `IDomainEventHandler<TEvent>` from the caller's scope. `AddBoundedContext` registers the handlers; Wolverine's discovery excludes them. Rejected alternatives:

- Wolverine's `PublishDomainEventsFromEntityFrameworkCore`: it publishes the events as messages after the handler, so they are handled later, in another transaction. That changes "domain events run before the save, in the same transaction" into eventual consistency, and drops the cascading-dispatch loop guarded in #35.
- An ambient (`AsyncLocal`) unit of work shared across scopes: it would make nested handlers reuse the outer `DbContext` behind the container's back. Too implicit for the lifetime bugs it invites.

**A transactional command cannot be dispatched from inside another transactional command.** With MediatR the inner command joined the outer transaction (depth counting in the unit of work). With Wolverine it would get a second `DbContext` and an independent transaction on another connection: not atomic with the outer one, and able to block on the outer one's locks. `TransactionMiddleware` therefore rejects it with an `InvalidOperationException` before the inner handler runs, and marks the outer transaction rollback-only: even if the outer handler catches the exception, its transaction is rolled back and the command fails. Compose commands from an `OrchestrationCommand` instead, or do the work in one handler. The unit of work keeps its depth counting and rollback-only logic for code that nests `Begin`/`Close` on one unit of work directly.

**A query cannot be dispatched from inside a transactional command either.** It would run on a second connection, not see the command's uncommitted changes, and could wait on the command's own locks. `QueryInsideTransactionGuard` rejects it with an `InvalidOperationException` and, like the nested-command rejection, marks the outer transaction rollback-only: even if the outer handler catches the exception, the command is rolled back and fails. Read through the handler's own unit of work. Queries dispatched from an orchestration, a consumer or a controller are unaffected.

`OrchestrationCommand` keeps its meaning and gets a simpler implementation: no transaction for the orchestration, and each child dispatched through the bus runs in its own scope with its own unit of work and its own transaction.

### 2. Retry rules also apply to inline invocations

Wolverine applies `Retry` and `RetryWithCooldown` rules to `InvokeAsync` calls, not only to messages from the broker. The old global rule (`OnAnyException().RetryWithCooldown(1s, 5s, 15s, 30s)`) would have re-run a failed, non-idempotent command up to four times behind an HTTP request. `IntegrationEventErrorPolicy` now adds the rules per chain, only for `IIntegrationEvent` messages: `ValidationException` and `ArgumentException` go to the error queue, anything else is retried with the same cooldowns. Commands and queries are never retried.

### 3. Wolverine logs every failed invocation itself

Wolverine logs `Invocation of {Message} failed!` at error level for any exception that leaves a handler, under a logger category named after the message type. The `UnhandledExceptionBehavior` is therefore not ported; it would log everything twice.

The cost: the MediatR behaviours skipped `ValidationException` ("expected, client input"), and Wolverine does not. A 400 or 403 now also produces an error-level log entry with a stack trace. Wolverine offers no setting for this: `Executor.InvokeAsync` calls `LogError` for every exception before it consults any error-handling rule, and a logging filter sees only category and level, not the exception. The only way around it is to keep the exception from leaving the generated handler (stop the chain in `ValidationMiddleware` and carry the failures back to the caller through ambient state, to be rethrown by `InvokeCommandAsync`). That would add a second, hidden channel for failures and would not cover callers of plain `InvokeAsync`, so it was not done. Accepted; see open risks.

**A forbidden caller gets only `ERR_FORBIDDEN`.** When the `UserValidator<T>` role rule fails, `ValidationMiddleware` reports that failure alone. The other rules still ran, but their results (for example "not found") would tell an unauthorized caller whether an entity exists.

### 4. Conventional routing is limited to integration events

`UseConventionalRouting()` creates a queue and listener for every message type the application handles. Now that commands and queries are Wolverine messages too, that would give each of them a queue on the broker. Routing is restricted to types implementing `IIntegrationEvent`.

### 5. Service location is allowed by design

ADR-0003 set `ServiceLocationPolicy.AllowedButWarn` to keep the MediatR dispatch working. The unit of work, its `DbContext`, the (internal) validators and `ICurrentUser` are now resolved from the per-message scope on purpose, so the policy is `AlwaysAllowed` and `IUnitOfWork` is marked `AlwaysUseServiceLocationFor`. Handler classes must be `public` (the generated code calls them); validators and domain-event handlers stay `internal`.

### 6. `InvokeAsync<T>` is not type-checked

`IMessageBus.InvokeAsync<T>(object)` compiles with any `T`; a wrong one returns `null` at runtime. `InvokeCommandAsync` / `InvokeQueryAsync` take the response type from `Command<TResponse>` / `Query<TResponse>`. Use those for commands and queries; use plain `InvokeAsync(message)` only for messages without a response.

### 7. A redelivered integration event is a no-op, not a failure

Brokers deliver at least once, so `PatientCreatedIntegrationEvent` can arrive twice. `CreateBillingProfileCommand` used to have a validator rule that rejected an existing profile with `ERR_CONFLICT`; through the pipeline that turned a redelivery into a `ValidationException` and sent the message to the error queue. The rule is removed: the handler returns the existing profile as a success. Proven by `PatientCreatedIntegrationEventHandlerTests.Handle_Should_BeASuccessfulNoOp_WhenTheEventIsDeliveredTwice`. Two deliveries racing each other can both pass the handler's check, so `BillingProfiles.PatientId` has a unique index: the second insert fails, the consumer's retry runs the handler again, and it finds the existing profile.

### 8. Handler tests now run the real pipeline

`TestBase<TContext>` builds a real Wolverine host (`DurabilityMode.MediatorOnly`: no broker, no message store), one per test class, with every handler generated and compiled up front and a fresh SQLite database per test. The old test base registered the MediatR handlers without the pipeline behaviours, so handler tests silently skipped validation and transactions. One test asserted behaviour that only existed because of that (a query for a missing patient returning `null`) and now asserts the validation failure production always produced. The default test user has every role; `SetupUserRoles(...)` narrows it.

## The #35 guarantees

| Guarantee | Provided by | Proven by |
| --- | --- | --- |
| Rollback on any exception, `ValidationException` included | `TransactionMiddleware.FinallyAsync` → `EfCoreUnitOfWork.CloseTransactionAsync(exception)` | `WolverinePipelineTests.Command_Should_RollBack_*`, `TransactionMiddlewareTests.ShouldRollbackTransaction_*`, `EfCoreUnitOfWorkFailurePathTests.ValidationException_AfterSave_Should_RollBack_WhenCalledInMiddlewareOrder` |
| Nothing flushed on rollback | `EfCoreUnitOfWork.RollbackAndDiscardAsync` | `WolverinePipelineTests.NothingIsFlushed_WhenTheCommandRollsBack`, `EfCoreUnitOfWorkFailurePathTests` |
| A caught nested failure does not commit | `EfCoreUnitOfWork` rollback-only (same unit of work); `TransactionMiddleware` rejection + rollback-only (through the bus) | `WolverinePipelineTests.CaughtNestedFailure_Should_NotCommitTheOuterCommand`, `TransactionMiddlewareTests.CaughtNestedTransactionalCommand_*`, `EfCoreUnitOfWorkFailurePathTests` |
| A flush failure after the commit is logged, not thrown | `EfCoreUnitOfWork.FlushAfterCommitAsync` | `WolverinePipelineTests.FlushFailure_AfterTheCommit_Should_BeLogged_NotThrown`, `EfCoreUnitOfWorkFailurePathTests` |
| Cascading domain events are dispatched | `EfCoreUnitOfWork.DispatchDomainEventsAsync` + `IDomainEventDispatcher` | `WolverinePipelineTests.DomainEvents_IncludingCascadingOnes_Should_RunInTheCommandsUnitOfWork`, `EfCoreUnitOfWorkFailurePathTests.CascadingDomainEvents_Should_BeDispatched`, `DomainEventDispatcherTests` |
| `OrchestrationCommand` gets no transaction; each child gets its own | `TransactionMiddleware` (`SkipTransaction`) + Wolverine's per-message scope | `WolverinePipelineTests.OrchestrationCommand_*`, `TransactionMiddlewareTests.OrchestrationCommand_*` |

## Release notes

- **Drain the MassTransit outbox before deploying.** `RemoveMassTransitOutboxTables` drops `<Context>_OutboxMessage`, `<Context>_OutboxState` and `<Context>_InboxState` in Scheduling and Billing. Any message still waiting in `<Context>_OutboxMessage` is lost with the table. Stop writes, let the old version's delivery service empty the table (`SELECT COUNT(*) FROM Scheduling_OutboxMessage` returns 0, same for Billing), then deploy.
- **Migrations in this change:** Scheduling `RemoveMassTransitOutboxTables`, `MapWolverineEnvelopeStorage` (empty; it only records the mapped envelope tables in the model snapshot, Wolverine creates them); Billing `RemoveMassTransitOutboxTables`, `AddUniquePatientIndexToBillingProfile`. The unique index fails to build if a database already holds two profiles for one patient; remove the duplicates first.
- **All services must run this version together.** A MassTransit publisher and a Wolverine consumer do not understand each other; the interop bridge is gone.
- `MessagingFramework` settings and the AppHost `messaging-framework` parameter are ignored and can be deleted. Both WebApi `appsettings.json` files now default `MessageBroker` to `RabbitMq`.

## Verification

- `dotnet test DDD.sln`: all green, with the handler tests of both contexts running through the Wolverine pipeline.
- End to end through the Aspire AppHost on RabbitMQ (worktree slot 5, fresh databases): anonymous create → 403 `ERR_FORBIDDEN`; signed in as the seeded admin: invalid create → 400, create → 201, get → 200, missing → 400 `ERR_NOT_FOUND`, suspend → 200; the `PatientCreatedIntegrationEvent` reached Billing and the `BillingProfile` row was created. The broker held only integration-event exchanges and queues.
- The Azure Service Bus emulator path was **not** re-run for this change. Its Wolverine wiring is the same as verified in ADR-0003, apart from the routing filter in decision 4.

## Open risks

- **Validation failures are logged as errors** (decision 3). Options if the noise matters: let `ValidationMiddleware` stop the chain and hand the failures back to `InvokeCommandAsync` instead of throwing, or filter the message-type logger categories.
- **Runtime code generation.** Handlers are generated and compiled at first use (`WolverineFx.RuntimeCompilation`), so the first request per message type is slow. Pre-generated code (`codegen write` + `TypeLoadMode.Static`) remains out of scope, as in ADR-0003.
- **First boot on fresh databases** can fail once: Scheduling and Billing share one database and both run `MigrateAsync` at startup, so one of them can time out in `ALTER DATABASE` while the other connects. Reproduced on master before this change (there Scheduling lost the race), so it is not addressed here; a restart fixes it.

## Status

superseded by [ADR-0005](0005-in-house-mediator-and-framework-switch.md), except for the fixes ADR-0005 keeps. Originally accepted. Supersedes the two-framework decisions of [ADR-0001](0001-message-broker-selection.md) (interop matrix, MassTransit wiring) and [ADR-0003](0003-native-wolverine-flow-and-framework-alignment.md) (framework alignment, the `messaging-framework` knob, `AllowedButWarn`). The broker seam, the two-plane emulator wiring and the broker fan-out from the AppHost in those ADRs stand.
