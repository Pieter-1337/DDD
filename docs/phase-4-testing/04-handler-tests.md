# Handler Tests

## Overview

Handler tests are **integration tests** that verify the full command/query pipeline including:
- Command/Query handlers
- Database persistence
- Domain logic
- Wolverine pipeline (transaction, logging, performance and validation middleware)

They use a real SQLite in-memory database with a fresh database per test for isolation.

---

## Step 1: Create Bounded Context Database Test Base

Each bounded context creates its own database test base extending `TestBase<TContext>`.

Location: `Core/Scheduling/Scheduling.Domain.Tests/SchedulingDbTestBase.cs`

```csharp
using BuildingBlocks.Tests;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using Scheduling.Application;
using Scheduling.Infrastructure.Persistence;

namespace Scheduling.Tests;

public class SchedulingDbTestBase : TestBase<SchedulingDbContext>
{
    protected override void RegisterBoundedContextServices(IServiceCollection services)
    {
        services.AddSchedulingApplication();
    }

    protected override Assembly[] HandlerAssemblies =>
    [
        typeof(Scheduling.Application.ServiceCollectionExtensions).Assembly
    ];
}
```

### What This Provides

| Feature | Description |
|---------|-------------|
| **Real SQLite database** | In-memory, schema created automatically |
| **Real `IUnitOfWork`** | Actual persistence, not mocked |
| **Wolverine pipeline** | Commands and queries run through the same middleware as production (transaction, logging, performance, validation). One host per test class |
| **Database isolation** | Each test gets a fresh in-memory database, discarded in `TestCleanup`. Commands commit or roll back for real (no outer test transaction) |
| **`InvokeAsync(...)`** | Send commands and queries through the pipeline |
| **`Uow`** | Access repositories directly |
| **`DbContext`** | Direct database access if needed |
| **`PublishedIntegrationEvents`** | Integration events handed to the event bus during the test. The host runs mediator-only with a recording `IEventBus`, so this is an in-memory record, not real outbox storage (durable outbox coverage: `WolverineOutboxDurabilityTests`) |

---

## Step 2: Write Handler Tests

### Test File Location

```
Core/Scheduling/Scheduling.Domain.Tests/
└── ApplicationTests/
    └── HandlerTests/
        ├── CreatePatientCommandHandlerTests.cs
        ├── GetPatientQueryHandlerTests.cs
        └── GetAllPatientsQueryHandlerTests.cs
```

### Example: CreatePatientCommandHandlerTests

```csharp
using BuildingBlocks.Tests;
using FizzWare.NBuilder;
using IntegrationEvents.Scheduling;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Scheduling.Application.Patients.Commands;
using Scheduling.Domain.Patients;
using Shouldly;

namespace Scheduling.Tests.ApplicationTests.HandlerTests;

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

        var command = new CreatePatientCommand(request);

        // Act
        StartStopwatch();
        var response = await InvokeAsync(command);
        StopStopwatch();

        // Assert
        response.ShouldNotBeNull();
        response.Success.ShouldBeTrue();
        response.Message.ShouldNotBeNullOrEmpty();
        response.PatientId.ShouldNotBe(default);

        // Verify persistence
        var reloaded = await Uow.RepositoryFor<Patient>().GetByIdAsync(response.PatientId);
        reloaded.ShouldNotBeNull();
        reloaded!.FirstName.ShouldBe("John");
        reloaded.LastName.ShouldBe("Doe");
        reloaded.Email.ShouldBe("john.doe@example.com");
        reloaded.Status.ShouldBe(PatientStatus.Active);

        ElapsedSeconds().ShouldBeLessThan(1M);
    }

    [TestMethod]
    public async Task Handle_Should_QueuePatientCreatedIntegrationEvent_ForPublishing()
    {
        // Arrange
        var request = Builder<CreatePatientRequest>.CreateNew()
            .With(p => p.FirstName = "John")
            .With(p => p.LastName = "Doe")
            .With(p => p.Email = "john.doe@example.com")
            .With(p => p.DateOfBirth = new DateTime(1990, 1, 15))
            .With(p => p.Status = PatientStatus.Active.Name)
            .Build();

        // Act - command -> PatientCreatedEvent (domain) -> PatientCreatedEventHandler -> IEventBus.PublishAsync (recorded)
        var response = await InvokeAsync(new CreatePatientCommand(request));

        // Assert
        var integrationEvent = PublishedIntegrationEvents.ShouldHaveSingleItem().ShouldBeOfType<PatientCreatedIntegrationEvent>();
        integrationEvent.PatientId.ShouldBe(response.PatientId);
    }

    [TestMethod]
    public async Task Handle_Should_CreatePatient_WithoutPhoneNumber()
    {
        // Arrange
        var request = Builder<CreatePatientRequest>.CreateNew()
            .With(p => p.FirstName = "Jane")
            .With(p => p.LastName = "Smith")
            .With(p => p.Email = "jane.smith@example.com")
            .With(p => p.DateOfBirth = new DateTime(1985, 6, 20))
            .With(p => p.PhoneNumber = null)
            .With(p => p.Status = PatientStatus.Active.Name)
            .Build();

        var command = new CreatePatientCommand(request);

        // Act
        var response = await InvokeAsync(command);

        // Assert
        response.ShouldNotBeNull();
        response.Success.ShouldBeTrue();

        var reloaded = await Uow.RepositoryFor<Patient>().GetByIdAsync(response.PatientId);
        reloaded.ShouldNotBeNull();
        reloaded!.PhoneNumber.ShouldBeNull();
    }

    [TestMethod]
    public async Task Handle_Should_NormalizeEmail_ToLowerCase()
    {
        // Arrange
        var request = Builder<CreatePatientRequest>.CreateNew()
            .With(p => p.FirstName = "Test")
            .With(p => p.LastName = "User")
            .With(p => p.Email = "TEST.USER@EXAMPLE.COM")
            .With(p => p.DateOfBirth = new DateTime(2000, 1, 1))
            .With(p => p.Status = PatientStatus.Active.Name)
            .Build();

        var command = new CreatePatientCommand(request);

        // Act
        var response = await InvokeAsync(command);

        // Assert
        var reloaded = await Uow.RepositoryFor<Patient>().GetByIdAsync(response.PatientId);
        reloaded.ShouldNotBeNull();
        reloaded!.Email.ShouldBe("test.user@example.com");
    }
}
```

`Status` is required by `CreatePatientCommandValidator`, so every create request in a handler test must set it. Without it the pipeline throws `ValidationException` before the handler runs.

### Example: Query Handler Tests

```csharp
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Scheduling.Application.Patients.Commands;
using Scheduling.Application.Patients.Queries;
using Scheduling.Domain.Patients;
using Shouldly;

namespace Scheduling.Tests.ApplicationTests.HandlerTests;

[TestClass]
public class GetPatientQueryHandlerTests : SchedulingDbTestBase
{
    [TestMethod]
    public async Task Handle_Should_ReturnPatient_WhenExists()
    {
        // Arrange - Create a patient first
        var createCommand = new CreatePatientCommand(new CreatePatientRequest
        {
            FirstName = "John",
            LastName = "Doe",
            Email = "john@test.com",
            DateOfBirth = new DateTime(1990, 1, 1),
            Status = PatientStatus.Active.Name
        });
        var createResponse = await InvokeAsync(createCommand);
        var patientId = createResponse.PatientId;

        // Act
        var query = new GetPatientQuery { Id = patientId };
        var result = await InvokeAsync(query);

        // Assert
        result.ShouldNotBeNull();
        result.Id.ShouldBe(patientId);
        result.FirstName.ShouldBe("John");
        result.LastName.ShouldBe("Doe");
    }
}

[TestClass]
public class GetAllPatientsQueryHandlerTests : SchedulingDbTestBase
{
    [TestMethod]
    public async Task Handle_Should_ReturnAllPatients()
    {
        // Arrange - Create multiple patients
        await InvokeAsync(new CreatePatientCommand(new CreatePatientRequest
        {
            FirstName = "John",
            LastName = "Doe",
            Email = "john@test.com",
            DateOfBirth = new DateTime(1990, 1, 1),
            Status = PatientStatus.Active.Name
        }));

        await InvokeAsync(new CreatePatientCommand(new CreatePatientRequest
        {
            FirstName = "Jane",
            LastName = "Smith",
            Email = "jane@test.com",
            DateOfBirth = new DateTime(1985, 5, 15),
            Status = PatientStatus.Active.Name
        }));

        // Act
        var query = new GetAllPatientsQuery();
        var result = await InvokeAsync(query);

        // Assert
        result.ShouldNotBeNull();
        result.Count().ShouldBe(2);
    }

    [TestMethod]
    public async Task Handle_Should_ReturnEmptyList_WhenNoPatients()
    {
        // Act
        var query = new GetAllPatientsQuery();
        var result = await InvokeAsync(query);

        // Assert
        result.ShouldNotBeNull();
        result.ShouldBeEmpty();
    }
}
```

### Validation and Authorization

The snippets below need `using FluentValidation;` (for `ValidationException`) and `using BuildingBlocks.Enumerations;` (for `ErrorCode`).

Validators run inside the pipeline, so a handler test sees the same `ValidationException` that production turns into a 400 (or a 403 for `ERR_FORBIDDEN`). The test user has every role unless the test calls `SetupUserRoles(...)`.

```csharp
[TestMethod]
public async Task Handle_Should_BeRejectedByValidation_WhenPatientDoesNotExist()
{
    var query = new GetPatientQuery { Id = Guid.NewGuid() };

    var exception = await Should.ThrowAsync<ValidationException>(async () => await InvokeAsync(query));

    exception.Errors.ShouldContain(e => e.ErrorCode == ErrorCode.NotFound.Value);
}

[TestMethod]
public async Task Handle_Should_BeForbidden_AndPersistNothing_WhenUserHasNoAllowedRole()
{
    SetupUserRoles("Receptionist");

    var command = new CreatePatientCommand(request);   // request built as in the example above

    var exception = await Should.ThrowAsync<ValidationException>(async () => await InvokeAsync(command));

    exception.Errors.ShouldContain(e => e.ErrorCode == ErrorCode.Forbidden.Value);
    PublishedIntegrationEvents.ShouldBeEmpty();
}
```

---

## Using NBuilder for Test Data

NBuilder helps create test data with fluent syntax:

```csharp
using FizzWare.NBuilder;

// Create a single object
var request = Builder<CreatePatientRequest>.CreateNew()
    .With(p => p.FirstName = "John")
    .With(p => p.LastName = "Doe")
    .With(p => p.Email = "john@test.com")
    .Build();

// Create a list of objects
var requests = Builder<CreatePatientRequest>.CreateListOfSize(10)
    .All()
        .With(p => p.DateOfBirth = new DateTime(1990, 1, 1))
    .TheFirst(5)
        .With(p => p.FirstName = "Active")
    .TheLast(5)
        .With(p => p.FirstName = "Inactive")
    .Build();
```

**Note:** `Entity.Id` is automatically excluded from NBuilder's auto-generation (configured in `TestBase<TContext>`).

---

## Test Patterns

### Arrange-Act-Assert

```csharp
[TestMethod]
public async Task Handle_Should_DoSomething_When_Condition()
{
    // Arrange - Set up test data
    var command = new SomeCommand { /* ... */ };

    // Act - Execute the handler
    var result = await InvokeAsync(command);

    // Assert - Verify expectations
    result.ShouldNotBeNull();
}
```

### Testing Side Effects

```csharp
// Verify database was updated
var reloaded = await Uow.RepositoryFor<Patient>().GetByIdAsync(id);
reloaded.ShouldNotBeNull();
reloaded!.Status.ShouldBe(PatientStatus.Suspended);
```

### Testing with Pre-existing Data

```csharp
[TestMethod]
public async Task Handle_Should_SuspendExistingPatient()
{
    // Arrange - Create existing patient
    var createResponse = await InvokeAsync(new CreatePatientCommand(/* ... */));
    var patientId = createResponse.PatientId;

    // Act - Suspend the patient
    var result = await InvokeAsync(new SuspendPatientCommand { Id = patientId });

    // Assert
    result.Success.ShouldBeTrue();
}
```

---

## Performance Considerations

Handler tests are slower than unit tests because they:
1. Create a SQLite database
2. Run migrations/schema creation
3. Execute actual SQL queries
4. Manage transactions

Keep handler tests focused on integration concerns:
- Does the handler persist data correctly?
- Does the query return expected data?
- Do complex scenarios work end-to-end?

For validation logic, use validator tests instead (faster). Handler tests also run the validators, so use them to check the handler-level outcome (a rejected command persists nothing), not to enumerate every rule.

---

→ Next: [05-domain-tests.md](./05-domain-tests.md)
