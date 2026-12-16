using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using BuildingBlocks.Domain.Events;
using MediatR;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BuildingBlocks.Infrastructure.EfCore;

public class EfCoreUnitOfWork<TContext> : IUnitOfWork where TContext : DbContext
{
    private readonly TContext _context;
    private readonly IEventBus? _eventBus;
    private readonly IMediator? _mediator;
    private readonly ICommitStrategy? _commitStrategy;
    private readonly ILogger<EfCoreUnitOfWork<TContext>> _logger;
    private readonly List<IIntegrationEvent> _queuedIntegrationEvents = [];
    private IDbContextTransaction? _transaction;
    private int _transactionDepth; // Track nested transaction depth
    private bool _flushPending; // Persisted outbox envelopes not yet handed to the transport
    private bool _rollbackOnly; // Set when a nested command failed; the outermost close must roll back
    private const int MaxDomainEventRounds = 100;

    public EfCoreUnitOfWork(
        TContext context,
        IEventBus? eventBus = null,
        ICommitStrategy? commitStrategy = null,
        IMediator? mediator = null,
        ILogger<EfCoreUnitOfWork<TContext>>? logger = null)
    {
        _context = context;
        _eventBus = eventBus;
        _commitStrategy = commitStrategy;
        _mediator = mediator;
        _logger = logger ?? NullLogger<EfCoreUnitOfWork<TContext>>.Instance;
    }

    public void QueueIntegrationEvent(IIntegrationEvent integrationEvent)
    {
        _queuedIntegrationEvents.Add(integrationEvent);
    }

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // Dispatch domain events BEFORE saving (allows handlers to modify state)
        await DispatchDomainEventsAsync(cancellationToken);

        // Publish integration events to the outbox BEFORE saving.
        // IEventBus.PublishAsync queues messages for the outbox (MassTransit writes to
        // OutboxMessage table, Wolverine tracks durable envelopes in the DbContext). The actual
        // commit happens in CloseTransactionAsync at depth 0; delivery is the background outbox
        // service (MassTransit) or the commit strategy's flush after the commit (Wolverine).
        // The marker outlives a failed EF save: the envelopes stay tracked while their events are
        // already dequeued, so a successful retry must still flush them.
        if (await PublishIntegrationEventsToOutboxAsync(cancellationToken))
        {
            _flushPending = true;
        }

        var result = await _context.SaveChangesAsync(cancellationToken);

        // Outside a transaction this save is its own commit, so nothing else will ever flush the
        // envelopes it just persisted.
        if (_flushPending && _transactionDepth == 0)
        {
            await FlushAfterCommitAsync();
        }

        return result;
    }

    public IRepository<T> RepositoryFor<T>() where T : class, IEntityBase
    {
        return new EfCoreRepository<TContext, T>(_context);
    }

    private async Task DispatchDomainEventsAsync(CancellationToken cancellationToken)
    {
        if (_mediator is null)
        {
            return;
        }

        // Handlers may raise further domain events (cascading) or touch other aggregates, so keep
        // draining until nothing is left. Bounded to stop a handler cycle from looping forever.
        for (var round = 0; round < MaxDomainEventRounds; round++)
        {
            var entitiesWithEvents = _context.ChangeTracker
                .Entries<IHasDomainEvents>()
                .Where(e => e.Entity.DomainEvents.Count > 0)
                .Select(e => e.Entity)
                .ToList();

            if (entitiesWithEvents.Count == 0)
            {
                return;
            }

            foreach (var entity in entitiesWithEvents)
            {
                foreach (var domainEvent in entity.DomainEvents.ToList())
                {
                    await _mediator.Publish(domainEvent, cancellationToken);

                    // Removed only after a successful publish, so a throwing handler leaves the
                    // event (and everything after it) on the entity for a retry in the same scope.
                    entity.RemoveDomainEvent(domainEvent);
                }
            }
        }

        if (HasPendingDomainEvents())
        {
            throw new InvalidOperationException(
                $"Domain events were still being raised after {MaxDomainEventRounds} dispatch rounds; a domain event handler cycle is likely.");
        }
    }

    private bool HasPendingDomainEvents() =>
        _context.ChangeTracker.Entries<IHasDomainEvents>().Any(e => e.Entity.DomainEvents.Count > 0);

    private async Task<bool> PublishIntegrationEventsToOutboxAsync(CancellationToken cancellationToken)
    {
        if (_eventBus is null || _queuedIntegrationEvents.Count == 0)
        {
            return false;
        }

        while (_queuedIntegrationEvents.Count > 0)
        {
            var integrationEvent = _queuedIntegrationEvents[0];
            var eventType = integrationEvent.GetType().Name;

            _logger.LogInformation(
                "Writing integration event {EventType} with EventId {EventId} to outbox",
                eventType,
                integrationEvent.EventId);

            // With Bus Outbox, this writes to the OutboxMessage table (not RabbitMQ directly)
            // Use reflection to call the generic PublishAsync method with the correct type
            var publishMethod = typeof(IEventBus)
                .GetMethod(nameof(IEventBus.PublishAsync))!
                .MakeGenericMethod(integrationEvent.GetType());

            try
            {
                await (Task)publishMethod.Invoke(_eventBus, [integrationEvent, cancellationToken])!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }

            // Dequeued only once handed to the bus: a failure leaves this and later events queued.
            _queuedIntegrationEvents.RemoveAt(0);
        }

        return true;
    }

    public async Task BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        // Already in a transaction, reuse it
        if (_transactionDepth > 0)
        {
            _transactionDepth++;
            return;
        }

        // Depth is only raised after the transaction really started, so a failed Begin
        // leaves the unit of work exactly as it was.
        _transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        _transactionDepth = 1;
        _rollbackOnly = false;
    }

    public async Task CloseTransactionAsync(Exception? exception = null, CancellationToken cancellationToken = default)
    {
        // cancellationToken is intentionally unused: commit and rollback must complete even when the
        // request was aborted, and must not replace the original exception with OperationCanceledException.
        if (_transactionDepth <= 0 || _transaction is null)
        {
            _transactionDepth = 0;
            return;
        }

        // A failure in a nested command dooms the shared transaction even if the caller
        // catches the exception and carries on.
        if (exception is not null)
        {
            _rollbackOnly = true;
        }

        _transactionDepth--;

        // Still in nested calls, don't commit/rollback yet
        if (_transactionDepth > 0)
        {
            return;
        }

        var transaction = _transaction;
        var rollbackOnly = _rollbackOnly;
        _transaction = null;
        _rollbackOnly = false;

        try
        {
            if (rollbackOnly)
            {
                await RollbackAndDiscardAsync(transaction);

                if (exception is null)
                {
                    throw new InvalidOperationException(
                        "The transaction was rolled back because a nested command failed, even though that failure was handled. " +
                        "Let the exception propagate, or run the nested command in its own scope.");
                }

                return;
            }

            try
            {
                await transaction.CommitAsync(CancellationToken.None);
            }
            catch
            {
                await RollbackAndDiscardAsync(transaction);
                throw;
            }
        }
        finally
        {
            try
            {
                await transaction.DisposeAsync();
            }
            catch (Exception disposeException)
            {
                _logger.LogWarning(disposeException, "Disposing the completed transaction failed");
            }
        }

        // The data is committed; a flush failure must not surface as a failed command because
        // commands are not idempotent. Persisted-but-unsent messages stay in the outbox.
        await FlushAfterCommitAsync();
    }

    private async Task RollbackAndDiscardAsync(IDbContextTransaction transaction)
    {
        // Discard first: even if the rollback throws, nothing from the failed unit of work may
        // be published or saved later in this scope.
        _queuedIntegrationEvents.Clear();
        _flushPending = false;
        _context.ChangeTracker.Clear();

        try
        {
            // After a deadlock or XACT_ABORT the server has already rolled back and the connection may be gone.
            if (transaction.GetDbTransaction().Connection is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
        }
        catch (Exception rollbackException)
        {
            _logger.LogWarning(rollbackException, "Rolling back the transaction failed; the original failure is preserved");
        }
    }

    private async Task FlushAfterCommitAsync()
    {
        if (_commitStrategy is null)
        {
            return;
        }

        _flushPending = false;

        try
        {
            await _commitStrategy.FlushAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Flushing committed outbox messages failed. The messages are durable in the outbox and will be sent later (Wolverine: possibly only after a restart).");
        }
    }
}
