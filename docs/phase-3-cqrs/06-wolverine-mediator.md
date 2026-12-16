# Wolverine as the Mediator (current model)

This page describes how commands, queries and events are handled in the repo **today**. The earlier pages of this phase build the same ideas with MediatR; they are kept as historical tutorial material. The decision and its trade-offs are in [ADR-0004](../adr/0004-wolverine-only-messaging-and-mediator.md).

## Overview

| Concern | How |
| --- | --- |
| Dispatch a command or query | `IMessageBus.InvokeCommandAsync(command)` / `InvokeQueryAsync(query)` |
| Handle it | a public `*Handler` class with a `Handle` method (Wolverine convention, no interface) |
| Validate and authorize | FluentValidation validators, run by `ValidationMiddleware` |
| Transaction | `TransactionMiddleware` around every command, through `IUnitOfWork` |
| Domain events | `IDomainEventHandler<TEvent>`, dispatched in-process by the unit of work |
| Integration events | `IUnitOfWork.QueueIntegrationEvent(...)` → Wolverine outbox → broker → Wolverine consumer |

The Wolverine wiring lives in `BuildingBlocks.Infrastructure.Wolverine` (`WolverineExtensions.cs`). Of the `Core/` projects, `Billing.Infrastructure` and `Scheduling.Infrastructure` reference it (the Billing one for its consumers and outbox mapping). The Application/Domain projects do not.

## A command

The message and its validator (abridged from `Core/Scheduling/Scheduling.Application/Patients/Commands/SuspendPatientCommand.cs`; the real validator uses a private `BeAValidPatientAsync` method):

```csharp
public record SuspendPatientCommand : Command<SuspendPatientCommandResponse>
{
    public Guid Id { get; init; }
}

internal class SuspendPatientCommandValidator : UserValidator<SuspendPatientCommand>
{
    public SuspendPatientCommandValidator(ICurrentUser currentUser, IUnitOfWork uow)
        : base(currentUser, new[] { AppRoles.Doctor }, new[] { AppRoles.Admin })
    {
        RuleFor(c => c.Id)
            .MustAsync((id, ct) => uow.RepositoryFor<Patient>().ExistsAsync(id, ct))
            .WithErrorCode(ErrorCode.NotFound.Value)
            .WithMessage(ErrorCode.NotFound.Message);
    }
}
```

The handler is a plain class. It must be `public`, its name must end in `Handler`, and its method must be called `Handle` (or `HandleAsync`) with the message as the first parameter:

```csharp
public class SuspendPatientCommandHandler
{
    private readonly IUnitOfWork _uow;

    public SuspendPatientCommandHandler(IUnitOfWork unitOfWork) => _uow = unitOfWork;

    public async Task<SuspendPatientCommandResponse> Handle(SuspendPatientCommand cmd, CancellationToken cancellationToken)
    {
        var patient = await _uow.RepositoryFor<Patient>().GetByIdAsync(cmd.Id, cancellationToken);
        patient!.Suspend();
        await _uow.SaveChangesAsync(cancellationToken);

        return new SuspendPatientCommandResponse { Success = true, Message = "Patient successfully suspended" };
    }
}
```

Queries work the same way with `Query<TResponse>`; they get no transaction.

Controllers stay thin and inject `IMessageBus`:

Abridged from `WebApplications/Scheduling.WebApi/Controllers/PatientsController.cs` (line 15 onward):

```csharp
public class PatientsController : ControllerBase
{
    private readonly IMessageBus _bus;
    public PatientsController(IMessageBus bus)
    {
        _bus = bus;
    }

    [HttpPost("{patientId}/suspend")]
    public async Task<IActionResult> SuspendPatientAsync(Guid patientId)
    {
        var response = await _bus.InvokeCommandAsync(new SuspendPatientCommand { Id = patientId });
        return Ok(response);
    }
}
```

Use `InvokeCommandAsync` / `InvokeQueryAsync` (in `BuildingBlocks.Infrastructure.Wolverine`), not `InvokeAsync<T>` directly: Wolverine's method takes the message as `object`, so a wrong `T` compiles and returns `null`.

## The pipeline

Wolverine generates one handler class per message type and wraps the call to `Handle` in middleware. `UseBuildingBlocksPipeline` configures it once, for the real hosts and for the test host:

```
TransactionMiddleware     commands only; begin → commit, or roll back on any exception
  LoggingMiddleware       "Handling X" / "Handled X"
    PerformanceMiddleware warning above 500 ms
      ValidationMiddleware every IValidator<T> for the message; throws ValidationException
        Handler
```

- A failed validator throws `ValidationException`. If the role rule failed, `ERR_FORBIDDEN` is the only failure reported. `ExceptionToJsonFilter` / `ValidationErrorWrapper` turn it into a 400, or a 403 when a failure carries `ERR_FORBIDDEN` (the `UserValidator<T>` role rule).
- Any exception, `ValidationException` included, rolls the transaction back. Nothing is flushed to the broker on rollback.
- Wolverine logs every failed invocation itself; there is no separate unhandled-exception middleware.
- Commands and queries are never retried. Retries apply to integration-event consumers only.

Every dispatched message runs in **its own DI scope**: its middleware, validators and handler share one `IUnitOfWork`, and a message dispatched from inside a handler gets a new one.

## Transactions and orchestration

A command is one transaction. A command handler must not dispatch a query through the bus (it would run on a second connection and not see the command's uncommitted changes; `QueryInsideTransactionGuard` rejects it), and it must not dispatch another transactional command: the inner one would run in its own scope, on its own connection, and could not join the outer transaction. `TransactionMiddleware` rejects it and rolls the outer command back, even if the handler catches the exception.

To run several commands, use an `OrchestrationCommand`. It gets no transaction; each child gets its own:

```csharp
public record OnboardPatientCommand(...) : OrchestrationCommand<OnboardPatientResponse>;

public class OnboardPatientCommandHandler
{
    public async Task<OnboardPatientResponse> Handle(OnboardPatientCommand cmd, IMessageBus bus, CancellationToken ct)
    {
        var created = await bus.InvokeCommandAsync(new CreatePatientCommand(cmd.Patient), ct);   // transaction 1
        await bus.InvokeCommandAsync(new ScheduleIntakeCommand(created.PatientId), ct);          // transaction 2
        return new OnboardPatientResponse { Success = true };
    }
}
```

An orchestration handler only dispatches; it does no database work of its own. If the second child fails, the first one stays committed.

The repo's own example is in `BuildingBlocks/BuildingBlocks.Tests/Pipeline/PipelineFixtures.cs` (test-only messages, but the same shape as production code). `CreateThings` is the orchestration, `CreateThing` the transactional child:

```csharp
public record CreateThings(params string[] Names) : OrchestrationCommand<int>
{
    public bool SwallowChildFailures { get; init; }
}

public class CreateThingsHandler
{
    public async Task<int> Handle(CreateThings command, IMessageBus bus, CancellationToken cancellationToken)
    {
        var created = 0;

        foreach (var name in command.Names)
        {
            try
            {
                await bus.InvokeCommandAsync(new CreateThing(name), cancellationToken);
                created++;
            }
            catch (InvalidOperationException) when (command.SwallowChildFailures)
            {
            }
        }

        return created;
    }
}
```

Each `CreateThing` commits or rolls back on its own. With `SwallowChildFailures` false (the default), the first failing child stops the loop and the exception reaches the caller; the children that already committed stay committed.

## Domain events

Domain events are **not** Wolverine messages. They run in-process, inside the unit of work that raised them, before the save:

```csharp
internal class PatientCreatedEventHandler : IDomainEventHandler<PatientCreatedEvent>
{
    private readonly IUnitOfWork _unitOfWork;

    public PatientCreatedEventHandler(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

    public Task Handle(PatientCreatedEvent domainEvent, CancellationToken cancellationToken)
    {
        _unitOfWork.QueueIntegrationEvent(new PatientCreatedIntegrationEvent(domainEvent.PatientId, ...));
        return Task.CompletedTask;
    }
}
```

`EfCoreUnitOfWork.SaveChangesAsync` hands each event to `IDomainEventDispatcher`, which resolves every `IDomainEventHandler<TEvent>` from the same scope. Handlers can change other aggregates and raise further events; the unit of work keeps dispatching until none are left (bounded at 100 rounds). `AddBoundedContext` registers the handlers found in the assembly.

## Integration events

Publishing has not changed: a domain-event handler queues the integration event on the unit of work, the unit of work writes it to Wolverine's outbox in the same transaction, and it is sent after the commit.

The consumer is a Wolverine handler in the consuming context's `Infrastructure/Consumers`:

The real consumer is `Core/Billing/Billing.Infrastructure/Consumers/PatientCreatedIntegrationEventHandler.cs`, abridged:

```csharp
public class PatientCreatedIntegrationEventHandler
{
    public async Task Handle(
        PatientCreatedIntegrationEvent message,
        IMessageBus bus,
        ILogger<PatientCreatedIntegrationEventHandler> logger,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Creating billing profile for patient {PatientId} ({FullName})", ...);

        var command = new CreateBillingProfileCommand(new CreateBillingProfileRequest { ... });

        await bus.InvokeCommandAsync(command, cancellationToken);
    }
}
```

The consumer itself has no transaction; the command it dispatches has. Redelivery is safe: `CreateBillingProfileCommand` returns the existing profile, so a second delivery of the same event is a no-op. On failure the message is retried with cooldowns (1 s, 5 s, 15 s, 30 s); `ValidationException` and `ArgumentException` go straight to the error queue.

## Host wiring

```csharp
builder.Services.AddSchedulingInfrastructure(connectionString);   // DbContext + IUnitOfWork
builder.Services.AddSchedulingApplication();                      // validators + domain-event handlers

builder.AddWolverineMessaging<SchedulingDbContext>(connectionString, SchedulingDbContext.WolverineSchema,
[
    typeof(Scheduling.Application.ServiceCollectionExtensions).Assembly,
    typeof(Scheduling.Infrastructure.ServiceCollectionExtensions).Assembly
]);
```

`AddWolverineMessaging` makes every sending endpoint and listener durable (outbox and inbox rows in the `wolverine_<context>` schema; the context's `DbContext` must call `MapWolverineEnvelopeStorage`). It picks the broker from `MessageBroker` (RabbitMQ or Azure Service Bus, see [ADR-0001](../adr/0001-message-broker-selection.md)), sets up the SQL Server outbox in the given schema, and applies the pipeline. Only types implementing `IIntegrationEvent` are routed to the broker.

## Tests

Handler integration tests derive from `<Context>DbTestBase` (`TestBase<TContext>`): a real Wolverine host in mediator-only mode, the full pipeline, and a fresh SQLite database per test.

```csharp
var response = await InvokeAsync(new CreatePatientCommand(request));          // through the pipeline

var patient = await Uow.RepositoryFor<Patient>().GetByIdAsync(response.PatientId);
PublishedIntegrationEvents.ShouldHaveSingleItem().ShouldBeOfType<PatientCreatedIntegrationEvent>();
```

The test user has every role unless the test calls `SetupUserRoles(...)`. See [Handler Tests](../phase-4-testing/04-handler-tests.md).
