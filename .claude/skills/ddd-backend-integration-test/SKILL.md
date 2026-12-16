---
name: 'ddd-backend-integration-test'
description: >
  Add handler integration tests for a bounded context in Core/<Context>/<Context>.Tests.
  Tests derive from <Context>DbTestBase (which derives TestBase<TContext>): a real
  SQLite in-memory database, a real Wolverine host in mediator-only mode running the
  full pipeline (transaction, logging, performance, validation), and a fresh database
  per test (no outer transaction, so commands commit or roll back for real). Dispatch
  with InvokeAsync(command) / InvokeAsync(query); seed and assert via
  Uow.RepositoryFor<T>(). MSTest, Shouldly, NBuilder.
paths: Core/**, BuildingBlocks/**
---

# DDD Backend Integration Test

Exercises a command or query end to end through the Wolverine pipeline (transaction, logging, performance, validation, handler) against a **real SQLite in-memory** database. Each test gets its own database, created in `TestInitialize` and disposed in `TestCleanup`. There is deliberately no outer test transaction: each dispatched command runs in its own scope, and its `TransactionMiddleware` opens its own transaction and really commits or rolls back. Failure paths (rollback on exception) are therefore exercised. The host is mediator-only with a recording `IEventBus` and no `ICommitStrategy`, so a real outbox flush is not exercised here: see `WolverineOutboxDurabilityTests` (SQL Server section below).

Source: `BuildingBlocks/BuildingBlocks.Tests/TestBase.cs`.

`TestBase<TContext>` provides:
- `InvokeAsync(command)` / `InvokeAsync(query)`: dispatches through the real pipeline in a scope of its own. After a command, the test's `DbContext` change tracker is cleared, so assertions read committed state.
- `Uow`: the test's scoped `IUnitOfWork`, for seeding and asserting.
- `DbContext`: the test's scoped `TContext`, for raw access.
- `GetMessageBus()`: the scoped `IMessageBus`, if you need it directly.
- `PublishedIntegrationEvents`: integration events handed to the recording `IEventBus` during the test, committed or not. Not real outbox storage; no broker is involved.
- `StartStopwatch()` / `StopStopwatch()` / `ElapsedSeconds()`: perf assertions (inherited from `ValidatorTestBase`).
- NBuilder auto-naming disabled for `Entity.Id`.

> SQLite in-memory keeps the connection open for the test's lifetime and calls `EnsureCreated()` (not `Migrate()`), so the model is materialized from the configurations. Migrations and `HasData` seeds are NOT applied here. Seed anything a test needs via `Uow`.
>
> The Wolverine host is built once per test class, with every handler generated up front. Tests of one class must not run in parallel.

## Conventions
- Test project: `Core/<Context>/<Context>.Tests` (Scheduling's is `Scheduling.Domain.Tests`, assembly `Scheduling.Tests`). One class per command/query, named `<Operation><Aggregate>CommandHandlerTests` / `...QueryHandlerTests`.
- MSTest (`[TestClass]`, `[TestMethod]`); Shouldly assertions.
- Derive from `<Context>DbTestBase` (below). Never new up a DbContext directly.
- Validation failures surface as a thrown `FluentValidation.ValidationException`. Assert with `Should.ThrowAsync<ValidationException>(() => InvokeAsync(command))`.
- Seed with `Uow.RepositoryFor<T>().Add(Entity.Create(...)); await Uow.SaveChangesAsync();` inside the test (or a private helper). Use the per-aggregate `Builder` for entities.
- A command that dispatches another transactional command is rejected with `InvalidOperationException`. Test multi-step flows through an `OrchestrationCommand` instead.
- Run with `dotnet test DDD.sln`.

## Step 1 — Per-context DB test base (one-time per context)

If it doesn't exist, create `Core/<Context>/<Context>.Tests/<Context>DbTestBase.cs`:

```csharp
using System.Reflection;
using BuildingBlocks.Tests;
using Microsoft.Extensions.DependencyInjection;
using <Context>.Application;
using <Context>.Infrastructure.Persistence;

namespace <Context>.Tests;

public class <Context>DbTestBase : TestBase<<Context>DbContext>
{
    protected override void RegisterBoundedContextServices(IServiceCollection services)
    {
        services.Add<Context>Application(); // validators + domain-event handlers
    }

    protected override Assembly[] HandlerAssemblies =>
    [
        typeof(<Context>.Application.ServiceCollectionExtensions).Assembly
        // If the context has integration-event consumers (Infrastructure/Consumers), also add:
        // , typeof(<Context>.Infrastructure.ServiceCollectionExtensions).Assembly
        // as BillingDbTestBase does; otherwise Wolverine will not discover them.
    ];
}
```

`TestBase<TContext>` already registers `AddDbContext<TContext>(UseSqlite(...))`, `AddScoped<IUnitOfWork, EfCoreUnitOfWork<TContext>>()`, and the Wolverine host with the shared pipeline, so the context only adds its application services and handler assemblies. Scheduling's live equivalent is `SchedulingDbTestBase`; Billing's is `BillingDbTestBase`.

## Step 2 — Handler test

`ApplicationTests/HandlerTests/Create<Aggregate>CommandHandlerTests.cs`:

```csharp
using FluentValidation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;
using <Context>.Application.<Aggregates>.Commands;
using <Context>.Domain.<Aggregates>;

namespace <Context>.Tests.ApplicationTests.HandlerTests;

[TestClass]
public class Create<Aggregate>CommandHandlerTests : <Context>DbTestBase
{
    [TestMethod]
    public async Task Handle_CreatesEntity_ForValidRequest()
    {
        // Arrange — give the caller an allowed role so the command validator passes
        SetupUserRoles(Auth.AppRoles.Admin);
        var command = new Create<Aggregate>Command(new Create<Aggregate>Request
        {
            Name = "Acme",
            Status = "Active",
        });

        // Act
        StartStopwatch();
        var response = await InvokeAsync(command);
        StopStopwatch();

        // Assert response
        response.ShouldNotBeNull();
        response.Success.ShouldBeTrue();
        response.<Aggregate>Id.ShouldNotBe(Guid.Empty);

        // Assert persisted
        var entity = await Uow.RepositoryFor<<Aggregate>>().GetByIdAsync(response.<Aggregate>Id);
        entity.ShouldNotBeNull();
        entity!.Name.ShouldBe("Acme");

        ElapsedSeconds().ShouldBeLessThan(1M);
    }

    [TestMethod]
    public async Task Handle_Throws_WhenValidationFails()
    {
        SetupUserRoles(Auth.AppRoles.Admin);
        var command = new Create<Aggregate>Command(new Create<Aggregate>Request { Name = "", Status = "Active" });

        await Should.ThrowAsync<ValidationException>(() => InvokeAsync(command));
    }
}
```

> `SetupUserRoles(...)` comes from `ValidatorTestBase` and configures the mocked `ICurrentUser`. The default test user has every role. Commands whose validator inherits `UserValidator<T>` throw `ValidationException` (`ERR_FORBIDDEN`, HTTP 403 in production) unless the caller is given an allowed role.

## Step 3 — Seeding existing rows

For state-change and query handlers, seed first:

```csharp
private async Task<Guid> Seed<Aggregate>Async()
{
    var entity = <Aggregate>.Create("Seeded");
    Uow.RepositoryFor<<Aggregate>>().Add(entity);
    await Uow.SaveChangesAsync();
    return entity.Id;
}

[TestMethod]
public async Task Suspend_SetsStatus()
{
    SetupUserRoles(Auth.AppRoles.Doctor);
    var id = await Seed<Aggregate>Async();

    await InvokeAsync(new Suspend<Aggregate>Command { Id = id });

    var entity = await Uow.RepositoryFor<<Aggregate>>().GetByIdAsync(id);
    entity!.Status.ShouldBe(<Aggregate>Status.Suspended);
}
```

Each test has its own in-memory database, which `TestCleanup` disposes. There is no cross-test bleed and no manual purge.

## Step 4 — Query handlers

Seed rows, send the query, assert the projected DTO(s):

```csharp
var id = await Seed<Aggregate>Async();
var dto = await InvokeAsync(new Get<Aggregate>Query { Id = id });
dto.ShouldNotBeNull();
dto!.Id.ShouldBe(id);
```

Query validators that check existence run in the pipeline, so a missing id throws `ValidationException`. Assert it the same way as Step 2.

## Gotchas

- Read results through `Uow` or `DbContext` after `InvokeAsync`, not from an object you held before the command. The handler used its own `DbContext`, and the test's one is cleared after each command.
- A query dispatched from inside a transactional command is rejected with `InvalidOperationException` (`QueryInsideTransactionGuard`, ADR-0004 decision 1). The open transaction is marked rollback-only, so the command rolls back even if the handler catches the exception. Test that path with `Should.ThrowAsync<InvalidOperationException>`, not by expecting the query's result.
- Retries do not apply to commands or queries, so a failing command fails the test once.

## Step 5 — Run

```
dotnet test Core\<Context>\<Context>.Tests
```

## When you need real migrations / provider-specific SQL

These tests use SQLite + `EnsureCreated()`, so they don't cover migrations, `HasData` seeds, or SQL-Server-specific behavior. Those are out of scope here. Verify them by running the WebApi against LocalDB (see `ddd-ef-migration` / `ddd-ef-seed`).

## SQL Server LocalDB tests (`[TestCategory("Integration")]`)

The exception to the SQLite rule is `BuildingBlocks/BuildingBlocks.Tests/Pipeline/WolverineOutboxDurabilityTests.cs`. It proves outbox durability with the production wiring (`AddWolverineMessaging`) on SQL Server, which SQLite cannot do. Copy this pattern when a test needs a real SQL Server provider:

- Mark the class `[TestClass]` and `[TestCategory("Integration")]`.
- `[ClassInitialize]` creates a uniquely named database on `(localdb)\MSSQLLocalDB` through `master`. If that fails with `SqlException`, `PlatformNotSupportedException` or `InvalidOperationException`, store the reason and return.
- `[TestInitialize]` calls `Assert.Inconclusive(reason)` when LocalDB is missing, so the test reports Inconclusive rather than Failed.
- `[ClassCleanup]` stops the host, clears pools with `SqlConnection.ClearAllPools()`, and runs `ALTER DATABASE ... SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE`.
- The DbContext maps Wolverine's storage with `MapWolverineEnvelopeStorage(schema)`, as in `ddd-integration-event`.

To skip these tests locally, filter them out: `dotnet test DDD.sln --filter "TestCategory!=Integration"`.
