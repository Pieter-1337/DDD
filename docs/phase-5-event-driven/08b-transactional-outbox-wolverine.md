# Transactional Outbox: Wolverine Implementation

> This document is a step-by-step implementation guide. For the conceptual overview of the Transactional Outbox Pattern, see [08 — Transactional Outbox Pattern](./08-transactional-outbox.md).

---

## Overview

Wolverine's outbox integration relies on two key abstractions to hook into the UnitOfWork: `ICommitStrategy` and `IEventBus`. Unlike MassTransit's transparent outbox via `UseBusOutbox()`, Wolverine requires explicit coordination between the event bus and the commit strategy.

The key insight: both `WolverineDbContextEventBus<T>` and `WolverineCommitStrategy<T>` share the same scoped `IDbContextOutbox<T>` instance. Messages published via the EventBus are staged in that outbox during `SaveChangesAsync()`. The strategy flushes them after the outermost transaction has committed (`CloseTransactionAsync()` at depth 0 calls `FlushAfterCommitAsync()`).

---

## Implementation Walkthrough

### Step 1: ICommitStrategy Interface

This abstraction lets the UnitOfWork run a post-commit step through a strategy. When Wolverine is active, the strategy's `FlushAsync()` sends the outbox messages after the commit. When no strategy is registered (MassTransit), the UnitOfWork only commits.

```csharp
// BuildingBlocks.Application/Interfaces/ICommitStrategy.cs
namespace BuildingBlocks.Application.Interfaces;

public interface ICommitStrategy
{
    Task FlushAsync();
}
```

### Step 2: Wolverine Event Bus

The event bus implementation wraps `IDbContextOutbox<TDbContext>` to stage integration events for delivery. When `PublishAsync()` is called, the message is added to the outbox's pending message collection — **not sent to RabbitMQ yet**.

```csharp
// BuildingBlocks.Infrastructure.Wolverine/WolverineDbContextEventBus.cs
internal sealed class WolverineDbContextEventBus<TDbContext> : IEventBus
    where TDbContext : DbContext
{
    private readonly IDbContextOutbox<TDbContext> _outbox;

    public WolverineDbContextEventBus(IDbContextOutbox<TDbContext> outbox)
        => _outbox = outbox;

    public async Task PublishAsync<TEvent>(TEvent @event, CancellationToken ct = default)
        where TEvent : class, IIntegrationEvent
        => await _outbox.PublishAsync(@event);
}
```

This is scoped per request. All calls to `PublishAsync()` within a single handler invocation share the same outbox instance.

### Step 3: Wolverine Commit Strategy

The strategy does not commit and does not write anything. It runs after the unit of work has committed and flushes the outbox, so the messages it sends are already durable.

```csharp
// BuildingBlocks.Infrastructure.Wolverine/WolverineCommitStrategy.cs
internal sealed class WolverineCommitStrategy<TDbContext> : ICommitStrategy
    where TDbContext : DbContext
{
    private readonly IDbContextOutbox<TDbContext> _outbox;

    public WolverineCommitStrategy(IDbContextOutbox<TDbContext> outbox)
        => _outbox = outbox;

    public async Task FlushAsync()
        => await _outbox.FlushOutgoingMessagesAsync();
}
```

`FlushAsync` takes no `CancellationToken`: the post-commit flush is deliberately not cancellable. The data is already committed, so an aborted request must not stop the messages from being handed to the transport.

### Step 4: EfCoreUnitOfWork Integration

The UnitOfWork is modified to accept an optional `ICommitStrategy`. The key architectural points (`BuildingBlocks/BuildingBlocks.Infrastructure.EfCore/EfCoreUnitOfWork.cs`):

1. **`SaveChangesAsync()`** (`BuildingBlocks/BuildingBlocks.Infrastructure.EfCore/EfCoreUnitOfWork.cs`) — dispatches domain events in rounds, hands each integration event to `IEventBus` (Wolverine buffers it in the outbox), then calls `_context.SaveChangesAsync()`. Outside a transaction that save is its own commit, so the flush follows it directly.
2. **`CloseTransactionAsync()`** (same file) — at depth 0 the unit of work either rolls back (any exception, or a nested failure that was caught and carried on) or commits the transaction. Only after a successful commit does it call the strategy's `FlushAsync()`.
3. **`FlushAfterCommitAsync()`** (same file) — a flush failure is logged with `LogError`. It is not rethrown, because the command's data is already committed and commands are not idempotent. The messages stay in the outbox and are sent later. A persistent failure can leave them unsent until the node restarts (see [Atomicity Flow](#atomicity-flow)).

> **Note (updated for #35):** Earlier revisions of this step showed the strategy calling `SaveChangesAndFlushMessagesAsync()` and doing the commit, with the unit of work rolling back on any exception. The unit of work now always does the commit and rollback, and the strategy only flushes. `ValidationException` rolls back like any other exception.

**MassTransit comparison:** With MassTransit, no `ICommitStrategy` is registered. The UnitOfWork commits its transaction directly, and the MassTransit outbox is transparent via `UseBusOutbox()`, which intercepts `IPublishEndpoint.Publish()` at a lower level.

**Why flush after the outermost commit?** A nested `SaveChangesAsync()` may still be inside a transaction that rolls back. Flushing there would send messages for work that is later discarded. Flushing once, after the outermost commit, means only committed work reaches the broker.

### Step 5: Extension Method Registration

The `AddWolverineEventBus<TDbContext>()` extension method wires up all the pieces:

```csharp
// BuildingBlocks.Infrastructure.Wolverine/WolverineExtensions.cs (key registrations)
public static IHostApplicationBuilder AddWolverineEventBus<TDbContext>(
    this IHostApplicationBuilder builder,
    string dbConnectionString,
    string schemaName,
    Action<WolverineOptions>? configureWolverine = null)
    where TDbContext : DbContext
{
    // Register outbox-aware event bus and commit strategy
    builder.Services.AddScoped<IEventBus, WolverineDbContextEventBus<TDbContext>>();
    builder.Services.AddScoped<ICommitStrategy, WolverineCommitStrategy<TDbContext>>();
    builder.Services.AddScoped(typeof(IDbContextOutbox<TDbContext>), typeof(DbContextOutbox<TDbContext>));

    var autoBuildMessageStorage = ResolveAutoBuildMessageStorage(
        builder.Configuration, builder.Environment.IsDevelopment());

    builder.UseWolverine(opts =>
    {
        // ... RabbitMQ configuration ...

        // Per-BC schema for outbox tables
        opts.PersistMessagesWithSqlServer(dbConnectionString, schemaName);
        opts.Policies.UseDurableOutboxOnAllSendingEndpoints();
        opts.AutoBuildMessageStorageOnStartup = autoBuildMessageStorage; // ResolveAutoBuildMessageStorage in WolverineExtensions.cs: Wolverine:AutoBuildMessageStorageOnStartup if set, else CreateOrUpdate in Development and None elsewhere

        // EF Core transaction integration
        opts.UseEntityFrameworkCoreTransactions();

        // ... retry configuration ...
        configureWolverine?.Invoke(opts);
    });

    return builder;
}
```

All three registrations are scoped to the same request scope. This ensures that:
1. `WolverineDbContextEventBus` receives the same outbox instance as `WolverineCommitStrategy`
2. Messages published via `IEventBus.PublishAsync()` are buffered in the same outbox that the strategy flushes after commit
3. The outbox participates in the same EF Core transaction as the domain entities

### Durable senders and no durable inbox

`opts.Policies.UseDurableOutboxOnAllSendingEndpoints()` (`BuildingBlocks/BuildingBlocks.Infrastructure.Wolverine/WolverineExtensions.cs`, `AddWolverineEventBus`) makes every sending endpoint durable. Wolverine's default keeps outgoing envelopes in memory until the flush. Without this policy, a crash between commit and flush loses an event whose commit already succeeded. With it, the envelope is written inside the unit of work's transaction and removed once the broker has it.

There is deliberately no durable inbox: no durable-inbox policy is configured. Consumers are idempotent instead. For example, a redelivered `PatientCreated` is a successful no-op in Billing.

`BuildingBlocks/BuildingBlocks.Tests/WolverineOutboxDurabilityTests.cs` proves the durable write against SQL Server LocalDB (`[TestCategory("Integration")]`; inconclusive when LocalDB is missing). The broker is stubbed in that test.

### Step 6: DbContext Mapping

Each DbContext that participates in the Wolverine outbox must map the envelope storage tables in `OnModelCreating`. This allows EF Core to include Wolverine's envelope entities in its change tracking and batch operations.

```csharp
// Core/Billing/Billing.Infrastructure/Persistence/BillingDbContext.cs (simplified: the MassTransit
// AddInboxStateEntity / AddOutboxMessageEntity / AddOutboxStateEntity mappings are omitted; the
// file still has them because the MassTransit path is supported)
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.ApplyConfigurationsFromAssembly(typeof(BillingDbContext).Assembly);

    // Wolverine envelope storage — per-BC schema
    modelBuilder.MapWolverineEnvelopeStorage("wolverine_billing");
}
```

The file does not call `base.OnModelCreating`.

The schema name (e.g., `wolverine_billing`) must match the `schemaName` parameter passed to `AddWolverineEventBus<TDbContext>()` in Program.cs. No EF Core migration is needed for the envelope tables. Wolverine creates them via Weasel on startup when message storage is enabled, which is by default only in Development. See [Message Storage Outside Development](#message-storage-outside-development).

Wolverine creates three tables in the specified schema:

| Table | Purpose |
|-------|---------|
| `wolverine_billing.incoming_envelopes` | Incoming envelope storage (no durable inbox, see [above](#durable-senders-and-no-durable-inbox)) |
| `wolverine_billing.outgoing_envelopes` | Outbox for outgoing messages |
| `wolverine_billing.dead_letters` | Failed messages after all retries |

### Step 7: Program.cs Registration

Wire up the Wolverine event bus in the API host's `Program.cs`:

```csharp
// WebApplications/Billing.WebApi/Program.cs
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

// Simplified: the file selects the framework first (MessagingFrameworkSelector.Resolve) and only calls
// this for Wolverine; the MassTransit branch calls AddMassTransitEventBus<BillingDbContext>.
builder.AddWolverineEventBus<BillingDbContext>(connectionString, "wolverine_billing", opts =>
{
    opts.Discovery.IncludeAssembly(
        typeof(Billing.Infrastructure.ServiceCollectionExtensions).Assembly);
});
```

The `AddWolverineEventBus<TDbContext>()` call:
- Registers `IEventBus` as `WolverineDbContextEventBus<TDbContext>`
- Registers `ICommitStrategy` as `WolverineCommitStrategy<TDbContext>`
- Configures Wolverine with the transport chosen by `MessageBroker` (RabbitMQ or Azure Service Bus), SQL Server persistence, and EF Core transactions
- Sets up per-BC schema for envelope tables
- Resolves `Wolverine:AutoBuildMessageStorageOnStartup` (see below)

---

## Message Storage Outside Development

`AddWolverineEventBus` sets `opts.AutoBuildMessageStorageOnStartup` from the `Wolverine:AutoBuildMessageStorageOnStartup` key (`BuildingBlocks/BuildingBlocks.Infrastructure.Wolverine/WolverineExtensions.cs`):

| Config value | Effective mode |
|--------------|----------------|
| Unset or whitespace | `CreateOrUpdate` in Development, `None` everywhere else |
| `None`, `CreateOnly`, `CreateOrUpdate`, `All` (case-insensitive) | That mode |
| Anything else | `InvalidOperationException` during host build. The app does not start |

Only the names are accepted (`None`, `CreateOnly`, `CreateOrUpdate`, `All`, case-insensitive). Numeric strings are rejected, and so is anything else, with `InvalidOperationException` during host build.

Outside Development the default is `None`, so the envelope tables must exist before the app starts. Each bounded context needs three tables in its schema: `incoming_envelopes`, `outgoing_envelopes`, and `dead_letters`. There are two ways to get them there.

### (a) Let the app create them on startup

The simplest option. Any value other than `None` needs DDL rights on the database for the app's login. `CreateOrUpdate` creates missing tables and alters existing ones on every start.

```json
{
  "Wolverine": {
    "AutoBuildMessageStorageOnStartup": "CreateOrUpdate"
  }
}
```

The same setting as an environment variable: `Wolverine__AutoBuildMessageStorageOnStartup=CreateOrUpdate`.

### (b) Provision at deploy time with Wolverine's command line

This keeps DDL out of the runtime login. A deploy step runs setup with a higher-privilege login, and the app stays on `None`.

**This is supported.** `WebApplications/Billing.WebApi/Program.cs` and `WebApplications/Scheduling.WebApi/Program.cs` finish with `return await app.RunJasperFxCommands(args);` (namespace `JasperFx`) instead of `app.Run();`. With no arguments the host starts as before (`run` is the default command). With arguments, JasperFx runs the named command and exits. `Identity.WebApi` does not use Wolverine and is unchanged.

```bash
dotnet run --project WebApplications/Billing.WebApi -- resources setup
dotnet run --project WebApplications/Scheduling.WebApi -- resources setup
```

Other useful commands are `resources list`, `resources check`, and `help`.

The command builds the full host, so it needs the target's configuration: the connection string for the target database (`ConnectionStrings__DefaultConnection`, using the higher-privilege login that has DDL rights), the `ConnectionStrings__messaging` broker connection string, `MessagingFramework=Wolverine`, and the matching `ASPNETCORE_ENVIRONMENT`. Set these as environment variables (or the target's appsettings) before running. `resources setup` also creates broker resources, so the broker must be reachable. Without it the command logs connection retries to RabbitMQ and does not finish.

---

## Atomicity Flow

```
1. TransactionBehavior calls BeginTransactionAsync()          (depth 1, DB transaction starts)
2. Handler runs → modifies entities → queues integration events
3. UnitOfWork.SaveChangesAsync():
   a. DispatchDomainEventsAsync() — IDomainEventDispatcher rounds
   b. PublishIntegrationEventsToOutboxAsync():
      → WolverineDbContextEventBus → IDbContextOutbox.PublishAsync() — buffered
   c. _context.SaveChangesAsync() — domain entities and outbox envelopes
4. TransactionBehavior calls CloseTransactionAsync() at depth 0:
   a. Commit path (no exception, not rollback-only):
      i.   _transaction.CommitAsync()
      ii.  Commit succeeded → WolverineCommitStrategy.FlushAsync()
           → IDbContextOutbox.FlushOutgoingMessagesAsync() — sends the persisted envelopes
      iii. Flush fails → logged; the envelopes stay in the outbox and are sent later
   b. Rollback path (any exception, including ValidationException):
      → queued integration events and the change tracker are cleared
      → RollbackAsync(); the envelopes written in step 3c roll back with the domain changes
      → no flush; the original exception is rethrown by TransactionBehavior
      → a failing rollback is logged as a warning and the original exception is kept
   c. Nested failure the caller caught (rollback-only), outer close has no exception:
      → same as (b), then InvalidOperationException
   d. CommitAsync() itself fails:
      → same as (b) (rollback and discard), the exception propagates; no flush
```

If the process crashes before step 4a commits, the domain changes and the envelopes roll back together. If it crashes after the commit but before the flush, the envelopes are already durable and are sent after restart. A flush that keeps failing on a running node has the same outcome: the envelopes stay in the outbox and may stay unsent until the node restarts.

**Key difference from MassTransit:** With MassTransit, the bus outbox writes its row in the same transaction, and delivery happens separately after commit (see [08a](./08a-transactional-outbox-masstransit.md)). With Wolverine, the unit of work commits first, and then the strategy flushes the envelopes that the commit made durable.

**Why flush only at the outermost commit?** A nested `SaveChangesAsync()` may still be part of a transaction that rolls back. Flushing there would send messages for discarded work. Nested calls share one transaction, so the flush happens once, after the last commit.

---

## Verification Checklist

After implementing the Wolverine outbox:

### Database Schema
- [ ] Wolverine envelope tables exist in SQL Server (per bounded context schema)
  - `wolverine_billing.incoming_envelopes`
  - `wolverine_billing.outgoing_envelopes`
  - `wolverine_billing.dead_letters`
- [ ] Tables are created on startup (Development, or `Wolverine:AutoBuildMessageStorageOnStartup` set to a non-`None` value) or provisioned at deploy time
- [ ] No EF Core migration is needed for the envelope tables

### DbContext Mapping
- [ ] `MapWolverineEnvelopeStorage("wolverine_<bc_name>")` is in each participating DbContext's `OnModelCreating`
- [ ] Schema name matches the `schemaName` in `AddWolverineEventBus<TDbContext>()`

### DI Registration
- [ ] `IEventBus` resolves to `WolverineDbContextEventBus<TDbContext>`
- [ ] `ICommitStrategy` resolves to `WolverineCommitStrategy<TDbContext>`
- [ ] Both share the same scoped `IDbContextOutbox<TDbContext>` instance

### Functional Testing
- [ ] Trigger a command that publishes an integration event
- [ ] Verify the event is delivered to RabbitMQ (check RabbitMQ management UI)
- [ ] Verify the consuming bounded context processes the event
- [ ] Check `wolverine_<bc_name>.outgoing_envelopes` (should be empty after delivery)

### Crash Resilience Testing
- [ ] Trigger a command, STOP the API after the commit but before the outbox flush
- [ ] Verify `wolverine_<bc_name>.outgoing_envelopes` has pending message
- [ ] Restart API
- [ ] Wolverine picks up pending message and delivers it

---

> **Previous:** [08a — MassTransit Outbox Implementation](./08a-transactional-outbox-masstransit.md)

> **Back to concepts:** [08 — Transactional Outbox Pattern](./08-transactional-outbox.md)
