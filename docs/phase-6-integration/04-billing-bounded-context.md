# Billing Bounded Context - Cross-BC Communication

> **Historical material.** This page was written when the repo used MediatR and MassTransit. Both were removed in issue #37 for licensing reasons; Wolverine is now the mediator and the only messaging framework. The concepts here still apply, but the code does not match the repo any more. See [ADR-0004](../adr/0004-wolverine-only-messaging-and-mediator.md) and [Wolverine as the Mediator](../phase-3-cqrs/06-wolverine-mediator.md).

## Overview

This document covers adding a second bounded context (Billing) to demonstrate cross-bounded-context communication via integration events. The Billing context reacts to events from the Scheduling context, creating a `BillingProfile` when a new patient is created.

**Why a second bounded context?**
- Demonstrates real-world event-driven architecture
- Shows how bounded contexts remain decoupled yet coordinated
- Illustrates the Shared IntegrationEvents project pattern
- Provides a template for adding additional bounded contexts

---

## Architecture: Scheduling to Billing Communication

```
+-----------------------------------------------------------------------------+
|                              SCHEDULING CONTEXT                              |
+-----------------------------------------------------------------------------+
|                                                                              |
|  +------------------+     +------------------------+     +----------------+  |
|  |  PatientController|---->|CreatePatientCommandHandler|---->| Patient.Create |  |
|  +------------------+     +------------------------+     +--------+-------+  |
|                                                                  |           |
|                                                    AddDomainEvent(PatientCreatedEvent)
|                                                                  |           |
|                           +------------------------+             v           |
|                           |PatientCreatedEventHandler|<---- MediatR dispatch |
|                           +------------------------+                         |
|                                      |                                       |
|                     _uow.QueueIntegrationEvent(PatientCreatedIntegrationEvent)
|                                      |                                       |
+--------------------------------------+---------------------------------------+
                                       |
                                       v
                           +------------------------+
                           |       RabbitMQ         |
                           | PatientCreatedIntegration|
                           |         Event          |
                           +------------------------+
                                       |
                                       v
+-----------------------------------------------------------------------------+
|                               BILLING CONTEXT                                |
+-----------------------------------------------------------------------------+
|                                                                              |
|  +----------------------------------------+                                  |
|  |PatientCreatedIntegrationEventHandler    |                                  |
|  +--------------------+-------------------+                                  |
|                       |                                                      |
|                       v                                                      |
|  +----------------------------------------+     +------------------------+   |
|  | CreateBillingProfileCommandHandler      |---->|  BillingProfile.Create |   |
|  +----------------------------------------+     +------------------------+   |
|                                                                              |
+-----------------------------------------------------------------------------+
```

### Event Flow Summary

1. **Scheduling**: `Patient.Create()` raises `PatientCreatedEvent` (domain event)
2. **Scheduling**: `PatientCreatedEventHandler` queues `PatientCreatedIntegrationEvent`
3. **MassTransit**: Event published to RabbitMQ after transaction commits
4. **Billing**: `PatientCreatedIntegrationEventHandler` consumes the event
5. **Billing**: Handler sends `CreateBillingProfileCommand` via MediatR
6. **Billing**: `BillingProfile` entity created with reference to patient ID

---

## Billing Context Overview

The Billing context manages financial aspects of patient care:

| Concept | Description |
|---------|-------------|
| **BillingProfile** | Aggregate root - represents a patient's billing information |
| **PatientId** | Reference to the patient in Scheduling context |
| **PaymentMethod** | Value object - stored payment method details (owned entity) |

### Bounded Context Boundaries

```
+---------------------------+     +---------------------------+
|     SCHEDULING CONTEXT    |     |      BILLING CONTEXT      |
+---------------------------+     +---------------------------+
| Patient                   |     | BillingProfile            |
|   - PatientId (Guid)      |     |   - BillingProfileId      |
|   - FirstName             |     |   - PatientId             |
|   - LastName              |     |   - Email                 |
|   - Email                 |     |   - FullName              |
|   - DateOfBirth           |     |   - BillingAddress        |
|                           |     |   - PaymentMethod         |
+---------------------------+     +---------------------------+
        |                                    ^
        | PatientCreatedIntegrationEvent     |
        +----------------------------------->+
```

**Key principle**: The Billing context does NOT reference `Patient` directly. It maintains its own `BillingProfile` entity and stores the `PatientId` for correlation. This keeps contexts decoupled.

---

## Project Structure

Create the Billing bounded context with the same Clean Architecture layers as Scheduling:

```
Core/
+-- Billing/
    +-- Billing.Domain/
    |   +-- BillingProfiles/
    |   |   +-- BillingProfile.cs              # Aggregate root
    |   |   +-- PaymentMethod.cs               # Value object (record)
    |   |   +-- Events/
    |   |       +-- BillingProfileCreatedEvent.cs
    |
    +-- Billing.Application/
    |   +-- BillingProfiles/
    |   |   +-- Commands/
    |   |   |   +-- CreateBillingProfileCommand.cs
    |   |   |   +-- CreateBillingProfileCommandHandler.cs
    |   |   +-- Queries/                       # (planned)
    |   +-- ServiceCollectionExtensions.cs
    |
    +-- Billing.Infrastructure/
    |   +-- Persistence/
    |   |   +-- BillingDbContext.cs
    |   |   +-- Configurations/
    |   |       +-- BillingProfileConfiguration.cs
    |   +-- Consumers/
    |   |   +-- MassTransit/
    |   |   |   +-- PatientCreatedIntegrationEventHandler.cs
    |   |   +-- Wolverine/
    |   |       +-- PatientCreatedHandler.cs
    |   +-- ServiceCollectionExtensions.cs
    |
    +-- Billing.WebApi/                        # Separate API host (for Aspire)
        +-- Controllers/
        +-- Program.cs
        +-- appsettings.json
```

---

## Step-by-Step Implementation

### Step 1: Create Projects

```bash
# Navigate to solution root
cd C:\projects\DDD\DDD

# Create Billing.Domain
dotnet new classlib -n Billing.Domain -o Core/Billing/Billing.Domain
dotnet sln add Core/Billing/Billing.Domain

# Create Billing.Application
dotnet new classlib -n Billing.Application -o Core/Billing/Billing.Application
dotnet sln add Core/Billing/Billing.Application

# Create Billing.Infrastructure
dotnet new classlib -n Billing.Infrastructure -o Core/Billing/Billing.Infrastructure
dotnet sln add Core/Billing/Billing.Infrastructure

# Create Billing.WebApi (separate host for Aspire)
dotnet new webapi -n Billing.WebApi -o Core/Billing/Billing.WebApi
dotnet sln add Core/Billing/Billing.WebApi
```

### Step 2: Add Project References

```bash
# Billing.Domain references BuildingBlocks.Domain
cd Core/Billing/Billing.Domain
dotnet add reference ../../../BuildingBlocks/BuildingBlocks.Domain

# Billing.Application references Billing.Domain and BuildingBlocks.Application
cd ../Billing.Application
dotnet add reference ../Billing.Domain
dotnet add reference ../../../BuildingBlocks/BuildingBlocks.Application

# Billing.Infrastructure references Billing.Application, BuildingBlocks.Infrastructure, and IntegrationEvents
cd ../Billing.Infrastructure
dotnet add reference ../Billing.Application
dotnet add reference ../../../BuildingBlocks/BuildingBlocks.Infrastructure.EfCore
dotnet add reference ../../../BuildingBlocks/BuildingBlocks.Infrastructure.MassTransit
dotnet add reference ../../../Shared/IntegrationEvents

# Billing.WebApi references Billing.Infrastructure and BuildingBlocks
cd ../Billing.WebApi
dotnet add reference ../Billing.Infrastructure
dotnet add reference ../../../BuildingBlocks/BuildingBlocks.WebApplications
dotnet add reference ../../../BuildingBlocks/BuildingBlocks.Infrastructure.MassTransit
```

### Step 3: Create BillingProfile Entity

**Billing.Domain/BillingProfiles/BillingProfile.cs**:

```csharp
using BuildingBlocks.Domain;
using Billing.Domain.BillingProfiles.Events;

namespace Billing.Domain.BillingProfiles;

/// <summary>
/// Aggregate root representing a patient's billing information.
/// Created when a PatientCreatedIntegrationEvent is received from Scheduling.
/// </summary>
public class BillingProfile : Entity
{
    /// <summary>
    /// Reference to the patient in the Scheduling bounded context.
    /// </summary>
    public Guid PatientId { get; private set; }

    /// <summary>
    /// Contact email for billing communications.
    /// Copied from the integration event - not synchronized automatically.
    /// </summary>
    public string Email { get; private set; } = null!;

    /// <summary>
    /// Display name for invoices and communications.
    /// </summary>
    public string FullName { get; private set; } = null!;

    /// <summary>
    /// Billing address (optional, can be set later).
    /// </summary>
    public string? BillingAddress { get; private set; }

    /// <summary>
    /// When the billing profile was created.
    /// </summary>
    public DateTime CreatedAt { get; private set; }

    // Private constructor for EF Core
    private BillingProfile() { }

    /// <summary>
    /// Creates a new billing profile for a patient.
    /// </summary>
    public static BillingProfile Create(
        Guid patientId,
        string email,
        string fullName)
    {
        var profile = new BillingProfile
        {
            Id = Guid.NewGuid(),
            PatientId = patientId,
            Email = email,
            FullName = fullName,
            CreatedAt = DateTime.UtcNow
        };

        profile.AddDomainEvent(new BillingProfileCreatedEvent(
            profile.Id,
            patientId,
            email,
            fullName));

        return profile;
    }

    /// <summary>
    /// Updates the billing address.
    /// </summary>
    public void UpdateBillingAddress(string address)
    {
        BillingAddress = address;
    }
}
```

**Billing.Domain/BillingProfiles/Events/BillingProfileCreatedEvent.cs**:

```csharp
using BuildingBlocks.Domain.Events;

namespace Billing.Domain.BillingProfiles.Events;

/// <summary>
/// Domain event raised when a billing profile is created.
/// </summary>
public record BillingProfileCreatedEvent(
    Guid BillingProfileId,
    Guid PatientId,
    string Email,
    string FullName
) : IDomainEvent;
```

### Step 4: Create Command and Handler

**Billing.Application/BillingProfiles/Commands/CreateBillingProfileCommand.cs**:

```csharp
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Dtos;

namespace Billing.Application.BillingProfiles.Commands;

/// <summary>
/// Command to create a billing profile for a patient.
/// Typically triggered by PatientCreatedIntegrationEvent.
/// </summary>
public record CreateBillingProfileCommand : Command<CreateBillingProfileCommandResponse>
{
    /// <summary>
    /// The patient's ID from the Scheduling context.
    /// </summary>
    public required Guid PatientId { get; init; }

    /// <summary>
    /// Contact email for billing.
    /// </summary>
    public required string Email { get; init; }

    /// <summary>
    /// Patient's full name for invoices.
    /// </summary>
    public required string FullName { get; init; }
}

/// <summary>
/// Response for CreateBillingProfileCommand.
/// </summary>
public class CreateBillingProfileCommandResponse : SuccessOrFailureDto
{
    /// <summary>
    /// The ID of the created billing profile.
    /// </summary>
    public Guid BillingProfileId { get; set; }
}
```

**Billing.Application/BillingProfiles/Commands/CreateBillingProfileCommandHandler.cs**:

```csharp
using Billing.Domain.BillingProfiles;
using BuildingBlocks.Application.Interfaces;
using MediatR;

namespace Billing.Application.BillingProfiles.Commands;

public class CreateBillingProfileCommandHandler
    : IRequestHandler<CreateBillingProfileCommand, CreateBillingProfileCommandResponse>
{
    private readonly IUnitOfWork _uow;

    public CreateBillingProfileCommandHandler(IUnitOfWork uow)
    {
        _uow = uow;
    }

    public async Task<CreateBillingProfileCommandResponse> Handle(
        CreateBillingProfileCommand request,
        CancellationToken cancellationToken)
    {
        // Check if profile already exists (idempotency)
        var existingProfile = await _uow
            .RepositoryFor<BillingProfile>()
            .FirstOrDefaultAsync(bp => bp.PatientId == request.PatientId, cancellationToken);

        if (existingProfile != null)
        {
            // Already processed - return existing ID (idempotent)
            return new CreateBillingProfileCommandResponse
            {
                Success = true,
                BillingProfileId = existingProfile.Id
            };
        }

        // Create new billing profile
        var profile = BillingProfile.Create(
            request.PatientId,
            request.Email,
            request.FullName);

        _uow.RepositoryFor<BillingProfile>().Add(profile);
        await _uow.SaveChangesAsync(cancellationToken);

        return new CreateBillingProfileCommandResponse
        {
            Success = true,
            BillingProfileId = profile.Id
        };
    }
}
```

**Billing.Application/BillingProfiles/Commands/CreateBillingProfileCommandValidator.cs**:

```csharp
using FluentValidation;

namespace Billing.Application.BillingProfiles.Commands;

public class CreateBillingProfileCommandValidator
    : AbstractValidator<CreateBillingProfileCommand>
{
    public CreateBillingProfileCommandValidator()
    {
        RuleFor(x => x.PatientId)
            .NotEmpty()
            .WithMessage("Patient ID is required");

        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress()
            .WithMessage("Valid email is required");

        RuleFor(x => x.FullName)
            .NotEmpty()
            .MaximumLength(200)
            .WithMessage("Full name is required (max 200 characters)");
    }
}
```

### Step 5: Consume PatientCreatedIntegrationEvent

#### MassTransit Consumer

**Billing.Infrastructure/Consumers/MassTransit/PatientCreatedIntegrationEventHandler.cs**:

```csharp
using Billing.Application.BillingProfiles.Commands;
using BuildingBlocks.Infrastructure.MassTransit;
using IntegrationEvents.Scheduling;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Billing.Infrastructure.Consumers.MassTransit;

/// <summary>
/// MassTransit consumer for PatientCreatedIntegrationEvent from the Scheduling context.
/// Creates a BillingProfile for the new patient.
/// </summary>
public class PatientCreatedIntegrationEventHandler
    : IntegrationEventHandler<PatientCreatedIntegrationEvent>
{
    private readonly IMediator _mediator;

    public PatientCreatedIntegrationEventHandler(
        IMediator mediator,
        ILogger<PatientCreatedIntegrationEventHandler> logger) : base(logger)
    {
        _mediator = mediator;
    }

    protected override async Task HandleAsync(
        PatientCreatedIntegrationEvent message,
        CancellationToken cancellationToken)
    {
        Logger.LogInformation(
            "MassTransit: Creating billing profile for patient {PatientId} ({FullName})",
            message.PatientId,
            $"{message.FirstName} {message.LastName}");

        var command = new CreateBillingProfileCommand
        {
            PatientId = message.PatientId,
            Email = message.Email,
            FullName = $"{message.FirstName} {message.LastName}"
        };

        var response = await _mediator.Send(command, cancellationToken);

        Logger.LogInformation(
            "Created billing profile {BillingProfileId} for patient {PatientId}",
            response.BillingProfileId,
            message.PatientId);
    }
}
```

#### Wolverine Handler Alternative

When using Wolverine, the handler is a plain class in a separate folder:

**Billing.Infrastructure/Consumers/Wolverine/PatientCreatedHandler.cs**:

```csharp
using Billing.Application.BillingProfiles.Commands;
using IntegrationEvents.Scheduling;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Billing.Infrastructure.Consumers.Wolverine;

/// <summary>
/// Wolverine handler for PatientCreatedIntegrationEvent from the Scheduling context.
/// Creates a BillingProfile for the new patient.
/// </summary>
public class PatientCreatedHandler
{
    public async Task Handle(
        PatientCreatedIntegrationEvent message,
        IMediator mediator,
        ILogger<PatientCreatedHandler> logger,
        CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Wolverine: Received PatientCreatedIntegrationEvent for {PatientId} ({FullName})",
            message.PatientId,
            $"{message.FirstName} {message.LastName}");

        var command = new CreateBillingProfileCommand
        {
            PatientId = message.PatientId,
            Email = message.Email,
            FullName = $"{message.FirstName} {message.LastName}"
        };

        var response = await mediator.Send(command, cancellationToken);

        logger.LogInformation(
            "Created billing profile {BillingProfileId} for patient {PatientId}",
            response.BillingProfileId,
            message.PatientId);
    }
}
```

**Folder organization** when supporting both frameworks:

```
Billing.Infrastructure/
└── Consumers/
    ├── MassTransit/
    │   └── PatientCreatedIntegrationEventHandler.cs   ← MassTransit consumer
    └── Wolverine/
        └── PatientCreatedHandler.cs                    ← Wolverine handler
```

### Step 6: Create EF Core Configuration

**Billing.Infrastructure/Persistence/BillingDbContext.cs**:

```csharp
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

public class BillingDbContext : DbContext
{
    public BillingDbContext(DbContextOptions<BillingDbContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(BillingDbContext).Assembly);
    }
}
```

**Billing.Infrastructure/Persistence/Configurations/BillingProfileConfiguration.cs**:

```csharp
using Billing.Domain.BillingProfiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Billing.Infrastructure.Persistence.Configurations;

public class BillingProfileConfiguration : IEntityTypeConfiguration<BillingProfile>
{
    public void Configure(EntityTypeBuilder<BillingProfile> builder)
    {
        builder.ToTable("BillingProfiles");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.PatientId)
            .IsRequired();

        // Index for quick lookups by patient ID
        builder.HasIndex(x => x.PatientId)
            .IsUnique();

        builder.Property(x => x.Email)
            .HasMaxLength(256)
            .IsRequired();

        builder.Property(x => x.FullName)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(x => x.BillingAddress)
            .HasMaxLength(500);

        builder.Property(x => x.CreatedAt)
            .IsRequired();

        // Ignore domain events (handled by EfCoreUnitOfWork)
        builder.Ignore(x => x.DomainEvents);
    }
}
```

### Step 7: Create Service Collection Extensions

**Billing.Application/ServiceCollectionExtensions.cs**:

```csharp
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Billing.Application;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddBillingApplication(this IServiceCollection services)
    {
        services.AddBoundedContext(typeof(ServiceCollectionExtensions).Assembly);

        // Add any Billing-specific services here

        return services;
    }
}
```

**Billing.Infrastructure/ServiceCollectionExtensions.cs**:

```csharp
using Billing.Infrastructure.Persistence;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Infrastructure.EfCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Billing.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddBillingInfrastructure(
        this IServiceCollection services,
        string connectionString)
    {
        services.AddDbContext<BillingDbContext>(options =>
            options.UseSqlServer(connectionString));

        services.AddScoped<IUnitOfWork, EfCoreUnitOfWork<BillingDbContext>>();

        return services;
    }
}
```

### Step 8: Create Billing.WebApi

**Billing.WebApi/Program.cs** (MassTransit version):

```csharp
using Billing.Application;
using Billing.Infrastructure;
using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.MassTransit.Configuration;
using BuildingBlocks.WebApplications.Filters;
using BuildingBlocks.WebApplications.Json;
using BuildingBlocks.WebApplications.OpenApi;

var builder = WebApplication.CreateBuilder(args);

// Add controllers
builder.Services.AddControllers(options =>
{
    options.SuppressAsyncSuffixInActionNames = false;
    options.Filters.Add<ExceptionToJsonFilter>();
}).AddJsonOptions(options =>
{
    options.JsonSerializerOptions.Converters.Add(new SmartEnumJsonConverterFactory());
});

builder.Services.AddOpenApi();

// Add Billing infrastructure
// Connection string from user secrets (shared UserSecretsId with AppHost)
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddBillingInfrastructure(connectionString);
builder.Services.AddBillingApplication();
builder.Services.AddDefaultPipelineBehaviors();

// Add MassTransit for event consumption
// RabbitMQ connection string injected by Aspire via WithReference(messaging)
builder.Services.AddMassTransitEventBus(builder.Configuration, configure =>
{
    // Register consumers from Billing.Infrastructure
    configure.AddConsumers(typeof(Billing.Infrastructure.ServiceCollectionExtensions).Assembly);
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseOpenApiWithScalar("Billing API");
}

app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();

app.Run();
```

#### Framework Selection in Billing.WebApi

To support both MassTransit and Wolverine in the same codebase, use a configuration value to determine which framework to activate:

```csharp
// Billing.WebApi/Program.cs
var builder = WebApplication.CreateBuilder(args);

// Add controllers and infrastructure (same as before)
builder.Services.AddControllers(options =>
{
    options.SuppressAsyncSuffixInActionNames = false;
    options.Filters.Add<ExceptionToJsonFilter>();
}).AddJsonOptions(options =>
{
    options.JsonSerializerOptions.Converters.Add(new SmartEnumJsonConverterFactory());
});

builder.Services.AddOpenApi();

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddBillingInfrastructure(connectionString);
builder.Services.AddBillingApplication();
builder.Services.AddDefaultPipelineBehaviors();

// Choose messaging framework based on configuration
var messagingFramework = builder.Configuration.GetValue<string>("MessagingFramework") ?? "MassTransit";

if (messagingFramework == "Wolverine")
{
    // Historical: AddWolverineEventBus and the MessagingFramework switch no longer exist.
    // The current call is AddWolverineMessaging<BillingDbContext>(connectionString, BillingDbContext.WolverineSchema, [assemblies]), see Billing.WebApi/Program.cs.
    builder.AddWolverineEventBus<BillingDbContext>(connectionString, "wolverine_billing", opts =>
    {
        // Handler discovery is filtered by IIntegrationEvent in WolverineExtensions
        // Just specify which assemblies to scan
        opts.Discovery.IncludeAssembly(typeof(Billing.Infrastructure.Consumers.Wolverine.PatientCreatedHandler).Assembly);
    });
}
else
{
    builder.Services.AddMassTransitEventBus(builder.Configuration, cfg =>
    {
        cfg.AddConsumers(typeof(Billing.Infrastructure.ServiceCollectionExtensions).Assembly);
    });
}

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseOpenApiWithScalar("Billing API");
}

app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();

app.Run();
```

Set `MessagingFramework` in `appsettings.json` or environment variables:

```json
{
  "MessagingFramework": "MassTransit",
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  },
  "AllowedHosts": "*"
}
```

> **Why Both Consumers Can Coexist in the Same Assembly**
>
> MassTransit only registers classes explicitly added via `AddConsumer<T>()`. Wolverine only scans assemblies passed to `Discovery.IncludeAssembly()`. Since only one framework is active at a time (controlled by `MessagingFramework` config), the other framework's handlers are just unused classes in the assembly — they don't cause conflicts.
>
> To switch frameworks, simply change the `MessagingFramework` configuration value and restart the service. No code changes needed.

> **RabbitMQ cleanup when switching frameworks:** Each framework creates its own queues and exchange bindings in RabbitMQ. When you switch from one framework to the other, the previous framework's queues remain — RabbitMQ doesn't clean up infrastructure that's no longer declared. These stale queues stay bound to the message exchanges, so published messages get delivered to **both** the new consumer queue and the old one (where they pile up unconsumed). After switching, delete the stale queues from RabbitMQ management:
>
> | Switching to | Delete these stale queues |
> |---|---|
> | **Wolverine** | MassTransit consumer queues (e.g., `billing-patient-created` if MassTransit named it that, or the full consumer type name) |
> | **MassTransit** | `billing-patient-created`, `billing-patient-created_error` (Wolverine's explicit listener queues) |
>
> For local development with Aspire, the simplest option is to recreate the RabbitMQ container for a clean broker state.

**Note on appsettings.json:**
- `ConnectionStrings` section removed (moved to user secrets)
- `RabbitMQ` section removed (injected by Aspire)
- Connection strings are now in user secrets (shared `UserSecretsId` with AppHost)
- `MessagingFramework` setting controls which event bus implementation is used (MassTransit or Wolverine)

---

## Registering in Aspire AppHost

.NET Aspire orchestrates the services. Register Billing.WebApi in the AppHost.

**AppHost/Program.cs**:

```csharp
var builder = DistributedApplication.CreateBuilder(args);

// Add RabbitMQ with management plugin enabled
var messagingPassword = builder.AddParameter("messaging-password");
var messaging = builder.AddRabbitMQ("messaging", password: messagingPassword)
    .WithManagementPlugin()
    .WithDataVolume();

builder.AddProject<Projects.Scheduling_WebApi>("scheduling-webapi")
    .WithReference(messaging)
    .WaitFor(messaging);

builder.AddProject<Projects.Billing_WebApi>("billing-webapi")
    .WithReference(messaging)
    .WaitFor(messaging);

builder.Build().Run();
```

### Configuration with User Secrets

In this project, SQL Server is NOT managed by Aspire. Connection strings come from user secrets:

```csharp
// In Billing.WebApi/Program.cs
// SQL Server connection from user secrets (shared across all WebApi projects)
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
```

Aspire injects (via `WithReference(messaging)`):
- `ConnectionStrings:messaging` - RabbitMQ connection (Aspire-managed)

User secrets provide (via `dotnet user-secrets set`):
- `ConnectionStrings:DefaultConnection` - SQL Server connection (NOT Aspire-managed)

---

## Service-to-Service Communication Patterns

### Pattern 1: Event-Driven (Preferred)

```
Scheduling                    RabbitMQ                    Billing
    |                            |                           |
    | Publish(PatientCreated)    |                           |
    |--------------------------->|                           |
    |                            | Deliver to subscribers    |
    |                            |-------------------------->|
    |                            |                           | Create BillingProfile
    |                            |                           |
```

**Use for:**
- Data synchronization (creating corresponding entities)
- Notifications and triggers
- Eventual consistency scenarios

### Pattern 2: Request-Response (Use Sparingly)

```
Billing                       RabbitMQ                    Scheduling
    |                            |                           |
    | GetPatientRequest          |                           |
    |--------------------------->|-------------------------->|
    |                            |                           |
    |                            |<--------------------------|
    |<---------------------------|   GetPatientResponse      |
    |                            |                           |
```

**Use for:**
- Real-time data needs
- When you need a response before proceeding

**Implementation:**

```csharp
// In Billing context - request client
public class SomeService
{
    private readonly IRequestClient<GetPatientRequest> _client;

    public async Task<PatientData> GetPatientFromScheduling(Guid patientId)
    {
        var response = await _client.GetResponse<GetPatientResponse>(
            new GetPatientRequest { PatientId = patientId });
        return response.Message;
    }
}

// In Scheduling context - consumer
public class GetPatientRequestConsumer : IConsumer<GetPatientRequest>
{
    public async Task Consume(ConsumeContext<GetPatientRequest> context)
    {
        var patient = await _repository.GetById(context.Message.PatientId);
        await context.RespondAsync(new GetPatientResponse { ... });
    }
}
```

### Pattern 3: HTTP API (Direct Calls)

```
Billing                                                  Scheduling
    |                                                        |
    | GET /api/patients/{id}                                 |
    |------------------------------------------------------->|
    |<-------------------------------------------------------|
    |                        Patient JSON                    |
```

**Use for:**
- Admin/management operations
- When message broker overhead is unnecessary
- Synchronous queries with caching

**Implementation with Aspire Service Discovery:**

```csharp
// In Billing.WebApi/Program.cs
builder.Services.AddHttpClient<ISchedulingClient, SchedulingClient>(client =>
{
    // Aspire injects the service URL
    client.BaseAddress = new Uri("http://scheduling-webapi");
});

// Client implementation
public class SchedulingClient : ISchedulingClient
{
    private readonly HttpClient _httpClient;

    public async Task<PatientDto?> GetPatientAsync(Guid patientId)
    {
        var response = await _httpClient.GetAsync($"/api/patients/{patientId}");
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<PatientDto>();
    }
}
```

---

## Shared IntegrationEvents Project

Integration events are defined in a shared project that both contexts reference:

```
Shared/
+-- IntegrationEvents/
    +-- IntegrationEvents.csproj
    +-- Scheduling/
        +-- PatientCreatedIntegrationEvent.cs
        +-- PatientSuspendedIntegrationEvent.cs
        +-- PatientActivatedIntegrationEvent.cs
```

### Why a Shared Project?

| Approach | Pros | Cons |
|----------|------|------|
| **Shared project** | Type safety, compile-time checks, easy refactoring | Coupling through shared code |
| **Contracts per context** | Maximum isolation | Duplication, no compile-time checks |
| **Schema registry** | Version management, language-agnostic | Complexity, infrastructure overhead |

For a modular monolith, a shared project is pragmatic. For true microservices, consider a schema registry or contract-per-context.

### Event Naming Conventions

```csharp
// Pattern: {Entity}{Action}IntegrationEvent
namespace IntegrationEvents.Scheduling;

public record PatientCreatedIntegrationEvent : IntegrationEventBase { ... }
public record PatientSuspendedIntegrationEvent : IntegrationEventBase { ... }
public record PatientActivatedIntegrationEvent : IntegrationEventBase { ... }
```

---

## Full Event Flow Diagram

```
+-----------------------------------------------------------------------------+
|                        COMPLETE EVENT FLOW                                   |
+-----------------------------------------------------------------------------+

1. USER ACTION
   +----------+
   | POST     |
   | /patients|
   +----+-----+
        |
        v
2. SCHEDULING CONTEXT
   +------------------------------------------------------------------+
   |                                                                   |
   |  +--------------------+     +---------------------------+         |
   |  | PatientController  |---->| CreatePatientCommand      |         |
   |  +--------------------+     +---------------------------+         |
   |                                        |                          |
   |                                        v                          |
   |  +------------------------------------------------------------------+
   |  | TransactionBehavior                                              |
   |  +------------------------------------------------------------------+
   |  |  +-- BeginTransactionAsync()                                     |
   |  |                                                                  |
   |  |  +-- CreatePatientCommandHandler                                 |
   |  |  |       +-- Patient.Create()                                    |
   |  |  |       |       +-- AddDomainEvent(PatientCreatedEvent)         |
   |  |  |       +-- _uow.RepositoryFor<Patient>().Add(patient)          |
   |  |  |       +-- await _uow.SaveChangesAsync()                       |
   |  |  |               |                                               |
   |  |  |               +-- DispatchDomainEventsAsync()                 |
   |  |  |               |       +-- PatientCreatedEventHandler          |
   |  |  |               |               +-- Log                         |
   |  |  |               |               +-- QueueIntegrationEvent()     |
   |  |  |               +-- _context.SaveChangesAsync()                 |
   |  |  |                                                               |
   |  |  +-- CloseTransactionAsync()                                     |
   |  |       +-- CommitAsync()                                          |
   |  |       +-- PublishIntegrationEventsAsync() ---------------------->+ 3.
   |  +------------------------------------------------------------------+
   +------------------------------------------------------------------+
        |
        v
3. RABBITMQ
   +------------------------------------------------------------------+
   |  Exchange: IntegrationEvents.Scheduling:PatientCreatedIntegration |
   |                                                                   |
   |  Queues:                                                          |
   |    +-- scheduling-patient-created (Scheduling context, if any)    |
   |    +-- billing-patient-created (Billing context) ----------------->+ 4.
   +------------------------------------------------------------------+
        |
        v
4. BILLING CONTEXT
   +------------------------------------------------------------------+
   |                                                                   |
   |  +----------------------------------------+                       |
   |  | PatientCreatedIntegrationEventHandler  |                       |
   |  +----------------------------------------+                       |
   |              |                                                    |
   |              v                                                    |
   |  +----------------------------------------+                       |
   |  | CreateBillingProfileCommand            |                       |
   |  +----------------------------------------+                       |
   |              |                                                    |
   |              v                                                    |
   |  +----------------------------------------+                       |
   |  | CreateBillingProfileCommandHandler     |                       |
   |  |     +-- Check idempotency              |                       |
   |  |     +-- BillingProfile.Create()        |                       |
   |  |     +-- _uow.SaveChangesAsync()        |                       |
   |  +----------------------------------------+                       |
   |              |                                                    |
   |              v                                                    |
   |  +----------------------------------------+                       |
   |  | BillingDbContext                       |                       |
   |  |     INSERT INTO BillingProfiles        |                       |
   |  +----------------------------------------+                       |
   |                                                                   |
   +------------------------------------------------------------------+
```

---

## Database Migration

The Billing context shares the same SQL Server database as Scheduling. Each DbContext manages its own tables and migrations independently (see [03-database-migrations.md](../phase-2-ef-core/03-database-migrations.md) for how multi-context migrations work).

### Create the Billing migration

From the solution root:

```bash
dotnet ef migrations add InitialCreate \
  --project Core/Billing/Billing.Infrastructure \
  --startup-project WebApplications/Billing.WebApi \
  --context BillingDbContext \
  --output-dir Persistence/Migrations
```

This generates migration files in `Billing.Infrastructure/Persistence/Migrations/` that will create the `BillingProfiles` table.

### Apply the migration

```bash
dotnet ef database update \
  --project Core/Billing/Billing.Infrastructure \
  --startup-project WebApplications/Billing.WebApi \
  --context BillingDbContext
```

### Verify

In SQL Server Object Explorer, the DDD database should now contain:
- `dbo.BillingProfiles` — with columns for PaymentMethod stored as owned entity columns (`PaymentMethodType`, `PaymentMethodLast4`, `PaymentMethodCardholder`)
- `dbo.__EFMigrationsHistory` — tracking both Scheduling and Billing migrations

---

## Verification Checklist

### Project Structure
- [ ] Billing.Domain project created with BillingProfile entity
- [ ] Billing.Application project created with commands/handlers
- [ ] Billing.Infrastructure project created with EF Core and consumers
- [ ] Billing.WebApi project created as separate API host
- [ ] All project references configured correctly

### Integration Events
- [ ] PatientCreatedIntegrationEvent in Shared/IntegrationEvents/Scheduling
- [ ] Billing.Infrastructure references IntegrationEvents project
- [ ] Handler inherits from IntegrationEventHandler<T>

### Event Flow
- [ ] Creating a patient in Scheduling publishes PatientCreatedIntegrationEvent
- [ ] Billing context consumes the event
- [ ] BillingProfile created in Billing database
- [ ] Handler is idempotent (re-processing same event is safe)

### Aspire Integration
- [ ] Billing.WebApi registered in AppHost
- [ ] RabbitMQ reference added to Billing service
- [ ] SQL Server database reference added
- [ ] Services start and communicate correctly

### RabbitMQ Verification
- [ ] RabbitMQ Management UI shows billing queue
- [ ] Messages flow from Scheduling to Billing
- [ ] No messages stuck in queue (consumer is processing)

---

## Common Issues and Solutions

| Issue | Cause | Solution |
|-------|-------|----------|
| Handler not receiving messages | Consumer not registered | Add `configure.AddConsumers(typeof(Billing.Infrastructure.ServiceCollectionExtensions).Assembly)` |
| Duplicate BillingProfiles | Handler not idempotent | Check for existing profile by PatientId before creating |
| Connection refused to RabbitMQ | RabbitMQ not running or wrong config | Verify docker-compose up, check appsettings.json |
| EF Core "no service for type IUnitOfWork" | Wrong DI registration | Ensure AddBillingInfrastructure called with correct DbContext |
| Event not published | TransactionBehavior not wrapping command | Ensure command inherits from Command<T> |

---

## Summary

You have learned how to:

1. **Add a second bounded context** that remains decoupled from the first
2. **Consume integration events** using `IntegrationEventHandler<T>`
3. **Create corresponding entities** across bounded contexts (Patient -> BillingProfile)
4. **Maintain idempotency** in event handlers
5. **Register services in Aspire** for orchestrated deployment
6. **Use the shared IntegrationEvents project** for type-safe event contracts

The Billing context is now fully reactive to the Scheduling context, automatically creating billing profiles for new patients while remaining completely decoupled at the code level.

---

> Next: [05-observability.md](./05-observability.md) - Adding distributed tracing and logging with .NET Aspire
