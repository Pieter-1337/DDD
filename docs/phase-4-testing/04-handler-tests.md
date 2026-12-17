# Handler Tests

## Overview

Handler tests are **integration tests** that verify the full command/query pipeline including:
- Command/Query handlers
- Database persistence
- Domain logic
- Mediator pipeline (`IMediator`, see [ADR-0005](../adr/0005-in-house-mediator-and-framework-switch.md))

They use a real SQLite in-memory database with a fresh database per test for isolation.

---

## Step 1: Create Bounded Context Database Test Base

Each bounded context creates its own database test base extending `TestBase<TContext>`.

Location: `Core/Scheduling/Scheduling.Domain.Tests/SchedulingDbTestBase.cs`

```csharp
using BuildingBlocks.Tests;
using Microsoft.Extensions.DependencyInjection;
using Scheduling.Application;
using Scheduling.Infrastructure.Persistence;

namespace Scheduling.Tests;

public class SchedulingDbTestBase : TestBase<SchedulingDbContext>
{
    protected override void RegisterBoundedContextServices(IServiceCollection services)
    {
        services.AddSchedulingApplication();
    }
}
```

### What This Provides

| Feature | Description |
|---------|-------------|
| **Real SQLite database** | In-memory, schema created automatically |
| **Real `IUnitOfWork`** | Actual persistence, not mocked |
| **Database isolation** | Each test gets a fresh in-memory database, discarded in `TestCleanup`. Commands commit or roll back for real (no outer test transaction) |
| **`GetMediator()`** | Send commands and queries |
| **`Uow`** | Access repositories directly |
| **`DbContext`** | Direct database access if needed |

---

## Step 2: Write Handler Tests

### Test File Location

```
Core/Scheduling/Scheduling.Domain.Tests/
├── ApplicationTests/
│   ├── HandlerTests/
│   │   ├── CreatePatientCommandHandlerTests.cs
│   │   ├── GetPatientQueryHandlerTests.cs
│   │   └── GetAllPatientsQueryHandlerTests.cs
│   └── EventHandlerTests/            <- unit tests with a mocked IUnitOfWork (see below)
│       └── PatientCreatedEventHandlerTests.cs (and Suspended/Activated/Deleted)
```

### Example: CreatePatientCommandHandlerTests

Abridged from `Core/Scheduling/Scheduling.Domain.Tests/ApplicationTests/HandlerTests/CreatePatientCommandHandlerTests.cs`. Every request needs `Status` (the validator rejects a blank or unknown one):

```csharp
using BuildingBlocks.Enumerations;
using BuildingBlocks.Tests;
using FizzWare.NBuilder;
using FluentValidation;
using IntegrationEvents.Scheduling;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Scheduling.Application.Patients.Commands;
using Scheduling.Domain.Patients;
using Scheduling.Infrastructure.Persistence;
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

        // Act
        StartStopwatch();
        var response = await GetMediator().Send(new CreatePatientCommand(request));
        StopStopwatch();

        // Assert
        response.Success.ShouldBeTrue();
        response.PatientId.ShouldNotBe(Guid.Empty);

        // Verify persistence
        var reloaded = await Uow.RepositoryFor<Patient>().GetByIdAsync(response.PatientId);
        reloaded!.FirstName.ShouldBe("John");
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

        // Act - command -> PatientCreatedEvent (domain) -> PatientCreatedEventHandler -> outbox
        var response = await GetMediator().Send(new CreatePatientCommand(request));

        // Assert
        var integrationEvent = PublishedIntegrationEvents.ShouldHaveSingleItem().ShouldBeOfType<PatientCreatedIntegrationEvent>();
        integrationEvent.PatientId.ShouldBe(response.PatientId);
    }

    [TestMethod]
    public async Task Handle_Should_BeForbidden_AndPersistNothing_WhenUserHasNoAllowedRole()
    {
        // Arrange - authenticated, but not a Nurse, Doctor or Admin
        SetupUserRoles("Receptionist");
        var request = Builder<CreatePatientRequest>.CreateNew()
            .With(p => p.Status = PatientStatus.Active.Name)
            .Build();

        // Act
        var exception = await Should.ThrowAsync<ValidationException>(
            async () => await GetMediator().Send(new CreatePatientCommand(request)));

        // Assert
        exception.Errors.ShouldContain(e => e.ErrorCode == ErrorCode.Forbidden.Value);
        (await Uow.RepositoryFor<Patient>().GetAllAsListAsync()).ShouldBeEmpty();
        PublishedIntegrationEvents.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task Handle_Should_RejectInvalidRequest_AndPersistNothing()
    {
        // Arrange
        var request = Builder<CreatePatientRequest>.CreateNew()
            .With(p => p.FirstName = "")
            .With(p => p.Status = PatientStatus.Active.Name)
            .Build();

        // Act
        var exception = await Should.ThrowAsync<ValidationException>(
            async () => await GetMediator().Send(new CreatePatientCommand(request)));

        // Assert
        exception.Errors.ShouldContain(e => e.ErrorCode == ErrorCode.FirstNameRequired.Value);
        (await Uow.RepositoryFor<Patient>().GetAllAsListAsync()).ShouldBeEmpty();
    }
}
```

The real file also has tests for the phone-number-less path and the email normalisation (`Handle_Should_NormalizeEmail_ToLowerCase`).

Notes on what the suite covers:
- **Persistence** is checked by reloading through `Uow`
- **`PublishedIntegrationEvents`** (from `TestBase<TContext>`) records the integration events the unit of work handed to the outbox. A test can assert on it without a broker
- **The forbidden path** shows that an unauthorized caller gets `ERR_FORBIDDEN` and nothing is written (`SetupUserRoles` narrows the default all-roles user)
- **Event-handler tests** (`Scheduling.Domain.Tests/ApplicationTests/EventHandlerTests/`) test each domain-event handler in isolation with a mocked `IUnitOfWork`, for example `PatientCreatedEventHandlerTests` checks that `QueueIntegrationEvent` receives the right `PatientCreatedIntegrationEvent`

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
        var createResponse = await GetMediator().Send(createCommand);
        var patientId = createResponse.PatientId;

        // Act
        var query = new GetPatientQuery { Id = patientId };
        var result = await GetMediator().Send(query);

        // Assert
        result.ShouldNotBeNull();
        result.Id.ShouldBe(patientId);
        result.FirstName.ShouldBe("John");
        result.LastName.ShouldBe("Doe");
    }

    [TestMethod]
    public async Task Handle_Should_BeRejectedByValidation_WhenPatientDoesNotExist()
    {
        // The query's validator (NotFound) runs before the handler
        var exception = await Should.ThrowAsync<ValidationException>(
            async () => await GetMediator().Send(new GetPatientQuery { Id = Guid.NewGuid() }));

        exception.Errors.ShouldContain(e => e.ErrorCode == ErrorCode.NotFound.Value);
    }
}

[TestClass]
public class GetAllPatientsQueryHandlerTests : SchedulingDbTestBase
{
    [TestMethod]
    public async Task Handle_Should_ReturnAllPatients()
    {
        // Arrange - Create multiple patients
        await GetMediator().Send(new CreatePatientCommand(new CreatePatientRequest
        {
            FirstName = "John",
            LastName = "Doe",
            Email = "john@test.com",
            DateOfBirth = new DateTime(1990, 1, 1),
            Status = PatientStatus.Active.Name
        }));

        await GetMediator().Send(new CreatePatientCommand(new CreatePatientRequest
        {
            FirstName = "Jane",
            LastName = "Smith",
            Email = "jane@test.com",
            DateOfBirth = new DateTime(1985, 5, 15),
            Status = PatientStatus.Active.Name
        }));

        // Act
        var query = new GetAllPatientsQuery();
        var result = await GetMediator().Send(query);

        // Assert
        result.ShouldNotBeNull();
        result.Count().ShouldBe(2);
    }

    [TestMethod]
    public async Task Handle_Should_ReturnEmptyList_WhenNoPatients()
    {
        // Act
        var query = new GetAllPatientsQuery();
        var result = await GetMediator().Send(query);

        // Assert
        result.ShouldNotBeNull();
        result.ShouldBeEmpty();
    }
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
    var result = await GetMediator().Send(command);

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
public async Task Handle_Should_UpdateExistingPatient()
{
    // Arrange - Create existing patient
    var createResponse = await GetMediator().Send(new CreatePatientCommand(/* ... */));
    var patientId = createResponse.PatientId;

    // Act - Send update command (illustrative: UpdatePatientCommand is not in the codebase)
    var updateCommand = new UpdatePatientCommand { Id = patientId, /* ... */ };
    var result = await GetMediator().Send(updateCommand);

    // Assert
    result.Success.ShouldBeTrue();
}
```

---

## Performance Considerations

Handler tests are slower than unit tests because they:
1. Create a SQLite database
2. Create the schema (`EnsureCreated`, see `TestBase<TContext>`)
3. Execute actual SQL queries
4. Manage transactions

Keep handler tests focused on integration concerns:
- Does the handler persist data correctly?
- Does the query return expected data?
- Do complex scenarios work end-to-end?

For validation logic, use validator tests instead (faster).

---

→ Next: [05-domain-tests.md](./05-domain-tests.md)
