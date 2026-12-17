# Commands and Command Handlers

> **Note:** This tutorial was written with MediatR. MediatR was replaced by an in-house mediator with the same interfaces (`BuildingBlocks.Application/Mediation`), so the code below applies with `using BuildingBlocks.Application.Mediation;`. See [ADR-0005](../adr/0005-in-house-mediator-and-framework-switch.md).

## What Are Commands?

Commands represent an **intent to change** the system state. They're named imperatively (verb + noun).

```csharp
CreatePatientCommand      // Intent: Create a new patient
SuspendPatientCommand     // Intent: Suspend an existing patient
ActivatePatientCommand    // Intent: Activate an existing patient
DeletePatientCommand      // Intent: Soft-delete an existing patient
UpdateContactInfoCommand  // Intent: Update patient's contact information
```

---

## What You Need To Do

### Step 1: Create SuccessOrFailureDto Base Class

Location: `BuildingBlocks/BuildingBlocks.Application/Dtos/SuccessOrFailureDto.cs`

```csharp
namespace BuildingBlocks.Application.Dtos;

public class SuccessOrFailureDto
{
    public bool Success { get; set; }
    public string Message { get; set; }

    /// <summary>
    /// Update this dto with values of another dto.
    /// Useful for combining results from multiple operations.
    /// </summary>
    public void Update(SuccessOrFailureDto dto)
    {
        Success = Success && dto.Success;
        Message = string.IsNullOrWhiteSpace(Message)
            ? dto.Message
            : string.Join("\r\n", Message, dto.Message);
    }
}
```

**Key points:**
- Base class for all command responses
- `Success` - indicates if operation succeeded
- `Message` - human-readable result message
- `Update()` - combines multiple results (ANDs success, concatenates messages)

### Step 2: Create the Commands folder structure

Location: `Core/Scheduling/Scheduling.Application/Patients/Commands/`

```
Scheduling.Application/
└── Patients/
    ├── Commands/
    │   ├── CreatePatientCommand.cs        # command, request, response and validators
    │   ├── CreatePatientCommandHandler.cs
    │   ├── SuspendPatientCommand.cs
    │   ├── SuspendPatientCommandHandler.cs
    │   ├── ActivatePatientCommand.cs
    │   ├── ActivatePatientCommandHandler.cs
    │   ├── DeletePatientCommand.cs
    │   └── DeletePatientCommandHandler.cs
    ├── Dtos/
    └── Queries/
```

**Note:** The commands folder is flat: one command file (with its request, response and validators) and one handler file per operation. There is no per-command subfolder.

### Step 3: Create Request DTO, Command, and Response

Location: `Core/Scheduling/Scheduling.Application/Patients/Commands/CreatePatientCommand.cs`

```csharp
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Dtos;

namespace Scheduling.Application.Patients.Commands;

// Command - immutable record wrapping the request
public record CreatePatientCommand(CreatePatientRequest Patient) : Command<CreatePatientCommandResponse>;

// Request DTO - input from API
public class CreatePatientRequest
{
    public string FirstName { get; set; }
    public string LastName { get; set; }
    public string Email { get; set; }
    public DateTime DateOfBirth { get; set; }
    public string? PhoneNumber { get; set; }
    public string Status { get; set; }   // PatientStatus name, e.g. "Active"; validated, then parsed in the handler
}

// Response DTO - inherits from SuccessOrFailureDto
public class CreatePatientCommandResponse : SuccessOrFailureDto
{
    public Guid PatientId { get; set; }
}
```

Simplified version: the current file also contains the validators (`CreatePatientCommandValidator`, `CreatePatientRequestValidator`), see Phase 3, [04-validation.md](./04-validation.md).

**Key points:**
- `CreatePatientRequest` - input DTO from API
- `CreatePatientCommand` - immutable record wrapping the request
- `CreatePatientCommandResponse` - inherits `SuccessOrFailureDto`, adds entity-specific data
- Response includes `Success`, `Message`, and the created entity's `PatientId` (Guid)

### Step 4: Create CreatePatientCommandHandler

Location: `Core/Scheduling/Scheduling.Application/Patients/Commands/CreatePatientCommandHandler.cs`

```csharp
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Mediation;
using Scheduling.Domain.Patients;

namespace Scheduling.Application.Patients.Commands;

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
        var patient = Patient.Create(request.FirstName, request.LastName, request.Email, request.DateOfBirth, request.PhoneNumber, status);
        _uow.RepositoryFor<Patient>().Add(patient);

        // Domain event handler (PatientCreatedEventHandler) queues the integration event
        await _uow.SaveChangesAsync(cancellationToken);

        return new CreatePatientCommandResponse
        {
            Success = true,
            Message = "Patient successfully created",
            PatientId = patient.Id
        };
    }
}
```

**Key points:**
- Implements `IRequestHandler<TRequest, TResponse>` (in-house mediator, `BuildingBlocks.Application.Mediation`)
- Injects `IUnitOfWork` only (no `IMediator` needed)
- Returns `CreatePatientCommandResponse` inheriting from `SuccessOrFailureDto`
- Response includes success status, message, and the created entity's ID (Guid)
- `Patient.Create` adds `PatientCreatedEvent` to the entity. `SaveChangesAsync` dispatches it to `PatientCreatedEventHandler` **before** the database save, and that handler queues the integration event (see [Phase 2 – Domain event dispatching](../phase-2-ef-core/04-domain-event-dispatching.md))

### Step 5: Create SuspendPatientCommand

Location: `Core/Scheduling/Scheduling.Application/Patients/Commands/SuspendPatientCommand.cs`

```csharp
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Dtos;

namespace Scheduling.Application.Patients.Commands;

public record SuspendPatientCommand : Command<SuspendPatientCommandResponse>
{
    public Guid Id { get; init; }
}

public class SuspendPatientCommandResponse : SuccessOrFailureDto { }
```

The command carries the patient id as an `init` property, not a positional parameter. The existence check (`ErrorCode.NotFound`) and the role check live in the validator (`SuspendPatientCommandValidator`), so the handler does not need a not-found branch.

### Step 6: Create SuspendPatientCommandHandler

Location: `Core/Scheduling/Scheduling.Application/Patients/Commands/SuspendPatientCommandHandler.cs`

```csharp
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Mediation;
using Scheduling.Domain.Patients;

namespace Scheduling.Application.Patients.Commands;

internal class SuspendPatientCommandHandler : IRequestHandler<SuspendPatientCommand, SuspendPatientCommandResponse>
{
    private readonly IUnitOfWork _uow;

    public SuspendPatientCommandHandler(IUnitOfWork unitOfWork)
    {
        _uow = unitOfWork;
    }

    public async Task<SuspendPatientCommandResponse> Handle(SuspendPatientCommand cmd, CancellationToken cancellationToken)
    {
        var patient = await _uow.RepositoryFor<Patient>().GetByIdAsync(cmd.Id, cancellationToken);

        patient!.Suspend();   // the validator has already confirmed the patient exists

        // Domain event handler (PatientSuspendedEventHandler) queues the integration event
        await _uow.SaveChangesAsync(cancellationToken);

        return new SuspendPatientCommandResponse
        {
            Success = true,
            Message = "Patient successfully suspended"
        };
    }
}
```

Simplified/early version of the real file `Core/Scheduling/Scheduling.Application/Patients/Commands/SuspendPatientCommandHandler.cs`; the handler is `internal`.

> **Not in the codebase (illustrative):** an earlier draft of this tutorial threw a `PatientNotFoundException` from the handler. The project does not use that pattern: a missing patient is reported as a validation failure (`ErrorCode.NotFound`) before the handler runs.

### Step 7: UpdateContactInfoCommand (illustrative — not in the codebase)

The following is an illustrative sketch of a contact-update command. It is not part of the Scheduling context as built.

```csharp
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Dtos;

namespace Scheduling.Application.Patients.Commands.UpdateContactInfo;

public record UpdateContactInfoCommand(
    Guid PatientId,
    string? NewEmail,
    string? NewPhoneNumber
) : Command<UpdateContactInfoCommandResponse>;

public class UpdateContactInfoCommandResponse : SuccessOrFailureDto { }
```

### Step 8: UpdateContactInfoCommandHandler (illustrative — not in the codebase)

```csharp
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Mediation;
using Scheduling.Domain.Patients;

namespace Scheduling.Application.Patients.Commands.UpdateContactInfo;

public class UpdateContactInfoCommandHandler : IRequestHandler<UpdateContactInfoCommand, UpdateContactInfoCommandResponse>
{
    private readonly IUnitOfWork _unitOfWork;

    public UpdateContactInfoCommandHandler(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<UpdateContactInfoCommandResponse> Handle(UpdateContactInfoCommand command, CancellationToken cancellationToken)
    {
        var patient = await _unitOfWork.RepositoryFor<Patient>()
            .GetByIdAsync(command.PatientId, cancellationToken);

        patient!.UpdateContactInfo(command.NewEmail!, command.NewPhoneNumber);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new UpdateContactInfoCommandResponse { Success = true, Message = "Contact info updated" };
    }
}
```

### Step 9: Register the mediator and handlers

Location: `Core/Scheduling/Scheduling.Application/ServiceCollectionExtensions.cs`

```csharp
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Scheduling.Application;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSchedulingApplication(this IServiceCollection services)
    {
        services.AddBoundedContext(typeof(ServiceCollectionExtensions).Assembly);

        return services;
    }
}
```

`AddBoundedContext` (`BuildingBlocks/BuildingBlocks.Application/BuildingBlocksServiceCollectionExtensions.cs`) registers the mediator (`IMediator`), the domain-event dispatcher, every `IRequestHandler<,>` and `IDomainEventHandler<>` in the assembly, and every FluentValidation validator (internal ones included). It does not register pipeline behaviors: the host calls `AddDefaultPipelineBehaviors()` separately (see [05-pipeline-behaviors.md](./05-pipeline-behaviors.md)).

### Step 10: Configure ASP.NET Core

By default, ASP.NET Core strips the "Async" suffix from action method names. To use `nameof(GetPatientAsync)` in `CreatedAtAction`, disable this:

Location: `WebApplications/Scheduling.WebApi/Program.cs`

```csharp
builder.Services.AddControllers(options =>
{
    options.SuppressAsyncSuffixInActionNames = false;
})
.AddJsonOptions(options =>
{
    options.JsonSerializerOptions.Converters.Add(new SmartEnumJsonConverterFactory());
});
```

### Step 11: Update the Controller

Location: `WebApplications/Scheduling.WebApi/Controllers/PatientsController.cs`

Simplified/early version. The current controller also has `GetAllPatientsAsync`, suspend/activate/delete endpoints and a controller-level `[Authorize]`.

```csharp
using Microsoft.AspNetCore.Mvc;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Mediation;
using Scheduling.Application.Patients.Commands;
using Scheduling.Application.Patients.Dtos;
using Scheduling.Application.Patients.Queries;

namespace Scheduling.WebApi.Controllers;

[Route("api/[controller]")]
[ApiController]
public class PatientsController : ControllerBase
{
    private readonly IMediator _mediator;

    public PatientsController(IUnitOfWork uow, IMediator mediator)
    {
        _mediator = mediator;
    }

    [HttpGet("{patientId}")]
    [ProducesResponseType<PatientDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPatientAsync(Guid patientId)
    {
        var response = await _mediator.Send(new GetPatientQuery { Id = patientId });
        return Ok(response);
    }

    [HttpPost("")]
    [ProducesResponseType<CreatePatientCommandResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreatePatientAsync(CreatePatientRequest request)
    {
        var response = await _mediator.Send(new CreatePatientCommand(request));
        return CreatedAtAction(nameof(GetPatientAsync), new { patientId = response.PatientId }, response);
    }
}
```

**Key points:**
- Controller constructor takes `IUnitOfWork` and `IMediator`, but stores only `IMediator`
- Controller receives request DTO, wraps in command, dispatches to the mediator
- Returns `CreatePatientCommandResponse` with `Success`, `Message`, and `PatientId` (Guid)
- Uses `CreatedAtAction` with `nameof()` for type-safe action references
- Query endpoints use `GetPatientQuery` dispatched through the mediator
- `SuppressAsyncSuffixInActionNames = false` allows `nameof(GetPatientAsync)` to work

---

## Command Response Pattern

### SuccessOrFailureDto Base Class

All command responses inherit from `SuccessOrFailureDto`:

```csharp
public class CreatePatientCommandResponse : SuccessOrFailureDto
{
    public Guid PatientId { get; set; }
}

public class SuspendPatientCommandResponse : SuccessOrFailureDto
{
    // No additional data needed
}

public class ActivatePatientCommandResponse : SuccessOrFailureDto
{
    // No additional data needed
}

public class DeletePatientCommandResponse : SuccessOrFailureDto
{
    // No additional data needed
}
```

### Combining Multiple Results

Use the `Update()` method when a handler performs multiple operations:

```csharp
public async Task<BatchOperationResponse> Handle(BatchOperationCommand cmd, CancellationToken ct)
{
    var response = new BatchOperationResponse { Success = true };

    foreach (var item in cmd.Items)
    {
        var result = await ProcessItem(item);
        response.Update(result);  // ANDs success, concatenates messages
    }

    return response;
}
```

**How `Update()` works:**
- `Success = Success && dto.Success` - All must succeed for overall success
- `Message` - Concatenates with newline separator

### JSON Response Example

```json
{
    "success": true,
    "message": "Patient successfully created",
    "patientId": "5affa374-ca0c-43c2-8266-078c20ae50ce"
}
```

---

## Command Design Guidelines

The snippets in this section are generic illustrations (`CreateAppointmentCommand`, `BatchOperationCommand`, and so on are illustrative — not in the codebase).

### 1. Commands Are Immutable

Use `record` types:

```csharp
// GOOD - immutable record
public record CreatePatientCommand(string Name) : IRequest<Guid>;

// BAD - mutable class
public class CreatePatientCommand : IRequest<Guid>
{
    public string Name { get; set; }  // Mutable!
}
```

### 2. Commands Should Be Self-Contained

Include everything needed:

```csharp
// GOOD - self-contained
public record CreateAppointmentCommand(
    Guid PatientId,
    Guid DoctorId,
    DateTime ScheduledAt,
    string Reason
) : IRequest<Guid>;

// BAD - requires external context
public record CreateAppointmentCommand(DateTime ScheduledAt) : IRequest<Guid>;
// Where does PatientId come from?
```

### 3. Handlers Should Be Focused

One command = one handler = one operation:

```csharp
// GOOD - focused handler
public class CreatePatientCommandHandler : IRequestHandler<CreatePatientCommand, Guid>
{
    public async Task<Guid> Handle(CreatePatientCommand cmd, CancellationToken ct)
    {
        var patient = Patient.Create(...);
        _unitOfWork.RepositoryFor<Patient>().Add(patient);
        await _unitOfWork.SaveChangesAsync(ct);
        return patient.Id;
    }
}

// BAD - doing too much
public class CreatePatientCommandHandler : IRequestHandler<CreatePatientCommand, Guid>
{
    public async Task<Guid> Handle(CreatePatientCommand cmd, CancellationToken ct)
    {
        var patient = Patient.Create(...);
        _unitOfWork.RepositoryFor<Patient>().Add(patient);
        await _unitOfWork.SaveChangesAsync(ct);

        // Side effects in handler - should be in event handler!
        await _emailService.SendWelcomeEmail(patient.Email);
        await _analyticsService.TrackPatientCreation(patient.Id);

        return patient.Id;
    }
}
```

### 4. FluentValidation Validates, Domain Behaves

```csharp
// GOOD - FluentValidation handles all input validation
// Handler trusts data is valid by the time it runs
public async Task<Guid> Handle(CreatePatientCommand cmd, CancellationToken ct)
{
    var req = cmd.Request;
    var patient = Patient.Create(req.FirstName!, req.Email!, ...);  // Data guaranteed valid
    ...
}

// GOOD - Domain focuses on behavior
public void Suspend()
{
    if (Status == PatientStatus.Suspended)
        return; // Idempotent state transition
    Status = PatientStatus.Suspended;
}

public void Activate()
{
    if (Status == PatientStatus.Active)
        return; // Idempotent state transition
    Status = PatientStatus.Active;
}
```

---

## Testing Commands

Integration tests with MSTest, Shouldly, and NBuilder:

Abridged from `Core/Scheduling/Scheduling.Domain.Tests/ApplicationTests/HandlerTests/CreatePatientCommandHandlerTests.cs`:

```csharp
[TestClass]
public class CreatePatientCommandHandlerTests : SchedulingDbTestBase
{
    [TestMethod]
    public async Task Handle_Should_CreatePatient_ForValidRequest()
    {
        // Arrange
        var request = Builder<CreatePatientRequest>.CreateNew()
            .With(p => p.FirstName = "John")
            .With(p => p.LastName = "Doe")
            .With(p => p.Email = "john.doe@example.com")
            .With(p => p.DateOfBirth = new DateTime(1990, 1, 15))
            .With(p => p.PhoneNumber = "+1234567890")
            .With(p => p.Status = PatientStatus.Active.Name)
            .Build();

        // Act
        var response = await GetMediator().Send(new CreatePatientCommand(request));

        // Assert
        response.Success.ShouldBeTrue();
        response.PatientId.ShouldNotBe(Guid.Empty);

        // Verify persisted to database
        var reloadedPatient = await Uow.RepositoryFor<Patient>().GetByIdAsync(response.PatientId);
        reloadedPatient!.FirstName.ShouldBe("John");
        reloadedPatient.Status.ShouldBe(PatientStatus.Active);
    }
}
```

**Key points:**
- Extends `SchedulingDbTestBase` (which extends generic `TestBase<SchedulingDbContext>`)
- Uses NBuilder for test data construction
- Uses Shouldly for fluent assertions
- `Status` must be set: the request validator requires a valid `PatientStatus` name
- Each test gets a fresh SQLite in-memory database and no outer transaction. Each command runs in its own transaction (`TransactionBehavior`) that really commits or rolls back
- Full integration tests through the mediator pipeline, including the validation and role checks

---

## Verification Checklist

- [x] `SuccessOrFailureDto` base class exists in `BuildingBlocks.Application`
- [x] `CreatePatientRequest` DTO class created (inline with command)
- [x] `CreatePatientCommand` record wraps the request DTO
- [x] `CreatePatientCommandResponse` inherits from `SuccessOrFailureDto`
- [x] `CreatePatientCommandHandler` implements `IRequestHandler` and returns response
- [x] `SuspendPatientCommand` class created
- [x] `SuspendPatientCommandHandler` implements `IRequestHandler`
- [x] `ActivatePatientCommand` class created
- [x] `ActivatePatientCommandHandler` implements `IRequestHandler`
- [x] `DeletePatientCommand` class created
- [x] `DeletePatientCommandHandler` implements `IRequestHandler`
- [x] Mediator registered in DI
- [x] `SuppressAsyncSuffixInActionNames = false` configured
- [x] Controller receives request DTO, wraps in command
- [x] Handlers inject `IUnitOfWork`; integration events are queued by domain-event handlers, not by command handlers
- [x] FluentValidation validates (not domain)

---

## Folder Structure After This Step

Commands, requests, responses, and validators are all in the same file:

```
Core/Scheduling/
+-- Scheduling.Domain/
|   +-- Patients/
|       +-- Patient.cs
|       +-- PatientStatus.cs
+-- Scheduling.Application/
    +-- Patients/
    |   +-- Commands/
    |   |   +-- CreatePatientCommand.cs
    |   |   +-- CreatePatientCommandHandler.cs
    |   |   +-- SuspendPatientCommand.cs
    |   |   +-- SuspendPatientCommandHandler.cs
    |   |   +-- ActivatePatientCommand.cs
    |   |   +-- ActivatePatientCommandHandler.cs
    |   |   +-- DeletePatientCommand.cs
    |   |   +-- DeletePatientCommandHandler.cs
    |   +-- Dtos/
    |       +-- PatientDto.cs
    +-- ServiceCollectionExtensions.cs

Shared/
+-- IntegrationEvents/
    +-- Scheduling/
        +-- PatientCreatedIntegrationEvent.cs
        +-- PatientSuspendedIntegrationEvent.cs
        +-- PatientActivatedIntegrationEvent.cs
        +-- PatientDeletedIntegrationEvent.cs
```

**Note:** All related types (Command, Request DTO, Response DTO, Validators) are in the same file, organized with `#region Validators`. This keeps related code together and makes it easier to understand the full contract.

**Integration events** are queued by domain-event handlers (for example `PatientCreatedEventHandler`) via `_unitOfWork.QueueIntegrationEvent()`. They are written to the outbox during `SaveChangesAsync()` and delivered to the broker after the transaction commits.

---

→ Next: [03-queries-and-handlers.md](./03-queries-and-handlers.md) - Implementing the read side
