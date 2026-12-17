# Implementing the Repository with EF Core

## Overview

We use a **generic repository pattern** with a **Unit of Work** that provides repositories on demand via `RepositoryFor<T>()`. This eliminates the need for entity-specific repository classes like `PatientRepository`.

**Key components:**
- `IRepository<T>` - Interface in BuildingBlocks.Application
- `EfCoreRepository<TContext, TEntity>` - Generic implementation in BuildingBlocks.Infrastructure.EfCore
- `IUnitOfWork` - Interface with `RepositoryFor<T>()`, `QueueIntegrationEvent()`, and `SaveChangesAsync()`
- `EfCoreUnitOfWork<TContext>` - Generic implementation with integration event publishing
- `IEntityDto<TEntity, TDto>` - Interface for DTO projections

---

## What You Need To Do

### Step 1: Shared BuildingBlocks Project Structure

The generic repository interfaces and implementations are split across projects:

```
BuildingBlocks/
+-- BuildingBlocks.Domain/                 <- Pure domain abstractions
|   +-- Entity.cs
|   +-- IEntityBase.cs                     <- Only marker interface (namespace BuildingBlocks.Domain)
|   +-- Events/                            <- IDomainEvent, IHasDomainEvents
|
+-- BuildingBlocks.Application/            <- Application layer contracts
|   +-- Interfaces/
|   |   +-- IRepository.cs
|   |   +-- IUnitOfWork.cs
|   |   +-- IEntityDto.cs
|   |   +-- IQueryExecutor.cs
|   +-- Messaging/
|   |   +-- IEventBus.cs
|   |   +-- IIntegrationEvent.cs
|   |   +-- IntegrationEventBase.cs
|   +-- DomainEvents/                      <- IDomainEventDispatcher, IDomainEventHandler<T>
|
+-- BuildingBlocks.Infrastructure.EfCore/  <- EF Core infrastructure
    +-- EfCoreRepository.cs
    +-- EfCoreUnitOfWork.cs
    +-- EfCoreQueryExecutor.cs
```

Phase 2 builds this structure step by step; the files above are the current layout.

### Step 2: IEntityBase Interface

Location: `BuildingBlocks/BuildingBlocks.Domain/IEntityBase.cs`

```csharp
namespace BuildingBlocks.Domain;

public interface IEntityBase
{
    Guid Id { get; set; }
}
```

All domain entities inherit from `Entity` (`BuildingBlocks/BuildingBlocks.Domain/Entity.cs`), which implements this interface.

### Step 3: IEntityDto Interface

Location: `BuildingBlocks/BuildingBlocks.Application/Interfaces/IEntityDto.cs`

```csharp
using System.Linq.Expressions;

namespace BuildingBlocks.Application.Interfaces;

public interface IEntityDto<TEntity, TDto> where TDto : IEntityDto<TEntity, TDto>
{
    static abstract Expression<Func<TEntity, TDto>> Project { get; }
    static abstract TDto ToDto(TEntity entity);
}
```

**Key points:**
- `Project` - Expression tree for EF Core SQL translation (efficient)
- `ToDto` - For in-memory mapping when entity already loaded
- Early draft named these `Projection` and `FromEntity`; the codebase uses `Project` and `ToDto`

### Step 4: IRepository Interface

Location: `BuildingBlocks.Application/Interfaces/IRepository.cs`

Simplified: the current interface also has `GetAllAsListAsync`, `GetAllAsDtosAsync<TDto>`, a navigation overload of `FirstOrDefaultAsDtoAsync` and `FirstOrDefaultWithProjectionAsync` (see [Phase 3 – Queries](../phase-3-cqrs/03-queries-and-handlers.md)).

```csharp
using System.Linq.Expressions;
using BuildingBlocks.Domain;

namespace BuildingBlocks.Application.Interfaces;

public interface IRepository<TEntity> where TEntity : class, IEntityBase
{
    IQueryable<TEntity> GetAll(Expression<Func<TEntity, bool>>? filter = null);
    Task<TEntity?> FirstOrDefaultAsync(Expression<Func<TEntity, bool>> filter, CancellationToken ct = default);

    Task<TDto?> FirstOrDefaultAsDtoAsync<TDto>(
        Expression<Func<TEntity, bool>> filter,
        CancellationToken ct = default)
        where TDto : class, IEntityDto<TEntity, TDto>;

    Task<TEntity?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<bool> ExistsAsync(Guid id, CancellationToken ct = default);
    Task<bool> ExistsAsync(Expression<Func<TEntity, bool>> filter, CancellationToken ct = default);
    void Add(TEntity entity);
    void Remove(TEntity entity);
}
```

**Key design decisions:**
- `GetAll()` is the foundation - all query methods build on it
- `FirstOrDefaultAsync()` is a convenience method that uses `GetAll()` internally
- `FirstOrDefaultAsDtoAsync()` - Projects directly to DTO for efficient queries
- No `Update()` method - EF Core change tracking handles updates automatically
- `IQueryable` is exposed only from the repository's own `GetAll`. Application cannot call EF's `ToListAsync` (no EF reference), so list reads use `GetAllAsListAsync` or `IQueryExecutor` (see Common Operations below)

### Step 5: Generic Repository Implementation

Location: `BuildingBlocks/BuildingBlocks.Infrastructure.EfCore/EfCoreRepository.cs`

Simplified/early version. The current file (`BuildingBlocks/BuildingBlocks.Infrastructure.EfCore/EfCoreRepository.cs`) implements the full `IRepository<TEntity>` shown in Step 4, and `GetByIdAsync` checks the change tracker's local cache before querying.

```csharp
using System.Linq.Expressions;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Domain;
using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Infrastructure.EfCore;

public class EfCoreRepository<TContext, TEntity> : IRepository<TEntity>
    where TEntity : class, IEntityBase
    where TContext : DbContext
{
    private readonly TContext _context;
    private readonly DbSet<TEntity> _dbSet;

    public EfCoreRepository(TContext context)
    {
        _context = context;
        _dbSet = _context.Set<TEntity>();
    }

    public IQueryable<TEntity> GetAll(Expression<Func<TEntity, bool>>? filter = null)
    {
        var query = _dbSet.AsQueryable();

        if (filter != null)
            query = query.Where(filter);

        return query;
    }

    public async Task<TEntity?> FirstOrDefaultAsync(Expression<Func<TEntity, bool>> filter, CancellationToken ct = default)
    {
        return await GetAll(filter).FirstOrDefaultAsync(ct);
    }

    public async Task<TDto?> FirstOrDefaultAsDtoAsync<TDto>(
        Expression<Func<TEntity, bool>> filter,
        CancellationToken ct = default)
        where TDto : class, IEntityDto<TEntity, TDto>
    {
        return await GetAll(filter)
            .Select(TDto.Project)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<TEntity?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _dbSet.FindAsync([id], ct);
    }

    public async Task<bool> ExistsAsync(Guid id, CancellationToken ct = default)
    {
        return await _dbSet.AnyAsync(e => e.Id == id, ct);
    }

    public async Task<bool> ExistsAsync(Expression<Func<TEntity, bool>> filter, CancellationToken ct = default)
    {
        return await _dbSet.AnyAsync(filter, ct);
    }

    public void Add(TEntity entity)
    {
        _dbSet.Add(entity);
    }

    public void Remove(TEntity entity)
    {
        _dbSet.Remove(entity);
    }
}
```

**Key points:**
- `FirstOrDefaultAsDtoAsync` uses `TDto.Project` (static abstract member)
- EF Core translates the projection expression to efficient SQL
- Only the columns needed for the DTO are selected

### Step 6: IUnitOfWork Interface

Location: `BuildingBlocks.Application/Interfaces/IUnitOfWork.cs`

```csharp
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;

namespace BuildingBlocks.Application.Interfaces;

public interface IUnitOfWork
{
    IRepository<T> RepositoryFor<T>() where T : class, IEntityBase;
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Queues an integration event to be published after a successful save.
    /// </summary>
    void QueueIntegrationEvent(IIntegrationEvent integrationEvent);

    /// <summary>Begins a database transaction</summary>
    Task BeginTransactionAsync(CancellationToken cancellationToken = default);

    /// <summary>Commits the transaction if no exception, otherwise rolls back</summary>
    Task CloseTransactionAsync(Exception? exception = null, CancellationToken cancellationToken = default);
}
```

**Key features:**
- `RepositoryFor<T>()` provides a repository for any entity type on demand
- `QueueIntegrationEvent()` queues events. They are written to the outbox during `SaveChangesAsync()` and delivered after the transaction commits (see Phase 2, [04-domain-event-dispatching.md](./04-domain-event-dispatching.md))
- `BeginTransactionAsync()` / `CloseTransactionAsync()` are used by the `TransactionBehavior` (Phase 3)

### Step 7: Generic UnitOfWork Implementation

Location: `BuildingBlocks/BuildingBlocks.Infrastructure.EfCore/EfCoreUnitOfWork.cs`

> **Early version.** This version saves first and then publishes. The current implementation dispatches domain events *before* the save, writes integration events to the outbox *during* `SaveChangesAsync()`, and sends them to the broker only after the transaction commits. It also takes `(context, eventBus, commitStrategy, domainEventDispatcher, logger)` and implements the transaction methods. See [04-domain-event-dispatching.md](./04-domain-event-dispatching.md).

```csharp
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Infrastructure.EfCore;

public class EfCoreUnitOfWork<TContext> : IUnitOfWork where TContext : DbContext
{
    private readonly TContext _context;
    private readonly IEventBus? _eventBus;
    private readonly List<IIntegrationEvent> _queuedEvents = [];

    public EfCoreUnitOfWork(TContext context, IEventBus? eventBus = null)
    {
        _context = context;
        _eventBus = eventBus;
    }

    public void QueueIntegrationEvent(IIntegrationEvent integrationEvent)
    {
        _queuedEvents.Add(integrationEvent);
    }

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var result = await _context.SaveChangesAsync(cancellationToken);

        // Publish queued integration events after successful save
        await PublishQueuedEventsAsync(cancellationToken);

        return result;
    }

    private async Task PublishQueuedEventsAsync(CancellationToken cancellationToken)
    {
        if (_eventBus is null || _queuedEvents.Count == 0)
            return;

        foreach (var @event in _queuedEvents)
        {
            await _eventBus.PublishAsync(@event, cancellationToken);
        }

        _queuedEvents.Clear();
    }

    public IRepository<T> RepositoryFor<T>() where T : class, IEntityBase
    {
        return new EfCoreRepository<TContext, T>(_context);
    }
}
```

**Key points (early version):**
- `QueueIntegrationEvent()` adds events to an internal list
- This draft publishes after the save; the current code publishes to the outbox inside the save and sends after commit
- `IEventBus` is optional (null in tests without a broker)

### Step 8: Register Services

Location: `Core/Scheduling/Scheduling.Infrastructure/ServiceCollectionExtensions.cs`

```csharp
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Infrastructure.EfCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Scheduling.Infrastructure.Persistence;

namespace Scheduling.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSchedulingInfrastructure(
        this IServiceCollection services,
        string connectionString)
    {
        services.AddDbContext<SchedulingDbContext>(options =>
            options.UseSqlServer(connectionString));

        services.AddScoped<IUnitOfWork, EfCoreUnitOfWork<SchedulingDbContext>>();
        services.TryAddSingleton<IQueryExecutor, EfCoreQueryExecutor>();

        return services;
    }
}
```

**Note:** No repository registrations needed - `EfCoreUnitOfWork.RepositoryFor<T>()` creates them. `IQueryExecutor` is registered because composed queries in the Application layer need it (Phase 3, [03-queries-and-handlers.md](../phase-3-cqrs/03-queries-and-handlers.md)).

---

## Usage Pattern

In your Application layer handlers:

### Command Handler (Create with Integration Event)

Illustrative: this sketch queues the integration event from the handler. The codebase does not do that. `CreatePatientCommandHandler` saves, and `PatientCreatedEventHandler` (a domain-event handler) queues `PatientCreatedIntegrationEvent`. See [04-domain-event-dispatching.md](./04-domain-event-dispatching.md).

```csharp
using BuildingBlocks.Application.Interfaces;
using IntegrationEvents.Scheduling;
using Scheduling.Domain.Patients;

public class CreatePatientHandler
{
    private readonly IUnitOfWork _unitOfWork;

    public CreatePatientHandler(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<Guid> Handle(CreatePatientCommand cmd, CancellationToken ct)
    {
        var patient = Patient.Create(
            cmd.FirstName,
            cmd.LastName,
            cmd.Email,
            cmd.DateOfBirth,
            cmd.PhoneNumber);

        _unitOfWork.RepositoryFor<Patient>().Add(patient);

        // Queue integration event for cross-BC communication
        _unitOfWork.QueueIntegrationEvent(new PatientCreatedIntegrationEvent(
            patient.Id,
            cmd.FirstName,
            cmd.LastName,
            cmd.Email,
            cmd.DateOfBirth));

        await _unitOfWork.SaveChangesAsync(ct);

        return patient.Id;
    }
}
```

### Query Handler (with DTO projection)

```csharp
using BuildingBlocks.Application.Interfaces;
using Scheduling.Application.Patients.Dtos;
using Scheduling.Domain.Patients;

public class GetPatientQueryHandler
{
    private readonly IUnitOfWork _unitOfWork;

    public GetPatientQueryHandler(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<PatientDto?> Handle(GetPatientQuery query, CancellationToken ct)
    {
        return await _unitOfWork.RepositoryFor<Patient>()
            .FirstOrDefaultAsDtoAsync<PatientDto>(p => p.Id == query.Id, ct);
    }
}
```

### Common Operations

**Query with filter:**
```csharp
// In the Application layer (no EF Core reference): use GetAllAsListAsync
var activePatients = await _unitOfWork.RepositoryFor<Patient>()
    .GetAllAsListAsync(p => p.Status == PatientStatus.Active, ct);

// ToListAsync on GetAll(...) needs EF Core; use it only where EF Core is referenced,
// or go through IQueryExecutor for composed queries.
```

**Update (via change tracking):**
```csharp
var patient = await _unitOfWork.RepositoryFor<Patient>()
    .FirstOrDefaultAsync(p => p.Id == id, ct);

patient.UpdateContactInfo("new@email.com", null);

await _unitOfWork.SaveChangesAsync(ct);  // Change tracker handles it
```

**Delete:**
```csharp
var patient = await _unitOfWork.RepositoryFor<Patient>()
    .FirstOrDefaultAsync(p => p.Id == id, ct);

_unitOfWork.RepositoryFor<Patient>().Remove(patient);

await _unitOfWork.SaveChangesAsync(ct);
```

---

## Why This Pattern?

| Old Pattern | New Pattern |
|-------------|-------------|
| `IPatientRepository` | `IRepository<Patient>` via `RepositoryFor<T>()` |
| `PatientRepository.cs` | Not needed |
| `IAppointmentRepository` | `IRepository<Appointment>` via `RepositoryFor<T>()` |
| Register each repository | Register only `IUnitOfWork` |
| `BuildingBlocks.Infrastructure` | `BuildingBlocks.Infrastructure.EfCore` |
| `Repository<TContext, TEntity>` | `EfCoreRepository<TContext, TEntity>` |
| `UnitOfWork<TContext>` | `EfCoreUnitOfWork<TContext>` |

**Benefits:**
- Less boilerplate - no entity-specific repositories
- Single injection - only `IUnitOfWork` needed
- Consistent API - same methods for all entities
- Efficient DTO projections - `IEntityDto` enables SQL-level projections
- Integration events - queued and published after successful save

---

## Verification Checklist

- [ ] `IEntityBase` interface exists in `BuildingBlocks.Domain`
- [ ] `IEntityDto<TEntity, TDto>` interface exists in `BuildingBlocks.Application`
- [ ] `IRepository<T>` interface exists in `BuildingBlocks.Application`
- [ ] `EfCoreRepository<TContext, TEntity>` implements `IRepository<T>`
- [ ] `IUnitOfWork` interface exists with `QueueIntegrationEvent()`
- [ ] `EfCoreUnitOfWork<TContext>` implements `IUnitOfWork`
- [ ] ServiceCollectionExtensions registers `IUnitOfWork`
- [ ] Domain entities implement `IEntityBase`
- [ ] Entity DTOs implement `IEntityDto`
- [ ] Solution builds

---

> Next: [03-database-migrations.md](./03-database-migrations.md) - Creating the database
