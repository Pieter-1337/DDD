# Database Migrations

## Overview

Now we'll create the actual database using EF Core migrations.

---

## What You Need To Do

### Step 1: Add Design package to Scheduling.WebApi project

The migrations tool needs a startup project. Add the design package:

```bash
cd WebApplications/Scheduling.WebApi
dotnet add package Microsoft.EntityFrameworkCore.Design
```

**Note:** This project uses Central Package Management - see [Phase 1 documentation](../phase-1-ddd-fundamentals/03-building-patient-aggregate.md#understanding-central-package-management-cpm) for details on how CPM works.

### Step 2: Add connection string via User Secrets

Store connection strings in User Secrets (not appsettings.json) to keep credentials out of source control:

```bash
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Data Source=YOUR_SERVER;Initial Catalog=DDD;Integrated Security=true;TrustServerCertificate=True"
```

**Do NOT add `MultipleActiveResultSets=true` (MARS)**. MARS disables EF Core savepoints on transactions. Savepoints let EF Core safely roll back a failed `SaveChanges` without corrupting the entire transaction. With MARS enabled, a partial save failure leaves the transaction in an undefined state. EF Core doesn't need MARS — it materializes queries before executing the next one, so multiple active result sets never occur.

### Step 3: Register Infrastructure in Program.cs

Update `WebApplications/Scheduling.WebApi/Program.cs`:

```csharp
using Scheduling.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Add services
builder.Services.AddOpenApi();

// Add Infrastructure (EF Core)
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddSchedulingInfrastructure(connectionString);

var app = builder.Build();

// ... rest of file
```

### Step 4: Add Scheduling.WebApi reference to Infrastructure

```bash
cd WebApplications/Scheduling.WebApi
dotnet add reference ../../Core/Scheduling/Scheduling.Infrastructure/Scheduling.Infrastructure.csproj
```

### Step 5: Create the initial migration

From the solution root:

```bash
dotnet ef migrations add InitialCreate --project Core/Scheduling/Scheduling.Infrastructure --startup-project WebApplications/Scheduling.WebApi --output-dir Persistence/Migrations
```

**What this does:**
- `--project` - Where the DbContext lives
- `--startup-project` - Where the configuration (connection string) lives
- `--output-dir` - Where to put migration files

### Step 6: Review the migration

Check `Scheduling.Infrastructure/Persistence/Migrations/` for the generated files.

The `Up()` method creates the Patients table. The snippet is abridged from the current `Core/Scheduling/Scheduling.Infrastructure/Persistence/Migrations/20260116222802_InitialCreate.cs`:

```csharp
protected override void Up(MigrationBuilder migrationBuilder)
{
    migrationBuilder.CreateTable(
        name: "Patients",
        columns: table => new
        {
            Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
            FirstName = table.Column<string>(type: "nvarchar(max)", nullable: false),
            LastName = table.Column<string>(type: "nvarchar(max)", nullable: false),
            Email = table.Column<string>(type: "nvarchar(max)", nullable: false),
            PhoneNumber = table.Column<string>(type: "nvarchar(max)", nullable: true),
            DateOfBirth = table.Column<DateTime>(type: "datetime2", nullable: false),
            Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false)
        },
        constraints: table =>
        {
            table.PrimaryKey("PK_Patients", x => x.Id);
        });
}
```

**Note:** An earlier draft of this step showed `nvarchar(100)` columns and a unique `IX_Patients_Email` index. The generated migration does not have them, and the current configuration does not declare them either (see [01-setup-efcore.md](./01-setup-efcore.md)). The migrations have been regenerated since (for example `RemoveMassTransitOutboxTables` and `MapWolverineEnvelopeStorage`), so run `dotnet ef migrations list` to see the current set.

### Step 7: Apply the migration

```bash
dotnet ef database update --project Core/Scheduling/Scheduling.Infrastructure --startup-project WebApplications/Scheduling.WebApi
```

This creates the database and tables.

### Step 8: Verify in SQL Server Object Explorer

In Visual Studio:
1. View → SQL Server Object Explorer
2. Expand (localdb)\MSSQLLocalDB
3. Databases → DDD → Tables
4. You should see `dbo.Patients`

---

## Useful EF Core Commands

```bash
# Create a new migration
dotnet ef migrations add MigrationName --project Core/Scheduling/Scheduling.Infrastructure --startup-project WebApplications/Scheduling.WebApi --output-dir Persistence/Migrations

# Apply migrations
dotnet ef database update --project Core/Scheduling/Scheduling.Infrastructure --startup-project WebApplications/Scheduling.WebApi

# Remove last migration (if not applied)
dotnet ef migrations remove --project Core/Scheduling/Scheduling.Infrastructure --startup-project WebApplications/Scheduling.WebApi

# Generate SQL script (for production deployments)
dotnet ef migrations script --project Core/Scheduling/Scheduling.Infrastructure --startup-project WebApplications/Scheduling.WebApi
```

---

## Migrations with Multiple Bounded Contexts

When using DDD with multiple bounded contexts, each context has its own DbContext. Here's what you need to know:

### Each DbContext Needs Separate Migrations

EF Core tracks migrations **per DbContext**. If you have:
- `SchedulingDbContext` (Scheduling bounded context)
- `BillingDbContext` (Billing bounded context)
- `MedicalRecordsDbContext` (Medical Records bounded context)

You must create and apply migrations for **each one separately**.

### Using the `--context` Parameter

When you have multiple DbContexts in the same project, use `--context` to specify which one:

```bash
# Create migration for Scheduling context
dotnet ef migrations add InitialCreate \
  --project Core/Scheduling/Scheduling.Infrastructure \
  --startup-project WebApplications/Scheduling.WebApi \
  --context SchedulingDbContext \
  --output-dir Persistence/Migrations

# Create migration for Billing context
dotnet ef migrations add InitialCreate \
  --project Core/Billing/Billing.Infrastructure \
  --startup-project WebApplications/Billing.WebApi \
  --context BillingDbContext \
  --output-dir Persistence/Migrations

# Apply migrations for specific context
dotnet ef database update \
  --project Core/Scheduling/Scheduling.Infrastructure \
  --startup-project WebApplications/Scheduling.WebApi \
  --context SchedulingDbContext
```

**Note:** If you only have one DbContext in the project, `--context` is optional.

### How EF Core Tracks Migrations

EF Core creates a `__EFMigrationsHistory` table in your database that tracks applied migrations:

| MigrationId | ProductVersion |
|-------------|----------------|
| 20240115_InitialCreate_SchedulingDbContext | 9.0.0 |
| 20240115_InitialCreate_BillingDbContext | 9.0.0 |

Each context's migrations are tracked separately, allowing them to evolve independently.

### One Database, Multiple Contexts

```
┌─────────────────────────────────────────────────────────────┐
│                          DDD                                 │
├─────────────────────────────────────────────────────────────┤
│                                                              │
│  SchedulingDbContext        BillingDbContext                │
│  ┌─────────────────┐       ┌─────────────────┐              │
│  │ Patients        │       │ Invoices        │              │
│  │ Appointments    │       │ Payments        │              │
│  │ Doctors         │       │ PaymentMethods  │              │
│  └─────────────────┘       └─────────────────┘              │
│                                                              │
│  MedicalRecordsDbContext                                     │
│  ┌─────────────────┐                                         │
│  │ MedicalRecords  │                                         │
│  │ Diagnoses       │                                         │
│  └─────────────────┘                                         │
│                                                              │
│  __EFMigrationsHistory (shared, tracks all contexts)         │
│                                                              │
└─────────────────────────────────────────────────────────────┘
```

Each DbContext:
- Manages only its own tables
- Has its own entity configurations
- Lives in its own Infrastructure project
- Can be migrated independently

### Best Practices for Multi-Context Migrations

1. **Separate Infrastructure projects**: Each bounded context gets its own Infrastructure project with its own DbContext
2. **Consistent naming**: Use `{BoundedContext}DbContext` naming convention
3. **Independent evolution**: Contexts can add migrations at different times
4. **Same connection string**: All contexts can share the same database connection string
5. **No cross-context references**: Never reference entities from another context's tables

---

## Optional: Create a Test Controller

Create a controller to test the infrastructure setup (before implementing CQRS).

Location: `WebApplications/Scheduling.WebApi/Controllers/PatientsController.cs`

```csharp
using Microsoft.AspNetCore.Mvc;
using BuildingBlocks.Application.Interfaces;
using Scheduling.Domain.Patients;

namespace Scheduling.WebApi.Controllers;

[ApiController]
[Route("api/[controller]")]
public class PatientsController : ControllerBase
{
    private readonly IUnitOfWork _unitOfWork;

    public PatientsController(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    [HttpPost]
    public async Task<bool> Create(CreatePatientRequest request)
    {
        var patient = Patient.Create(
            request.FirstName,
            request.LastName,
            request.Email,
            request.DateOfBirth,
            request.PhoneNumber);

        _unitOfWork.RepositoryFor<Patient>().Add(patient);
        await _unitOfWork.SaveChangesAsync();

        return true;
    }
}

public record CreatePatientRequest(
    string FirstName,
    string LastName,
    string Email,
    DateTime DateOfBirth,
    string? PhoneNumber);
```

**Note:** This is a minimal, historical test controller. It is not in the current WebApi: `PatientsController` is now the CQRS controller from Phase 3 (it dispatches through `IMediator`), and `CreatePatientRequest` is the class in `Scheduling.Application`. Do not add this one alongside it.

### Test via Postman

1. Run the Scheduling.WebApi project: `dotnet run --project WebApplications/Scheduling.WebApi`
2. Note the port from the console output (e.g., `https://localhost:7xxx`)
3. In Postman, create a new request:
   - **Method:** POST
   - **URL:** `https://localhost:<port>/api/patients`
   - **Headers:** `Content-Type: application/json`
   - **Body (raw JSON):**
```json
{
  "firstName": "John",
  "lastName": "Doe",
  "email": "john@example.com",
  "dateOfBirth": "1990-01-15",
  "phoneNumber": "555-1234"
}
```
4. Click "Send"

### Test via curl

```bash
curl -X POST https://localhost:5001/api/patients \
  -H "Content-Type: application/json" \
  -d '{"firstName":"John","lastName":"Doe","email":"john@example.com","dateOfBirth":"1990-01-15"}'
```

---

## Verification Checklist

- [ ] Connection string in user secrets (not appsettings.json)
- [ ] Infrastructure registered in Program.cs
- [ ] Migration created successfully
- [ ] Database created with Patients table
- [ ] Patients table matches the current configuration (no unique index on `Email` is declared)
- [ ] (Optional) Test endpoint works

---

> Next: [04-domain-event-dispatching.md](./04-domain-event-dispatching.md) - Dispatching domain events and publishing integration events on save
