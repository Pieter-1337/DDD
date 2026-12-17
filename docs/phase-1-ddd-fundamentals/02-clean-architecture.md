# Clean Architecture - Project Structure

## Why This Matters

In traditional projects, domain classes often depend on infrastructure:

```csharp
// Domain class depends on EF Core - BAD
public class Patient
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(100)]
    public string Email { get; set; }  // Database concerns leaked into domain!
}
```

**Problems:**
- Domain is tied to Entity Framework
- Can't test domain logic without a database
- Changing database = changing domain classes
- Domain expresses "how to store" instead of "what the business does"

## The Goal

Make the **domain layer depend on NOTHING**:

```
        ┌─────────────────────────┐
        │      Presentation       │  ← Blazor, API, CLI
        └───────────┬─────────────┘
                    │
        ┌───────────▼─────────────┐
        │      Application        │  ← Use cases, orchestration
        └───────────┬─────────────┘
                    │
        ┌───────────▼─────────────┐
        │        Domain           │  ← Entities, Value Objects
        │   (depends on NOTHING)  │  ← THE CORE
        └─────────────────────────┘
                    ▲
        ┌───────────┴─────────────┐
        │     Infrastructure      │  ← EF Core, RabbitMQ
        └─────────────────────────┘
```

---

## What You Need To Do

### Step 1: Create the folder structure

Create the following structure:
```
BuildingBlocks/                       ← Shared building blocks (split by concern)
├── BuildingBlocks.Domain/            ← Entity, interfaces
├── BuildingBlocks.Infrastructure.EfCore/  ← Repository, UnitOfWork implementations (EfCoreRepository, EfCoreUnitOfWork)
└── BuildingBlocks.WebApplications/   ← Web infrastructure (OpenAPI, JSON converters)
Core/
└── Scheduling/                       ← Bounded context
    ├── Scheduling.Domain/
    ├── Scheduling.Application/
    ├── Scheduling.Infrastructure/
    └── Scheduling.Domain.Tests/
WebApplications/
└── Scheduling.WebApi/                ← API project
```

### Step 2: Create BuildingBlocks.Domain project (pure domain abstractions)

Location: `BuildingBlocks/BuildingBlocks.Domain/BuildingBlocks.Domain.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

</Project>
```

This project contains pure domain building blocks: `Entity`, `IEntityBase`.

**Note:** This is a minimal project with only the base `Entity` class and `IEntityBase` interface. No package dependencies are needed here: domain events are plain types, and integration events are published from the Application and Infrastructure layers.

### Step 3: Create BuildingBlocks.Infrastructure.EfCore project

Location: `BuildingBlocks/BuildingBlocks.Infrastructure.EfCore/BuildingBlocks.Infrastructure.EfCore.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.EntityFrameworkCore" />
    <PackageReference Include="Microsoft.EntityFrameworkCore.SqlServer" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\BuildingBlocks.Domain\BuildingBlocks.Domain.csproj" />
    <ProjectReference Include="..\BuildingBlocks.Application\BuildingBlocks.Application.csproj" />
  </ItemGroup>

</Project>
```

This project contains infrastructure implementations: `EfCoreRepository<TContext, TEntity>`, `EfCoreUnitOfWork<TContext>` and `EfCoreQueryExecutor`. It references `BuildingBlocks.Application` because the unit of work implements `IUnitOfWork` and publishes through `IEventBus`.

### Step 3a: Create BuildingBlocks.WebApplications project

Location: `BuildingBlocks/BuildingBlocks.WebApplications/BuildingBlocks.WebApplications.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
  </ItemGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.AspNetCore.OpenApi" />
    <PackageReference Include="Scalar.AspNetCore" />
  </ItemGroup>

</Project>
```

This project contains shared web application infrastructure including OpenAPI configuration and JSON converters.

**OpenApi/OpenApiExtensions.cs:**

```csharp
using Microsoft.AspNetCore.Builder;
using Scalar.AspNetCore;

namespace BuildingBlocks.WebApplications.OpenApi;

public static class OpenApiExtensions
{
    public static IApplicationBuilder UseOpenApiWithScalar(this WebApplication app, string title)
    {
        app.MapOpenApi();
        app.MapScalarApiReference(options =>
        {
            options.WithTitle(title);
            options.WithDefaultHttpClient(ScalarTarget.CSharp, ScalarClient.HttpClient);
        });

        return app;
    }
}
```

**Why Scalar over Swagger?**
- Modern, actively maintained UI built specifically for OpenAPI 3.x
- Better developer experience with cleaner, more intuitive interface
- Superior code generation examples (multiple languages, frameworks)
- Lightweight and performant
- Each bounded context passes its own title for clear API documentation

### Step 4: Create Scheduling.Domain.csproj

Location: `Core/Scheduling/Scheduling.Domain/Scheduling.Domain.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">

    <PropertyGroup>
        <TargetFramework>net10.0</TargetFramework>
        <Nullable>enable</Nullable>
        <ImplicitUsings>enable</ImplicitUsings>
        <RootNamespace>Scheduling.Domain</RootNamespace>
    </PropertyGroup>

    <ItemGroup>
      <ProjectReference Include="..\..\..\BuildingBlocks\BuildingBlocks.Domain\BuildingBlocks.Domain.csproj" />
    </ItemGroup>

    <!--
    IMPORTANT: Only reference BuildingBlocks.Domain for base classes.
    No infrastructure dependencies - business logic in pure C#.
    -->

</Project>
```

**Why reference BuildingBlocks.Domain?** Domain entities inherit from `Entity` base class which implements `IEntityBase`.

### Step 5: Create Scheduling.Application.csproj

Location: `Core/Scheduling/Scheduling.Application/Scheduling.Application.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">

    <PropertyGroup>
        <TargetFramework>net10.0</TargetFramework>
        <Nullable>enable</Nullable>
        <ImplicitUsings>enable</ImplicitUsings>
        <RootNamespace>Scheduling.Application</RootNamespace>
    </PropertyGroup>

    <ItemGroup>
        <PackageReference Include="Microsoft.Extensions.Logging.Abstractions" />
        <PackageReference Include="FluentValidation" />
        <PackageReference Include="FluentValidation.DependencyInjectionExtensions" />
    </ItemGroup>

    <ItemGroup>
        <ProjectReference Include="..\..\..\BuildingBlocks\BuildingBlocks.Application\BuildingBlocks.Application.csproj" />
        <ProjectReference Include="..\..\..\Shared\Auth\Auth.csproj" />
        <ProjectReference Include="..\..\..\Shared\IntegrationEvents\IntegrationEvents.csproj" />
        <ProjectReference Include="..\Scheduling.Domain\Scheduling.Domain.csproj" />
    </ItemGroup>

</Project>
```

The Application project references `BuildingBlocks.Application` (the CQRS base types, the mediator, the interfaces). It does **not** reference `BuildingBlocks.Infrastructure.EfCore` or EF Core, which is why queries use `IUnitOfWork` and `IQueryExecutor` (see Phase 3). The `Shared/Auth` and `Shared/IntegrationEvents` references are later additions (roles, integration event contracts).

**Why a mediator?** The Application layer dispatches commands and queries through the in-house mediator (`BuildingBlocks.Application/Mediation`, same API shape as MediatR, see [ADR-0005](../adr/0005-in-house-mediator-and-framework-switch.md)). Domain-event handlers are dispatched separately, by the unit of work.

### Step 6: Create Scheduling.Infrastructure.csproj

Location: `Core/Scheduling/Scheduling.Infrastructure/Scheduling.Infrastructure.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">

    <PropertyGroup>
        <TargetFramework>net10.0</TargetFramework>
        <Nullable>enable</Nullable>
        <ImplicitUsings>enable</ImplicitUsings>
        <RootNamespace>Scheduling.Infrastructure</RootNamespace>
    </PropertyGroup>

    <ItemGroup>
        <ProjectReference Include="..\Scheduling.Domain\Scheduling.Domain.csproj" />
        <ProjectReference Include="..\Scheduling.Application\Scheduling.Application.csproj" />
        <ProjectReference Include="..\..\..\BuildingBlocks\BuildingBlocks.Infrastructure.EfCore\BuildingBlocks.Infrastructure.EfCore.csproj" />
    </ItemGroup>

</Project>
```

**Why reference BuildingBlocks.Infrastructure.EfCore?** Infrastructure uses `EfCoreUnitOfWork<TContext>` and `EfCoreRepository<TContext, TEntity>` from the shared project. (The current project also references `BuildingBlocks.Infrastructure.MassTransit` and `IntegrationEvents`; see Phase 5.)

### Step 7: Create the Scheduling test project

The test project lives in the `Scheduling.Domain.Tests` folder, and its project file is `Scheduling.Tests.csproj`. It uses MSTest, Shouldly, Moq and NBuilder (not xUnit or FluentAssertions):

Location: `Core/Scheduling/Scheduling.Domain.Tests/Scheduling.Tests.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">

    <PropertyGroup>
        <TargetFramework>net10.0</TargetFramework>
        <Nullable>enable</Nullable>
        <ImplicitUsings>enable</ImplicitUsings>
        <IsPackable>false</IsPackable>
        <RootNamespace>Scheduling.Tests</RootNamespace>
    </PropertyGroup>

    <ItemGroup>
        <PackageReference Include="Microsoft.NET.Test.Sdk" />
        <PackageReference Include="MSTest.TestAdapter" />
        <PackageReference Include="MSTest.TestFramework" />
        <PackageReference Include="Moq" />
        <PackageReference Include="Shouldly" />
        <PackageReference Include="NBuilder" />
    </ItemGroup>

    <ItemGroup>
        <ProjectReference Include="..\..\..\BuildingBlocks\BuildingBlocks.Tests\BuildingBlocks.Tests.csproj" />
        <ProjectReference Include="..\Scheduling.Domain\Scheduling.Domain.csproj" />
        <ProjectReference Include="..\Scheduling.Application\Scheduling.Application.csproj" />
        <ProjectReference Include="..\Scheduling.Infrastructure\Scheduling.Infrastructure.csproj" />
    </ItemGroup>

</Project>
```

**Note:** No version numbers - uses Central Package Management (see Step 8). The current file also references `Microsoft.EntityFrameworkCore.Sqlite` and `FluentValidation.DependencyInjectionExtensions`. `FluentAssertions` is still pinned in `Directory.Packages.props`, but the Scheduling tests use Shouldly.

### Step 8: Add projects to solution

```bash
dotnet sln DDD.sln add BuildingBlocks/BuildingBlocks.Domain/BuildingBlocks.Domain.csproj
dotnet sln DDD.sln add BuildingBlocks/BuildingBlocks.Infrastructure.EfCore/BuildingBlocks.Infrastructure.EfCore.csproj
dotnet sln DDD.sln add BuildingBlocks/BuildingBlocks.WebApplications/BuildingBlocks.WebApplications.csproj
dotnet sln DDD.sln add Core/Scheduling/Scheduling.Domain/Scheduling.Domain.csproj
dotnet sln DDD.sln add Core/Scheduling/Scheduling.Application/Scheduling.Application.csproj
dotnet sln DDD.sln add Core/Scheduling/Scheduling.Infrastructure/Scheduling.Infrastructure.csproj
dotnet sln DDD.sln add Core/Scheduling/Scheduling.Domain.Tests/Scheduling.Tests.csproj
dotnet sln DDD.sln add WebApplications/Scheduling.WebApi/Scheduling.WebApi.csproj
```

### Step 9: Setup Central Package Management

Create `Directory.Packages.props` at solution root to manage package versions centrally:

```xml
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>

  <ItemGroup>
    <!-- EF Core -->
    <PackageVersion Include="Microsoft.EntityFrameworkCore" Version="10.0.16" />
    <PackageVersion Include="Microsoft.EntityFrameworkCore.SqlServer" Version="10.0.16" />
    <PackageVersion Include="Microsoft.EntityFrameworkCore.Design" Version="10.0.16" />

    <!-- ASP.NET Core -->
    <PackageVersion Include="Microsoft.AspNetCore.OpenApi" Version="10.0.16" />
    <PackageVersion Include="Scalar.AspNetCore" Version="2.0.36" />

    <!-- Validation -->
    <PackageVersion Include="FluentValidation" Version="11.11.0" />
    <PackageVersion Include="FluentValidation.DependencyInjectionExtensions" Version="11.11.0" />

    <!-- Testing -->
    <PackageVersion Include="Microsoft.NET.Test.Sdk" Version="17.12.0" />
    <PackageVersion Include="MSTest.TestAdapter" Version="3.6.4" />
    <PackageVersion Include="MSTest.TestFramework" Version="3.6.4" />
    <PackageVersion Include="FluentAssertions" Version="8.0.1" />
    <PackageVersion Include="Moq" Version="4.20.72" />
    <PackageVersion Include="Shouldly" Version="4.2.1" />
    <PackageVersion Include="NBuilder" Version="6.1.0" />
    <PackageVersion Include="Microsoft.EntityFrameworkCore.Sqlite" Version="10.0.16" />
  </ItemGroup>
</Project>
```

Project files reference these packages without a `Version` attribute.

The mediator is not a NuGet package. It lives in `BuildingBlocks.Application/Mediation` (see [ADR-0005](../adr/0005-in-house-mediator-and-framework-switch.md)).

### Step 10: Create domain folder structure

Inside `Core/Scheduling/Scheduling.Domain/`, create:
```
Patients/
├── Patient.cs
├── PatientStatus.cs
└── Events/
    ├── PatientCreatedEvent.cs
    ├── PatientSuspendedEvent.cs
    ├── PatientActivatedEvent.cs
    └── PatientDeletedEvent.cs
```

**Why organize by aggregate?** All Patient-related code lives together. If Patient ever becomes its own microservice, it's easy to extract.

### Step 11: Configure Scheduling.WebApi Project

Location: `WebApplications/Scheduling.WebApi/Program.cs`

```csharp
using BuildingBlocks.WebApplications.OpenApi;
using Scheduling.Application;
using Scheduling.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Add controllers
builder.Services.AddControllers();

// Add OpenAPI document generation
builder.Services.AddOpenApi();

// Get connection string
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

// Add Infrastructure (DbContext, UnitOfWork)
builder.Services.AddSchedulingInfrastructure(connectionString);

// Add Application (handlers, validators)
builder.Services.AddSchedulingApplication();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    // Use Scalar for OpenAPI documentation UI
    app.UseOpenApiWithScalar("Scheduling API");
}

app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();

app.Run();
```

**Key configuration:**
- `AddSchedulingInfrastructure` - Registers DbContext and UnitOfWork
- `AddSchedulingApplication` - Registers handlers and validators (`AddBoundedContext`)
- `UseOpenApiWithScalar("Scheduling API")` - Configures OpenAPI document and Scalar UI
  - Each bounded context passes its own title (e.g., "Scheduling API", "Billing API")
  - Scalar UI available at `/scalar/v1` in development
  - Raw OpenAPI JSON document remains at `/openapi/v1.json`

### Step 12: Build and verify

```bash
dotnet build DDD.sln
```

Should build with 0 errors.

---

## Verification Checklist

After completing the steps, verify:

- [ ] `BuildingBlocks.Domain.csproj` exists with no package dependency
- [ ] `BuildingBlocks.Infrastructure.EfCore.csproj` exists with EF Core packages
- [ ] `BuildingBlocks.WebApplications.csproj` exists with Scalar.AspNetCore
- [ ] `Scheduling.Domain.csproj` only references `BuildingBlocks.Domain`
- [ ] `Scheduling.Application.csproj` references `Scheduling.Domain` and `BuildingBlocks.Application`, and has no MediatR package and no EF Core reference
- [ ] `Scheduling.Infrastructure.csproj` references Domain, Application, and `BuildingBlocks.Infrastructure.EfCore`
- [ ] `Directory.Packages.props` exists at solution root
- [ ] Solution builds successfully
- [ ] Scalar UI accessible at `/scalar/v1` when running in development

---

## What You Learned

1. **Dependency Inversion** - Domain defines interfaces, Infrastructure implements them
2. **Layer Separation** - Each layer has a single responsibility
3. **Testability** - Domain can be tested without database or web framework

→ Next: [03-building-patient-aggregate.md](./03-building-patient-aggregate.md) - Building the Patient Aggregate
