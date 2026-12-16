---
name: 'ddd-backend-slice'
description: >
  Add one operation (or a CRUD bundle) to an existing aggregate in a bounded
  context under Core/<Context>/<Context>.Application. Each operation is its own
  file under <Aggregates>/Commands or <Aggregates>/Queries: a Command<T>/Query<T>
  record, request/response DTOs, a plain public *Handler class with a Handle method
  (Wolverine convention, no interface), and a FluentValidation validator
  (UserValidator for role-gated commands, AbstractValidator for queries). The action
  is wired into the aggregate's controller via IMessageBus.InvokeCommandAsync /
  InvokeQueryAsync. Use after ddd-backend-module.
paths: Core/**, WebApplications/**
---

# DDD Backend Slice

Adds a vertical slice (command or query) to an existing aggregate. Everything goes through Wolverine: the controller calls `_bus.InvokeCommandAsync(...)` or `_bus.InvokeQueryAsync(...)`, the message runs through the pipeline (`TransactionMiddleware → LoggingMiddleware → PerformanceMiddleware → ValidationMiddleware`, see ADR-0004), then the handler. Handlers are discovered by convention (`UseBuildingBlocksPipeline`), validators by `AddBoundedContext`. Never register either by hand.

## Conventions
- One file per operation under `Core/<Context>/<Context>.Application/<Aggregates>/Commands/` or `.../Queries/`.
  - Commands: `Create<Aggregate>Command.cs` (record + request/response + validators) **and** `Create<Aggregate>CommandHandler.cs` (handler in its own file). Mirror the live `CreatePatientCommand` split.
  - Queries: `Get<Aggregate>Query.cs` (record + validator) and `Get<Aggregate>QueryHandler.cs`.
- **Commands** are `public record X(...) : Command<TResponse>` (`BuildingBlocks.Application.Cqrs`). `TransactionMiddleware` wraps each one in its own transaction, unless `SkipTransaction` is true. `SkipTransaction` is `protected init` (`Cqrs/Command.cs:17`), so only the command type itself can opt out; a caller cannot.
  - A command handler must not dispatch another transactional command. The inner one would run in its own scope and transaction, so `TransactionMiddleware` rejects it with `InvalidOperationException` and the outer transaction is marked rollback-only, even if the handler catches the exception (`Middleware/TransactionMiddleware.cs`).
  - A command handler must not call `_bus.InvokeQueryAsync` either. `QueryInsideTransactionGuard` (`Middleware/QueryInsideTransactionGuard.cs`) throws `InvalidOperationException` and marks the outer transaction rollback-only, so the command rolls back even if the handler catches the exception. Read through the handler's `_uow` instead.
  - To run several commands, use `OrchestrationCommand<TResponse>` (no transaction of its own; its handler only dispatches children, and each child gets its own transaction). Queries dispatched from an orchestration, a consumer or a controller are allowed.
- **Queries** are `public record X : Query<TResponse>` with `{ get; init; }` properties. Read-only, NOT transactional, never retried.
- **Handlers** are `public class X` with no interface. The class must be `public` (Wolverine's generated code calls it), its name ends in `Handler`, and its method is `Handle` (or `HandleAsync`) with the message as the first parameter. Constructor-inject `IUnitOfWork` only; Wolverine resolves any other parameters (`IMessageBus`, `CancellationToken`) from the message's scope.
- **Command validators** that gate by role inherit `UserValidator<TCommand>` (`BuildingBlocks.Application.Validators`) — pass `ICurrentUser` + role groups to the base ctor. A failing role check raises `ErrorCode.Forbidden` → HTTP 403.
- **Request/field validators** inherit `AbstractValidator<TRequest>`. **Query validators** inherit `AbstractValidator<TQuery>` (no role gate) and may inject `IUnitOfWork` for async checks (e.g. existence).
- Validators are `internal`. `AddValidatorsFromAssembly(..., includeInternalTypes: true)` registers them, and the test projects see them via `InternalsVisibleTo` in the Application csproj.
- Error codes: `.WithErrorCode(ErrorCode.X.Value).WithMessage(ErrorCode.X.Message)`. `.Value` is already `ERR_`-prefixed.
- Persistence: `_uow.RepositoryFor<T>()` for `Add`/`Remove`/`GetByIdAsync`/`ExistsAsync`/`FirstOrDefaultAsDtoAsync<TDto>`/`GetAllAsDtosAsync<TDto>`, then `await _uow.SaveChangesAsync(ct)` (one call per handler; domain events dispatch inside it).
- Writes go through the entity's static `Create(...)` / named mutators — never property-bag construction.
- **Command responses** inherit `SuccessOrFailureDto` (`Success`, `Message`) plus any ids. **Query responses** are DTOs / nullable DTOs.
- Build with `dotnet build DDD.sln`.

## Step 1 — Clarify scope
- Single operation or full CRUD bundle? (For a bundle, repeat Steps 2–4 per operation.)
- Command (mutates, POST/PUT/DELETE) or query (reads, GET)?
- For a command: which roles may perform it? What does the request contain, what does it return?
- For a query: what filter, what DTO shape?

## Step 2 — Command slice

`<Aggregates>/Commands/Create<Aggregate>Command.cs`:

```csharp
using Auth;
using BuildingBlocks.Application.Auth;
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Dtos;
using BuildingBlocks.Application.Validators;
using BuildingBlocks.Enumerations;
using FluentValidation;
using FluentValidation.Validators;
using <Context>.Domain.<Aggregates>;

namespace <Context>.Application.<Aggregates>.Commands;

public record Create<Aggregate>Command(Create<Aggregate>Request <Aggregate>) : Command<Create<Aggregate>CommandResponse>;

public class Create<Aggregate>Request
{
    public string Name { get; set; }
    public string Status { get; set; }
}

public class Create<Aggregate>CommandResponse : SuccessOrFailureDto
{
    public Guid <Aggregate>Id { get; set; }
}

#region Validators
internal class Create<Aggregate>CommandValidator : UserValidator<Create<Aggregate>Command>
{
    public Create<Aggregate>CommandValidator(
        ICurrentUser currentUser,
        IValidator<Create<Aggregate>Request> requestValidator)
        // Role groups: outer = OR, inner = AND. Here: Nurse OR Doctor OR Admin.
        : base(currentUser, new[] { AppRoles.Nurse }, new[] { AppRoles.Doctor }, new[] { AppRoles.Admin })
    {
        RuleFor(c => c.<Aggregate>).Cascade(CascadeMode.Stop)
            .NotNull()
            .SetValidator(requestValidator);
    }
}

internal class Create<Aggregate>RequestValidator : AbstractValidator<Create<Aggregate>Request>
{
    public Create<Aggregate>RequestValidator()
    {
        RuleFor(r => r.Name)
            .NotEmpty()
            .WithErrorCode(ErrorCode.Required.Value)
            .WithMessage(ErrorCode.Required.Message);

        RuleFor(r => r.Status)
            .Must(<Aggregate>Status.IsInEnum)
            .WithErrorCode(ErrorCode.InvalidStatus.Value)
            .WithMessage(ErrorCode.InvalidStatus.Message);
    }
}
#endregion
```

Handler — `<Aggregates>/Commands/Create<Aggregate>CommandHandler.cs`:

```csharp
using BuildingBlocks.Application.Interfaces;
using <Context>.Domain.<Aggregates>;

namespace <Context>.Application.<Aggregates>.Commands;

public class Create<Aggregate>CommandHandler
{
    private readonly IUnitOfWork _uow;
    public Create<Aggregate>CommandHandler(IUnitOfWork uow) => _uow = uow;

    public async Task<Create<Aggregate>CommandResponse> Handle(Create<Aggregate>Command cmd, CancellationToken ct)
    {
        var req = cmd.<Aggregate>;
        var status = <Aggregate>Status.FromName(req.Status);
        var entity = <Aggregate>.Create(req.Name, status);

        _uow.RepositoryFor<<Aggregate>>().Add(entity);
        await _uow.SaveChangesAsync(ct); // dispatches domain events, then SaveChanges

        return new Create<Aggregate>CommandResponse
        {
            Success = true,
            Message = "<Aggregate> successfully created",
            <Aggregate>Id = entity.Id,
        };
    }
}
```

**State-change command** (id only) — load, mutate, save. The live `SuspendPatientCommand` has this shape:

```csharp
public record Suspend<Aggregate>Command : Command<Suspend<Aggregate>CommandResponse>
{
    public Guid Id { get; init; }
}

// handler:
var entity = await _uow.RepositoryFor<<Aggregate>>().GetByIdAsync(cmd.Id, ct);
entity!.Suspend();                 // validator already confirmed it exists
await _uow.SaveChangesAsync(ct);
return new() { Success = true, Message = "<Aggregate> suspended" };
```

Validate existence in the validator so the handler can assume the entity is present:

```csharp
internal class Suspend<Aggregate>CommandValidator : UserValidator<Suspend<Aggregate>Command>
{
    private readonly IUnitOfWork _uow;
    public Suspend<Aggregate>CommandValidator(ICurrentUser currentUser, IUnitOfWork uow)
        : base(currentUser, new[] { AppRoles.Doctor }, new[] { AppRoles.Admin })
    {
        _uow = uow;
        RuleFor(c => c.Id)
            .MustAsync((id, ct) => _uow.RepositoryFor<<Aggregate>>().ExistsAsync(id, ct))
            .WithErrorCode(ErrorCode.NotFound.Value)
            .WithMessage(ErrorCode.NotFound.Message);
    }
}
```

## Step 3 — Query slice

`<Aggregates>/Queries/Get<Aggregate>Query.cs`:

```csharp
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Enumerations;
using FluentValidation;
using <Context>.Application.<Aggregates>.Dtos;
using <Context>.Domain.<Aggregates>;

namespace <Context>.Application.<Aggregates>.Queries;

public record Get<Aggregate>Query : Query<<Aggregate>Dto?>
{
    public Guid Id { get; init; }
}

#region Validators
internal class Get<Aggregate>QueryValidator : AbstractValidator<Get<Aggregate>Query>
{
    private readonly IUnitOfWork _uow;
    public Get<Aggregate>QueryValidator(IUnitOfWork uow)
    {
        _uow = uow;
        RuleFor(q => q.Id)
            .MustAsync((id, ct) => _uow.RepositoryFor<<Aggregate>>().ExistsAsync(id, ct))
            .WithErrorCode(ErrorCode.NotFound.Value)
            .WithMessage(ErrorCode.NotFound.Message);
    }
}
#endregion
```

Handler — `<Aggregates>/Queries/Get<Aggregate>QueryHandler.cs`:

```csharp
using BuildingBlocks.Application.Interfaces;
using <Context>.Application.<Aggregates>.Dtos;
using <Context>.Domain.<Aggregates>;

namespace <Context>.Application.<Aggregates>.Queries;

public class Get<Aggregate>QueryHandler
{
    private readonly IUnitOfWork _uow;
    public Get<Aggregate>QueryHandler(IUnitOfWork uow) => _uow = uow;

    public Task<<Aggregate>Dto?> Handle(Get<Aggregate>Query query, CancellationToken ct) =>
        _uow.RepositoryFor<<Aggregate>>()
            .FirstOrDefaultAsDtoAsync<<Aggregate>Dto>(e => e.Id == query.Id, ct);
}
```

List query — `Get<Aggregate>sQuery : Query<IEnumerable<<Aggregate>Dto>>` with optional filter props; handler uses `GetAllAsDtosAsync<<Aggregate>Dto>(filter, ct)`. `FirstOrDefaultAsDtoAsync` / `GetAllAsDtosAsync` project via the DTO's static `Project` expression — pure reads, no entity materialization.

### Composed queries across aggregates (`IQueryExecutor`)

When a screen needs data from several aggregates of one context, compose the `IQueryable`s yourself and project straight to the DTO. Do not fetch per entity and stitch in memory.

- Get each side with `_uow.RepositoryFor<T>().GetAll(filter)`, then `join` / `Where` / `select` over them.
- Application may not reference EF Core, so EF's `ToListAsync` and friends are not available. Inject `IQueryExecutor` (`BuildingBlocks.Application/Interfaces`) next to `IUnitOfWork` and run the query through it: `ToListAsync`, `FirstOrDefaultAsync`, `CountAsync`, `AnyAsync`. It delegates to EF's async operators and falls back to the synchronous operator for in-memory queryables, so the same handler is unit-testable with a plain `List<T>.AsQueryable()`.
- **Same DbContext only.** A join is translated to one SQL query, so every repository in it must belong to the same context. Each WebApi hosts exactly one context (Scheduling.WebApi has `SchedulingDbContext`, Billing.WebApi has `BillingDbContext`), so a join across bounded contexts is impossible. Use integration events to bring data across contexts.
- Project to a DTO or anonymous shape in the `select`, so no entities are materialised and nothing is tracked.
- `IQueryExecutor` is registered once, next to `IUnitOfWork`, in each `Add<Context>Infrastructure`. Handlers get it by constructor injection; no extra wiring per slice.
- Do not use it from a command handler to dispatch queries. Inside a transactional command, run the composed query through the same `IUnitOfWork` and `IQueryExecutor` directly, never via `InvokeQueryAsync`.

```csharp
using BuildingBlocks.Application.Interfaces;
using <Context>.Domain.<Aggregates>;

namespace <Context>.Application.<Aggregates>.Queries;

public class GetPatientAppointmentLinesQueryHandler
{
    private readonly IUnitOfWork _uow;
    private readonly IQueryExecutor _query;

    public GetPatientAppointmentLinesQueryHandler(IUnitOfWork uow, IQueryExecutor query) => (_uow, _query) = (uow, query);

    public async Task<IReadOnlyList<AppointmentLineDto>> Handle(GetPatientAppointmentLinesQuery query, CancellationToken ct)
    {
        var lines =
            from appointment in _uow.RepositoryFor<Appointment>().GetAll(a => a.PatientId == query.PatientId)
            join patient in _uow.RepositoryFor<Patient>().GetAll() on appointment.PatientId equals patient.Id
            orderby appointment.StartsAt
            select new AppointmentLineDto(appointment.StartsAt, patient.LastName, appointment.Reason);

        return await _query.ToListAsync(lines, ct);
    }
}
```

(`Appointment` is illustrative: Scheduling currently has only the `Patient` aggregate. Two aggregates of the same context are what a join needs.)

## Step 4 — Register the endpoint

Add an action to the aggregate's controller (`WebApplications/<Context>.WebApi/Controllers/<Aggregate>sController.cs`). The controller injects `IMessageBus` and uses the `InvokeCommandAsync` / `InvokeQueryAsync` helpers from `BuildingBlocks.Infrastructure.Wolverine`:

```csharp
using BuildingBlocks.Infrastructure.Wolverine;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wolverine;

namespace <Context>.WebApi.Controllers;

[Route("api/[controller]")]
[Authorize]
[ApiController]
public class <Aggregate>sController : ControllerBase
{
    private readonly IMessageBus _bus;
    public <Aggregate>sController(IMessageBus bus)
    {
        _bus = bus;
    }

    [HttpGet("{id}")]
    [ProducesResponseType<<Aggregate>Dto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Get<Aggregate>Async(Guid id)
    {
        var dto = await _bus.InvokeQueryAsync(new Get<Aggregate>Query { Id = id });
        return Ok(dto);
    }

    [HttpPost("")]
    [ProducesResponseType<Create<Aggregate>CommandResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create<Aggregate>Async(Create<Aggregate>Request request)
    {
        var response = await _bus.InvokeCommandAsync(new Create<Aggregate>Command(request));
        return CreatedAtAction(nameof(Get<Aggregate>Async), new { id = response.<Aggregate>Id }, response);
    }

    [HttpPost("{id}/suspend")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Suspend<Aggregate>Async(Guid id) =>
        Ok(await _bus.InvokeCommandAsync(new Suspend<Aggregate>Command { Id = id }));
}
```

Use `InvokeCommandAsync` / `InvokeQueryAsync`, not `InvokeAsync<T>`. Their response type comes from the command or query, so a wrong `T` cannot compile into a `null` result.

No try/catch and no manual validation: `ValidationException` from the pipeline is caught by `ExceptionToJsonFilter` (registered globally in `Program.cs`) and rendered as `{ errors: [{ code, message }], warnings: [] }` with status 400, or 403 when a failure carries `ERR_FORBIDDEN`. The class-level `[Authorize]` enforces authentication; per-operation **role** rules live in the command validator.

## Step 5 — If the entity/schema changed, generate a migration

If this slice added a field, index, or constraint to the entity / its `IEntityTypeConfiguration`, run `ddd-ef-migration`. Pure read slices and slices over an unchanged schema need no migration.

## Step 6 — Verify

`dotnet build DDD.sln`, then add tests: `ddd-backend-unit-test` for the validator (mocked `IUnitOfWork`) and `ddd-backend-integration-test` for the handler (real SQLite, through the Wolverine pipeline).
