using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Interfaces;
using Wolverine;

namespace BuildingBlocks.Infrastructure.Wolverine.Middleware;

/// <summary>
/// Wraps a command handler in the unit of work's database transaction. Applied only to
/// <see cref="ICommand"/> chains; queries, integration-event handlers and commands with
/// <see cref="ICommand.SkipTransaction"/> (every OrchestrationCommand) run without one.
/// Wolverine creates one instance per handled message.
/// </summary>
public sealed class TransactionMiddleware
{
    // Wolverine runs every message in its own scope, so a command dispatched from inside another
    // command's handler would get a second DbContext and a second, independent transaction on
    // another connection. That is rejected instead, and it dooms the outer transaction (ADR-0004).
    private static readonly AsyncLocal<OpenTransaction?> Ambient = new();

    private OpenTransaction? _own;

    internal static bool IsCommandTransactionActive => Ambient.Value is not null;

    // Not 'async' on purpose: the AsyncLocal must be set in the generated handler's own execution
    // context so that it flows into the handler and is dropped again when that handler returns.
    public Task BeforeAsync(Envelope envelope, IUnitOfWork unitOfWork, CancellationToken cancellationToken)
    {
        var command = (ICommand)envelope.Message!;

        if (command.SkipTransaction)
        {
            return Task.CompletedTask;
        }

        if (Ambient.Value is { } outer)
        {
            outer.NestedCommandRejected = true;
            throw new InvalidOperationException(
                $"'{command.GetType().Name}' was dispatched from inside another transactional command. " +
                "Each dispatched command runs in its own scope with its own transaction, so the two would not be atomic. " +
                "Do the work in one handler, or coordinate the commands from an OrchestrationCommand.");
        }

        var own = new OpenTransaction();
        Ambient.Value = own;
        return BeginAsync(own, unitOfWork, cancellationToken);
    }

    private async Task BeginAsync(OpenTransaction own, IUnitOfWork unitOfWork, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        _own = own;
    }

    public async Task AfterAsync(IUnitOfWork unitOfWork)
    {
        if (_own is not { } own)
        {
            return;
        }

        // Cleared first: a failed commit already rolled back inside the unit of work.
        _own = null;

        if (own.NestedCommandRejected)
        {
            await unitOfWork.CloseTransactionAsync(new CommandFailedException(), CancellationToken.None);
            throw new InvalidOperationException(
                "The transaction was rolled back because the handler dispatched a nested transactional command, even though that failure was handled. " +
                "Let the exception propagate, or coordinate the commands from an OrchestrationCommand.");
        }

        // Commit deliberately ignores the request token: cancelling after the handler finished
        // must not abort the commit or replace an exception with OperationCanceledException.
        await unitOfWork.CloseTransactionAsync(cancellationToken: CancellationToken.None);
    }

    public async Task FinallyAsync(IUnitOfWork unitOfWork)
    {
        if (_own is null)
        {
            return;
        }

        // Still open here means validation or the handler threw (any exception, ValidationException
        // included): the caller is told the command failed, so nothing may be committed. Rollback is
        // best-effort inside the unit of work and never masks the original exception.
        _own = null;
        await unitOfWork.CloseTransactionAsync(new CommandFailedException(), CancellationToken.None);
    }

    private sealed class OpenTransaction
    {
        public volatile bool NestedCommandRejected;
    }

    // The unit of work only needs to know that the command failed; the real exception is already
    // propagating (or is thrown right after the rollback).
    private sealed class CommandFailedException() : Exception("The command pipeline failed; the transaction is rolled back.");
}
