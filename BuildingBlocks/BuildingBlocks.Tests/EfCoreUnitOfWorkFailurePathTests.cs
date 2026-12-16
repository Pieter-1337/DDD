using System.Data;
using System.Data.Common;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain.Events;
using BuildingBlocks.Infrastructure.EfCore;
using BuildingBlocks.Application.DomainEvents;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Shouldly;

namespace BuildingBlocks.Tests;

/// <summary>
/// Failure-path regression tests for EfCoreUnitOfWork (GitHub issue #35, items A-H).
/// Real SQLite in-memory database; faults are injected through an EF transaction interceptor.
/// </summary>
[TestClass]
public class EfCoreUnitOfWorkFailurePathTests
{
    private SqliteConnection _connection = null!;
    private FaultInterceptor _faults = null!;
    private SaveFaultInterceptor _saveFaults = null!;
    private TestDbContext _context = null!;

    [TestInitialize]
    public void TestInitialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _faults = new FaultInterceptor();
        _saveFaults = new SaveFaultInterceptor();
        FailingDisposeTransaction.Enabled = false;

        _context = NewContext(_faults, _saveFaults);
        _context.Database.EnsureCreated();
    }

    [TestCleanup]
    public void TestCleanup()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private TestDbContext NewContext(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<TestDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(interceptors)
            .ReplaceService<IRelationalTransactionFactory, FailingDisposeTransactionFactory>()
            .Options);

    private async Task<bool> ExistsInDatabaseAsync(string name)
    {
        await using var verify = NewContext();
        return await verify.TestEntities.AnyAsync(e => e.Name == name);
    }

    private async Task AddAndSaveAsync(EfCoreUnitOfWork<TestDbContext> uow, string name)
    {
        uow.RepositoryFor<TestEntity>().Add(new TestEntity { Name = name });
        await uow.SaveChangesAsync();
    }

    private static Mock<IEventBus> NewEventBus()
    {
        var bus = new Mock<IEventBus>();
        bus.Setup(b => b.PublishAsync(It.IsAny<TestIntegrationEvent>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return bus;
    }

    private static TestIntegrationEvent NewEvent() => new(Guid.NewGuid(), DateTime.UtcNow);

    // A: rollback that throws

    [TestMethod]
    public async Task Rollback_ThatThrows_Should_StillClearQueuedEvents_AndNotThrow()
    {
        var bus = NewEventBus();
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, eventBus: bus.Object);
        await uow.BeginTransactionAsync();
        uow.QueueIntegrationEvent(NewEvent());
        _faults.FailRollback = true;

        await uow.CloseTransactionAsync(new InvalidOperationException("original")); // must not throw / mask

        await uow.SaveChangesAsync();
        bus.Verify(b => b.PublishAsync(It.IsAny<TestIntegrationEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Rollback_ThatThrows_Should_NotMaskOriginalException_WhenCalledInMiddlewareOrder()
    {
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context);
        _faults.FailRollback = true;
        var original = new InvalidOperationException("original");

        var thrown = await Should.ThrowAsync<InvalidOperationException>(async () =>
            await RunInMiddlewareOrderAsync(uow, () => throw original));

        thrown.ShouldBeSameAs(original);
    }

    [TestMethod]
    public async Task Rollback_Should_BeSkipped_WhenConnectionAlreadyClosed()
    {
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context);
        await uow.BeginTransactionAsync();
        await AddAndSaveAsync(uow, "gone");
        var dbTransaction = _context.Database.CurrentTransaction!.GetDbTransaction();
        await _context.Database.CurrentTransaction!.DisposeAsync(); // server already rolled back / connection lost
        dbTransaction.Connection.ShouldBeNull();

        await uow.CloseTransactionAsync(new Exception("deadlock"));

        _faults.RollbackCalls.ShouldBe(0);
    }

    // B: tracker reset

    [TestMethod]
    public async Task Rollback_Should_ClearChangeTracker_AndDiscardData()
    {
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context);
        await uow.BeginTransactionAsync();
        await AddAndSaveAsync(uow, "rolled-back");
        _context.TestEntities.Add(new TestEntity { Name = "unsaved" });

        await uow.CloseTransactionAsync(new Exception("boom"));

        _context.ChangeTracker.Entries().ShouldBeEmpty();
        await uow.SaveChangesAsync();
        (await ExistsInDatabaseAsync("rolled-back")).ShouldBeFalse();
        (await ExistsInDatabaseAsync("unsaved")).ShouldBeFalse();
    }

    // C: failed Begin

    [TestMethod]
    public async Task FailedBegin_Should_ResetDepth_SoLaterCommandsStillGetATransaction()
    {
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context);
        _faults.FailBegin = true;
        await Should.ThrowAsync<TimeoutException>(async () => await uow.BeginTransactionAsync());
        _faults.FailBegin = false;

        // If depth were stuck at 1 this Begin would be treated as nested and no transaction would exist,
        // so the rollback below would not undo the (auto-committed) save.
        await uow.BeginTransactionAsync();
        await AddAndSaveAsync(uow, "needs-rollback");
        await uow.CloseTransactionAsync(new Exception("boom"));

        (await ExistsInDatabaseAsync("needs-rollback")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task Close_Should_BeNoOp_WhenNoTransactionWasStarted()
    {
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context);

        await uow.CloseTransactionAsync();
        await uow.CloseTransactionAsync(new Exception("x"));

        await uow.BeginTransactionAsync(); // depth is sane (0 -> 1)
        await AddAndSaveAsync(uow, "ok");
        await uow.CloseTransactionAsync();
        (await ExistsInDatabaseAsync("ok")).ShouldBeTrue();
    }

    // E: caught nested failure

    [TestMethod]
    public async Task CaughtNestedFailure_Should_MakeOuterClose_RollbackAndThrow()
    {
        var bus = NewEventBus();
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, eventBus: bus.Object);
        await uow.BeginTransactionAsync();   // outer command
        await AddAndSaveAsync(uow, "outer");
        await uow.BeginTransactionAsync();   // child command
        await AddAndSaveAsync(uow, "child");
        await uow.CloseTransactionAsync(new InvalidOperationException("child failed")); // caught by outer handler

        await Should.ThrowAsync<InvalidOperationException>(async () => await uow.CloseTransactionAsync());

        (await ExistsInDatabaseAsync("outer")).ShouldBeFalse();
        (await ExistsInDatabaseAsync("child")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task RollbackOnlyFlag_Should_NotLeak_IntoTheNextTransaction()
    {
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context);
        await uow.BeginTransactionAsync();
        await uow.BeginTransactionAsync();
        await uow.CloseTransactionAsync(new Exception("child"));
        await Should.ThrowAsync<InvalidOperationException>(async () => await uow.CloseTransactionAsync());

        await uow.BeginTransactionAsync();
        await AddAndSaveAsync(uow, "next");
        await uow.CloseTransactionAsync();

        (await ExistsInDatabaseAsync("next")).ShouldBeTrue();
    }

    // F: commit and flush are separate

    [TestMethod]
    public async Task FlushFailure_AfterCommit_Should_NotSurface_AndDataStaysCommitted()
    {
        var strategy = new Mock<ICommitStrategy>();
        strategy.Setup(s => s.FlushAsync()).ThrowsAsync(new IOException("broker down"));
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, commitStrategy: strategy.Object);
        await uow.BeginTransactionAsync();
        await AddAndSaveAsync(uow, "committed");

        await uow.CloseTransactionAsync(); // must not throw

        strategy.Verify(s => s.FlushAsync(), Times.Once);
        (await ExistsInDatabaseAsync("committed")).ShouldBeTrue();
    }

    [TestMethod]
    public async Task CommitFailure_Should_RollBack_DiscardEvents_AndThrow_WithoutFlushing()
    {
        var strategy = new Mock<ICommitStrategy>();
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, commitStrategy: strategy.Object);
        await uow.BeginTransactionAsync();
        await AddAndSaveAsync(uow, "lost");
        _faults.FailCommit = true;

        await Should.ThrowAsync<IOException>(async () => await uow.CloseTransactionAsync());

        strategy.Verify(s => s.FlushAsync(), Times.Never);
        _context.ChangeTracker.Entries().ShouldBeEmpty();
        (await ExistsInDatabaseAsync("lost")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task SaveChanges_WithoutTransaction_Should_FlushPublishedEvents()
    {
        var bus = NewEventBus();
        var strategy = new Mock<ICommitStrategy>();
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, eventBus: bus.Object, commitStrategy: strategy.Object);
        uow.QueueIntegrationEvent(NewEvent());

        await AddAndSaveAsync(uow, "no-tx");

        strategy.Verify(s => s.FlushAsync(), Times.Once);
    }

    [TestMethod]
    public async Task SaveChanges_WithoutTransaction_Should_NotFlush_WhenNothingWasPublished()
    {
        var strategy = new Mock<ICommitStrategy>();
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, eventBus: NewEventBus().Object, commitStrategy: strategy.Object);

        await AddAndSaveAsync(uow, "no-events");

        strategy.Verify(s => s.FlushAsync(), Times.Never);
    }

    [TestMethod]
    public async Task SaveChanges_WithoutTransaction_Should_NotFail_WhenFlushFails()
    {
        var strategy = new Mock<ICommitStrategy>();
        strategy.Setup(s => s.FlushAsync()).ThrowsAsync(new IOException());
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, eventBus: NewEventBus().Object, commitStrategy: strategy.Object);
        uow.QueueIntegrationEvent(NewEvent());

        await AddAndSaveAsync(uow, "saved");

        (await ExistsInDatabaseAsync("saved")).ShouldBeTrue();
    }

    [TestMethod]
    public async Task SaveChanges_InsideTransaction_Should_FlushOnlyAfterCommit()
    {
        var strategy = new Mock<ICommitStrategy>();
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, eventBus: NewEventBus().Object, commitStrategy: strategy.Object);
        await uow.BeginTransactionAsync();
        uow.QueueIntegrationEvent(NewEvent());

        await AddAndSaveAsync(uow, "in-tx");
        strategy.Verify(s => s.FlushAsync(), Times.Never);

        await uow.CloseTransactionAsync();
        strategy.Verify(s => s.FlushAsync(), Times.Once);
    }

    // G: cascading domain events, events survive failures

    [TestMethod]
    public async Task CascadingDomainEvents_Should_BeDispatched()
    {
        var dispatcher = new Mock<IDomainEventDispatcher>();
        var entity = new EventfulEntity();
        var second = new TestDomainEvent("second");
        entity.Raise(new TestDomainEvent("first"));
        var published = new List<string>();
        dispatcher.Setup(m => m.DispatchAsync(It.IsAny<IDomainEvent>(), It.IsAny<CancellationToken>()))
            .Callback<IDomainEvent, CancellationToken>((e, _) =>
            {
                var name = ((TestDomainEvent)e).Name;
                published.Add(name);
                if (name == "first") entity.Raise(second);
            })
            .Returns(Task.CompletedTask);
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, domainEventDispatcher: dispatcher.Object);
        uow.RepositoryFor<EventfulEntity>().Add(entity);

        await uow.SaveChangesAsync();

        published.ShouldBe(["first", "second"]);
        entity.DomainEvents.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task DomainEvent_Should_StayOnEntity_WhenHandlerThrows_AndBeRedispatchedOnRetry()
    {
        var dispatcher = new Mock<IDomainEventDispatcher>();
        var entity = new EventfulEntity();
        entity.Raise(new TestDomainEvent("a"));
        entity.Raise(new TestDomainEvent("b"));
        var fail = true;
        var published = new List<string>();
        dispatcher.Setup(m => m.DispatchAsync(It.IsAny<IDomainEvent>(), It.IsAny<CancellationToken>()))
            .Returns<IDomainEvent, CancellationToken>((e, _) =>
            {
                var name = ((TestDomainEvent)e).Name;
                if (name == "b" && fail) throw new InvalidOperationException("handler failed");
                published.Add(name);
                return Task.CompletedTask;
            });
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, domainEventDispatcher: dispatcher.Object);
        uow.RepositoryFor<EventfulEntity>().Add(entity);

        await Should.ThrowAsync<InvalidOperationException>(async () => await uow.SaveChangesAsync());
        entity.DomainEvents.Select(e => ((TestDomainEvent)e).Name).ShouldBe(["b"]);

        fail = false;
        await uow.SaveChangesAsync();

        published.ShouldBe(["a", "b"]);
        entity.DomainEvents.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task IntegrationEvents_Should_SurviveAPublishFailure_ForARetry()
    {
        var published = new List<Guid>();
        var failOn = Guid.NewGuid();
        var failing = true;
        var bus = new Mock<IEventBus>();
        bus.Setup(b => b.PublishAsync(It.IsAny<TestIntegrationEvent>(), It.IsAny<CancellationToken>()))
            .Returns<TestIntegrationEvent, CancellationToken>((e, _) =>
            {
                if (e.EventId == failOn && failing) throw new IOException("publish failed");
                published.Add(e.EventId);
                return Task.CompletedTask;
            });
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, eventBus: bus.Object);
        var first = NewEvent();
        var third = NewEvent();
        uow.QueueIntegrationEvent(first);
        uow.QueueIntegrationEvent(new TestIntegrationEvent(failOn, DateTime.UtcNow));
        uow.QueueIntegrationEvent(third);

        await Should.ThrowAsync<IOException>(async () => await uow.SaveChangesAsync());
        failing = false;
        await uow.SaveChangesAsync();

        published.ShouldBe([first.EventId, failOn, third.EventId]);
    }

    [TestMethod]
    public async Task FlushPending_Should_SurviveAFailedSave_AndFlushOnSuccessfulRetry()
    {
        var strategy = new Mock<ICommitStrategy>();
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, eventBus: NewEventBus().Object, commitStrategy: strategy.Object);
        uow.QueueIntegrationEvent(NewEvent());
        uow.RepositoryFor<TestEntity>().Add(new TestEntity { Name = "retry" });
        _saveFaults.FailOnce = true;

        await Should.ThrowAsync<IOException>(async () => await uow.SaveChangesAsync());
        strategy.Verify(s => s.FlushAsync(), Times.Never);

        await uow.SaveChangesAsync(); // no events left to publish, but envelopes are still pending

        strategy.Verify(s => s.FlushAsync(), Times.Once);
        (await ExistsInDatabaseAsync("retry")).ShouldBeTrue();
    }

    [TestMethod]
    public async Task FlushPending_Should_BeDiscarded_OnRollback()
    {
        var strategy = new Mock<ICommitStrategy>();
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, eventBus: NewEventBus().Object, commitStrategy: strategy.Object);
        await uow.BeginTransactionAsync();
        uow.QueueIntegrationEvent(NewEvent());
        await AddAndSaveAsync(uow, "rolled-back");
        await uow.CloseTransactionAsync(new Exception("boom"));

        await AddAndSaveAsync(uow, "later");

        strategy.Verify(s => s.FlushAsync(), Times.Never);
    }

    [TestMethod]
    public async Task DisposeFailure_AfterCommit_Should_NotSurface_AndStillFlush()
    {
        var strategy = new Mock<ICommitStrategy>();
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, commitStrategy: strategy.Object);
        FailingDisposeTransaction.Enabled = true;
        await uow.BeginTransactionAsync();
        await AddAndSaveAsync(uow, "committed");

        await uow.CloseTransactionAsync(); // must not throw

        strategy.Verify(s => s.FlushAsync(), Times.Once);
        (await ExistsInDatabaseAsync("committed")).ShouldBeTrue();
    }

    [TestMethod]
    public async Task DisposeFailure_Should_NotMaskOriginalException_WhenCalledInMiddlewareOrder()
    {
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context);
        FailingDisposeTransaction.Enabled = true;
        var original = new InvalidOperationException("original");

        var thrown = await Should.ThrowAsync<InvalidOperationException>(async () =>
            await RunInMiddlewareOrderAsync(uow, () => throw original));

        thrown.ShouldBeSameAs(original);
    }

    [TestMethod]
    public async Task DomainEventChain_OfExactlyMaxRounds_Should_Succeed()
    {
        var (dispatcher, entity) = ChainedEvents(totalRounds: 100);
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, domainEventDispatcher: dispatcher.Object);
        uow.RepositoryFor<EventfulEntity>().Add(entity);

        await uow.SaveChangesAsync();

        entity.DomainEvents.ShouldBeEmpty();
        dispatcher.Invocations.Count(i => i.Method.Name == nameof(IDomainEventDispatcher.DispatchAsync)).ShouldBe(100);
    }

    [TestMethod]
    public async Task EndlessDomainEventChain_Should_Throw_AndStop()
    {
        var (dispatcher, entity) = ChainedEvents(totalRounds: int.MaxValue);
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, domainEventDispatcher: dispatcher.Object);
        uow.RepositoryFor<EventfulEntity>().Add(entity);

        await Should.ThrowAsync<InvalidOperationException>(async () => await uow.SaveChangesAsync());

        dispatcher.Invocations.Count(i => i.Method.Name == nameof(IDomainEventDispatcher.DispatchAsync)).ShouldBe(100);
    }

    private static (Mock<IDomainEventDispatcher> Dispatcher, EventfulEntity Entity) ChainedEvents(int totalRounds)
    {
        var entity = new EventfulEntity();
        entity.Raise(new TestDomainEvent("1"));
        var dispatcher = new Mock<IDomainEventDispatcher>();
        dispatcher.Setup(m => m.DispatchAsync(It.IsAny<IDomainEvent>(), It.IsAny<CancellationToken>()))
            .Callback<IDomainEvent, CancellationToken>((e, _) =>
            {
                var n = int.Parse(((TestDomainEvent)e).Name);
                if (n < totalRounds) entity.Raise(new TestDomainEvent((n + 1).ToString()));
            })
            .Returns(Task.CompletedTask);
        return (dispatcher, entity);
    }

    // H: cancellation

    [TestMethod]
    public async Task Commit_And_Rollback_Should_IgnoreCancelledRequestToken()
    {
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await uow.BeginTransactionAsync();
        await AddAndSaveAsync(uow, "kept");
        await uow.CloseTransactionAsync(cancellationToken: cts.Token);

        await uow.BeginTransactionAsync();
        await AddAndSaveAsync(uow, "dropped");
        await uow.CloseTransactionAsync(new Exception("x"), cts.Token);

        (await ExistsInDatabaseAsync("kept")).ShouldBeTrue();
        (await ExistsInDatabaseAsync("dropped")).ShouldBeFalse();
    }

    // D: ValidationException after a save, with the middleware calls made in the order Wolverine generates them.
    // Unit-of-work level only (the *_WhenCalledInMiddlewareOrder tests use a hand-written replica, not the
    // generated code). The real pipeline is covered by WolverinePipelineTests:
    // Command_Should_RollBack_WhenTheHandlerThrowsValidationExceptionAfterSaving and
    // Command_Should_RollBack_AndRethrowTheOriginalException_WhenTheHandlerThrowsAfterSaving.

    [TestMethod]
    public async Task ValidationException_AfterSave_Should_RollBack_WhenCalledInMiddlewareOrder()
    {
        var bus = NewEventBus();
        var uow = new EfCoreUnitOfWork<TestDbContext>(_context, eventBus: bus.Object);

        await Should.ThrowAsync<FluentValidation.ValidationException>(async () =>
            await RunInMiddlewareOrderAsync(uow, async () =>
            {
                uow.QueueIntegrationEvent(NewEvent());
                await AddAndSaveAsync(uow, "partial");
                throw new FluentValidation.ValidationException("invalid");
            }));

        (await ExistsInDatabaseAsync("partial")).ShouldBeFalse();
    }

    private record RollbackProbeCommand : BuildingBlocks.Application.Cqrs.Command<int>;

    // A replica of the code Wolverine generates around a command handler (not the generated code itself): Before, try { handler; After } finally { Finally }.
    private static async Task RunInMiddlewareOrderAsync(IUnitOfWork uow, Func<Task> handler)
    {
        var middleware = new BuildingBlocks.Infrastructure.Wolverine.Middleware.TransactionMiddleware();
        await middleware.BeforeAsync(new Wolverine.Envelope(new RollbackProbeCommand()), uow, CancellationToken.None);
        try
        {
            await handler();
            await middleware.AfterAsync(uow);
        }
        finally
        {
            await middleware.FinallyAsync(uow);
        }
    }

    private sealed class FaultInterceptor : DbTransactionInterceptor
    {
        public bool FailBegin { get; set; }
        public bool FailRollback { get; set; }
        public bool FailCommit { get; set; }
        public int RollbackCalls { get; private set; }

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (FailBegin) throw new TimeoutException("pool timeout");
            return base.TransactionStartingAsync(connection, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult> TransactionRollingBackAsync(
            DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            RollbackCalls++;
            if (FailRollback) throw new InvalidOperationException("transaction has completed");
            return base.TransactionRollingBackAsync(transaction, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (FailCommit) throw new IOException("commit failed");
            return base.TransactionCommittingAsync(transaction, eventData, result, cancellationToken);
        }
    }

    private sealed class SaveFaultInterceptor : SaveChangesInterceptor
    {
        public bool FailOnce { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (FailOnce)
            {
                FailOnce = false;
                throw new IOException("save failed");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class FailingDisposeTransactionFactory(RelationalTransactionFactoryDependencies dependencies)
        : IRelationalTransactionFactory
    {
        public RelationalTransaction Create(
            IRelationalConnection connection, DbTransaction transaction, Guid transactionId,
            IDiagnosticsLogger<DbLoggerCategory.Database.Transaction> logger, bool transactionOwned)
            => new FailingDisposeTransaction(connection, transaction, transactionId, logger, transactionOwned, dependencies);
    }

    private sealed class FailingDisposeTransaction(
        IRelationalConnection connection, DbTransaction transaction, Guid transactionId,
        IDiagnosticsLogger<DbLoggerCategory.Database.Transaction> logger, bool transactionOwned,
        RelationalTransactionFactoryDependencies dependencies)
        : RelationalTransaction(connection, transaction, transactionId, logger, transactionOwned, dependencies.SqlGenerationHelper)
    {
        public static bool Enabled { get; set; }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            if (Enabled) throw new InvalidOperationException("dispose failed");
        }
    }
}
