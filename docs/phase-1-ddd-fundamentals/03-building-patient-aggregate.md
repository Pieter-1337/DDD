# Building the Patient Aggregate

## What You'll Build

```
┌─────────────────────────────────────┐
│  PATIENT (Aggregate Root)           │
│                                     │
│  Guid Id                            │
│  string FirstName                   │
│  string LastName                    │
│  string Email                       │
│  string PhoneNumber                 │
│  DateTime DateOfBirth               │
│  PatientStatus Status               │
│                                     │
└─────────────────────────────────────┘
```

For now, we'll keep it simple with primitive types. Later you can refactor if needed.

---

## Why Aggregates Encapsulate Behavior

The aggregate encapsulates **behavior** and **state transitions**:

- How a patient gets suspended or activated
- How contact info gets updated
- State changes that have business meaning

**Note:** Input validation (required fields, email format) is handled by FluentValidation in the Application layer. The domain focuses on behavior, not gatekeeping.

---

## What You Need To Do

### Step 1: Create folder structure

Inside `Scheduling.Domain/`, create:
```
Patients/
├── Patient.cs
├── PatientStatus.cs
└── Events/
    └── (empty for now)
```

### Step 2: Set up SmartEnum infrastructure

We use **Ardalis.SmartEnum** instead of C# enums. SmartEnum provides:
- Type safety (can't pass invalid values)
- Associated data (like error messages on error codes)
- Consistent pattern across domain and application layers

#### 2a: Add SmartEnum packages to `Directory.Packages.props`

```xml
<ItemGroup>
  <!-- Enumerations -->
  <PackageVersion Include="Ardalis.SmartEnum" Version="8.1.0" />
  <PackageVersion Include="Ardalis.SmartEnum.SystemTextJson" Version="8.1.0" />
  <PackageVersion Include="Ardalis.SmartEnum.EFCore" Version="8.1.0" />
</ItemGroup>
```

#### 2b: Create `BuildingBlocks.Enumerations` project

This project holds shared enumerations that can be used across layers (Domain, Application, Infrastructure).

```bash
dotnet new classlib -n BuildingBlocks.Enumerations -o BuildingBlocks/BuildingBlocks.Enumerations
dotnet sln add BuildingBlocks/BuildingBlocks.Enumerations
```

Add the package reference to `BuildingBlocks.Enumerations.csproj`:

```xml
<ItemGroup>
  <PackageReference Include="Ardalis.SmartEnum" />
</ItemGroup>
```

Add project reference from `BuildingBlocks.Domain.csproj`:

```xml
<ItemGroup>
  <ProjectReference Include="..\BuildingBlocks.Enumerations\BuildingBlocks.Enumerations.csproj" />
</ItemGroup>
```

#### 2c: Create SmartEnumJsonConverterFactory for JSON serialization

This factory creates JSON converters for all SmartEnum types, serializing them by name (e.g., `"Active"` instead of `1`).

Create `BuildingBlocks.WebApplications` project if it doesn't exist:

```bash
dotnet new classlib -n BuildingBlocks.WebApplications -o BuildingBlocks/BuildingBlocks.WebApplications
dotnet sln add BuildingBlocks/BuildingBlocks.WebApplications
```

Add packages to `BuildingBlocks.WebApplications.csproj`:

```xml
<ItemGroup>
  <PackageReference Include="Ardalis.SmartEnum" />
  <PackageReference Include="Ardalis.SmartEnum.SystemTextJson" />
  <FrameworkReference Include="Microsoft.AspNetCore.App" />
</ItemGroup>
```

Location: `BuildingBlocks/BuildingBlocks.WebApplications/Json/SmartEnumJsonConverterFactory.cs`

```csharp
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ardalis.SmartEnum;
using Ardalis.SmartEnum.SystemTextJson;

namespace BuildingBlocks.WebApplications.Json;

public class SmartEnumJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert)
    {
        return IsSmartEnum(typeToConvert, out _, out _);
    }

    public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        if (!IsSmartEnum(typeToConvert, out var enumType, out var valueType))
            return null;

        var converterType = typeof(SmartEnumNameConverter<,>).MakeGenericType(enumType!, valueType!);
        return (JsonConverter?)Activator.CreateInstance(converterType);
    }

    private static bool IsSmartEnum(Type type, out Type? enumType, out Type? valueType)
    {
        enumType = null;
        valueType = null;

        var baseType = type;
        while (baseType != null)
        {
            if (baseType.IsGenericType)
            {
                var genericDef = baseType.GetGenericTypeDefinition();
                if (genericDef == typeof(SmartEnum<>) || genericDef == typeof(SmartEnum<,>))
                {
                    var args = baseType.GetGenericArguments();
                    enumType = args[0];
                    valueType = args.Length > 1 ? args[1] : typeof(int);
                    return true;
                }
            }
            baseType = baseType.BaseType;
        }
        return false;
    }
}
```

#### 2d: Configure JSON serialization in Program.cs

Update `WebApi/Program.cs` to use the SmartEnum converter:

```csharp
using BuildingBlocks.WebApplications.Json;

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new SmartEnumJsonConverterFactory());
    });
```

**Why a custom factory?**
- Handles all SmartEnum types generically (no need to register each one)
- Serializes by name (`"Active"`) for readability in API responses
- Works with SmartEnum<T> (int value) and SmartEnum<T, TValue> (custom value type)

### Step 3: Create PatientStatus

Location: `Core/Scheduling/Scheduling.Domain/Patients/PatientStatus.cs`

```csharp
using BuildingBlocks.Enumerations;

namespace Scheduling.Domain.Patients;

public sealed class PatientStatus : SmartEnumBase<PatientStatus>
{
    public static readonly PatientStatus Active = new(nameof(Active), 1);
    public static readonly PatientStatus Suspended = new(nameof(Suspended), 2);
    public static readonly PatientStatus Deleted = new(nameof(Deleted), 3);

    private PatientStatus(string name, int value) : base(name, value) { }
}
```

**Why SmartEnum over C# enum?**
- **Type safety**: Can't cast an invalid int to PatientStatus
- **Consistency**: Same pattern for domain status enums and error codes
- **Extensibility**: Can add properties (e.g., `ErrorCode` has a `Message` property)
- **JSON serialization**: Works cleanly with a generic converter factory

### Step 4: Create the Patient entity

Location: `Scheduling.Domain/Patients/Patient.cs`

> Early version. The current file is `Core/Scheduling/Scheduling.Domain/Patients/Patient.cs`. It derives from `Entity` (which holds `AddDomainEvent`), `Create` also takes an optional status, and `Suspend` takes a reason. See [04-domain-events.md](./04-domain-events.md).

```csharp
namespace Scheduling.Domain.Patients;

public class Patient
{
    public Guid Id { get; private set; }
    public string FirstName { get; private set; }
    public string LastName { get; private set; }
    public string Email { get; private set; }
    public string? PhoneNumber { get; private set; }
    public DateTime DateOfBirth { get; private set; }
    public PatientStatus Status { get; private set; }

    // EF Core needs this
    private Patient() { }

    // Factory method - the only way to create a Patient
    public static Patient Create(
        string firstName,
        string lastName,
        string email,
        DateTime dateOfBirth,
        string? phoneNumber = null)
    {
        // No validation here - FluentValidation handles input validation
        // Domain focuses on constructing a valid object
        return new Patient
        {
            Id = Guid.NewGuid(),
            FirstName = firstName.Trim(),
            LastName = lastName.Trim(),
            Email = email.Trim().ToLowerInvariant(),
            PhoneNumber = phoneNumber?.Trim(),
            DateOfBirth = dateOfBirth,
            Status = PatientStatus.Active
        };
    }

    // Behavior methods - how the entity changes state
    public void UpdateContactInfo(string email, string? phoneNumber)
    {
        Email = email.Trim().ToLowerInvariant();
        PhoneNumber = phoneNumber?.Trim();
    }

    public void Suspend()
    {
        if (Status == PatientStatus.Suspended)
            return; // Already suspended, no-op

        Status = PatientStatus.Suspended;
        AddDomainEvent(new PatientSuspendedEvent(Id));
    }

    public void Activate()
    {
        if (Status == PatientStatus.Active)
            return;

        Status = PatientStatus.Active;
        AddDomainEvent(new PatientActivatedEvent(Id));
    }

    public void Delete()
    {
        if (Status == PatientStatus.Deleted)
            return;

        Status = PatientStatus.Deleted;

        AddDomainEvent(new PatientDeletedEvent(Id));
    }
}
```

### Step 5: Understand What You Just Built

**Private setters:**
```csharp
public string Email { get; private set; }
```
Nobody outside can do `patient.Email = "whatever"`. They must use `UpdateContactInfo()`.

**Factory method:**
```csharp
public static Patient Create(...) { }
```
The only way to create a Patient. Constructor is private.

**Behavior methods:**
```csharp
public void Suspend() { }
public void Delete() { }
public void UpdateContactInfo(...) { }
```
All state changes go through methods that encapsulate the behavior. These methods handle state transitions, not input validation.

**EF Core constructor:**
```csharp
private Patient() { }
```
EF Core needs a parameterless constructor to materialize objects from the database. It's private so your code can't use it.

---

## Step 6: Write a Test

Location: `Core/Scheduling/Scheduling.Domain.Tests/DomainTests/Patients/PatientTests.cs`

> Early version. This step was written with xUnit and FluentAssertions. The Scheduling tests now use MSTest and Shouldly (see [Phase 4 – Domain tests](../phase-4-testing/05-domain-tests.md)), and the real file is `Scheduling.Tests.DomainTests.Patients.PatientTests`.

Create the folder `Patients/` first, then:

```csharp
using Scheduling.Domain.Patients;
using FluentAssertions;

namespace Scheduling.Domain.Tests.Patients;

public class PatientTests
{
    [Fact]
    public void Create_ShouldCreatePatientWithCorrectValues()
    {
        // Arrange
        var firstName = "John";
        var lastName = "Doe";
        var email = "john.doe@example.com";
        var dateOfBirth = new DateTime(1990, 1, 15);

        // Act
        var patient = Patient.Create(firstName, lastName, email, dateOfBirth);

        // Assert
        patient.Id.Should().NotBeEmpty();
        patient.FirstName.Should().Be("John");
        patient.LastName.Should().Be("Doe");
        patient.Email.Should().Be("john.doe@example.com");
        patient.Status.Should().Be(PatientStatus.Active);
    }

    [Fact]
    public void Suspend_ShouldChangeStatusToSuspended()
    {
        // Arrange
        var patient = Patient.Create("John", "Doe", "test@example.com", DateTime.UtcNow.AddYears(-30));

        // Act
        patient.Suspend();

        // Assert
        patient.Status.Should().Be(PatientStatus.Suspended);
    }

    [Fact]
    public void Suspend_WhenAlreadySuspended_ShouldRemainSuspended()
    {
        // Arrange
        var patient = Patient.Create("John", "Doe", "test@example.com", DateTime.UtcNow.AddYears(-30));
        patient.Suspend();

        // Act
        patient.Suspend(); // Call again

        // Assert
        patient.Status.Should().Be(PatientStatus.Suspended);
    }

    [Fact]
    public void UpdateContactInfo_ShouldUpdateEmail()
    {
        // Arrange
        var patient = Patient.Create("John", "Doe", "old@example.com", DateTime.UtcNow.AddYears(-30));

        // Act
        patient.UpdateContactInfo("new@example.com", null);

        // Assert
        patient.Email.Should().Be("new@example.com");
    }

    [Fact]
    public void Activate_WhenSuspended_ShouldChangeStatusToActive()
    {
        // Arrange
        var patient = Patient.Create("John", "Doe", "test@example.com", DateTime.UtcNow.AddYears(-30));
        patient.Suspend();

        // Act
        patient.Activate();

        // Assert
        patient.Status.Should().Be(PatientStatus.Active);
    }

    [Fact]
    public void Suspend_ShouldRaisePatientSuspendedEvent()
    {
        // Arrange
        var patient = Patient.Create("John", "Doe", "test@example.com", DateTime.UtcNow.AddYears(-30));

        // Act
        patient.Suspend();

        // Assert
        patient.DomainEvents.Should().ContainSingle(e => e is PatientSuspendedEvent);
        var evt = patient.DomainEvents.OfType<PatientSuspendedEvent>().Single();
        evt.PatientId.Should().Be(patient.Id);
    }

    [Fact]
    public void Activate_ShouldRaisePatientActivatedEvent()
    {
        // Arrange
        var patient = Patient.Create("John", "Doe", "test@example.com", DateTime.UtcNow.AddYears(-30));
        patient.Suspend();

        // Act
        patient.Activate();

        // Assert
        patient.DomainEvents.Should().Contain(e => e is PatientActivatedEvent);
        var evt = patient.DomainEvents.OfType<PatientActivatedEvent>().Single();
        evt.PatientId.Should().Be(patient.Id);
    }

    [Fact]
    public void Delete_ShouldChangeStatusToDeleted()
    {
        // Arrange
        var patient = Patient.Create("John", "Doe", "test@example.com", DateTime.UtcNow.AddYears(-30));

        // Act
        patient.Delete();

        // Assert
        patient.Status.Should().Be(PatientStatus.Deleted);
    }

    [Fact]
    public void Delete_ShouldRaisePatientDeletedEvent()
    {
        // Arrange
        var patient = Patient.Create("John", "Doe", "test@example.com", DateTime.UtcNow.AddYears(-30));

        // Act
        patient.Delete();

        // Assert
        patient.DomainEvents.Should().ContainSingle(e => e is PatientDeletedEvent);
        var evt = patient.DomainEvents.OfType<PatientDeletedEvent>().Single();
        evt.PatientId.Should().Be(patient.Id);
    }
}
```

**Note:** Tests focus on **behavior** (state transitions), not input validation. Input validation is tested in FluentValidation validator tests.

### Step 7: Add FluentAssertions to test project

> Historical. The Scheduling test project no longer uses FluentAssertions: it uses MSTest, Shouldly, Moq and NBuilder. `FluentAssertions` is still pinned in `Directory.Packages.props`, but the steps below are kept for the CPM explanation.

#### Understanding Central Package Management (CPM)

This project uses **Central Package Management (CPM)**, a feature introduced in NuGet 6.2 that centralizes package version management across your solution.

**How CPM Works:**

Instead of specifying versions in each project file, all package versions are defined in a single `Directory.Packages.props` file at the solution root:

```xml
<!-- Directory.Packages.props -->
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>

  <ItemGroup>
    <!-- Testing -->
    <PackageVersion Include="FluentAssertions" Version="7.0.0" />
    <PackageVersion Include="xUnit" Version="2.9.2" />
    <PackageVersion Include="Moq" Version="4.20.72" />

    <!-- Entity Framework Core -->
    <PackageVersion Include="Microsoft.EntityFrameworkCore" Version="9.0.0" />
    <PackageVersion Include="Microsoft.EntityFrameworkCore.SqlServer" Version="9.0.0" />
  </ItemGroup>
</Project>
```

When you add a package to a project, you **do NOT specify a version**:

```bash
# Correct (CPM) - No version specified
dotnet add package FluentAssertions

# Incorrect (CPM) - Don't do this
dotnet add package FluentAssertions --version 7.0.0
```

The project file references the package WITHOUT a version number:

```xml
<!-- Project.csproj -->
<ItemGroup>
  <PackageReference Include="FluentAssertions" />  <!-- No Version attribute -->
</ItemGroup>
```

**Benefits of CPM:**

1. **Single source of truth**: Update a package version once in `Directory.Packages.props`, and all projects get the updated version
2. **Consistency**: Prevents version conflicts where different projects use different versions of the same package
3. **Easier maintenance**: No need to hunt through dozens of .csproj files to update a package
4. **Reduced merge conflicts**: Fewer version changes in individual project files
5. **Cleaner project files**: Package references don't clutter project files with version attributes

**Adding a New Package:**

When adding a package for the first time to your solution:

1. Add the package to your project (without version):
   ```bash
   dotnet add package FluentAssertions
   ```

2. Add the version to `Directory.Packages.props`:
   ```xml
   <PackageVersion Include="FluentAssertions" Version="7.0.0" />
   ```

**Now add FluentAssertions:**

```bash
cd DDD/tests/Scheduling.Domain.Tests
dotnet add package FluentAssertions
```

Ensure `Directory.Packages.props` contains the version:
```xml
<PackageVersion Include="FluentAssertions" Version="7.0.0" />
```

### Step 8: Run Tests

```bash
cd C:/projects/ddd/DDD
dotnet test
```

All tests should pass.

---

## Verification Checklist

- [ ] `BuildingBlocks.Enumerations` project created with `Ardalis.SmartEnum` package
- [ ] `BuildingBlocks.Domain` references `BuildingBlocks.Enumerations`
- [ ] `BuildingBlocks.WebApplications` project created with `SmartEnumJsonConverterFactory`
- [ ] `SmartEnumJsonConverterFactory` registered in `Program.cs`
- [ ] `PatientStatus` uses SmartEnum (not C# enum)
- [ ] `Patient.cs` has private setters
- [ ] `Patient.Create()` factory method exists
- [ ] No public constructor (only private + factory method)
- [ ] Behavior methods (`Suspend`, `Activate`, etc.) exist
- [ ] Behavior tests pass
- [ ] Solution builds

---

## What You Learned

1. **SmartEnum** - Type-safe enumerations with Ardalis.SmartEnum
2. **Encapsulation** - Private setters, changes through methods only
3. **Factory method** - Controlled way to create entities
4. **Behavior in the entity** - State transitions encapsulated, not in external services
5. **Separation of concerns** - Domain handles behavior, FluentValidation handles input validation

---

## Note on Validation

**Input validation** (required fields, email format, etc.) is handled by **FluentValidation** in the Application layer. This gives you:
- Custom error messages
- Async validation (external API calls)
- Reusable validators

**Domain behavior** (state transitions) stays in the entity:
- `Suspend()`, `Activate()`, `Delete()`
- Business rules like "can't suspend an already suspended patient"

This separation keeps the domain focused on **behavior**, not gatekeeping.

**Business preconditions** (e.g., "patient must exist", "patient can't already be suspended") are checked in validators before calling domain methods.

> Next: [04-domain-events.md](./04-domain-events.md) - Domain events, then [05-repository-pattern.md](./05-repository-pattern.md) - Repository pattern
