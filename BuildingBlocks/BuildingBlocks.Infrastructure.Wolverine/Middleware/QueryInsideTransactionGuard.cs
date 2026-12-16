using Wolverine;

namespace BuildingBlocks.Infrastructure.Wolverine.Middleware;

/// <summary>
/// Rejects a query dispatched through the bus from inside a transactional command. The query would
/// run in its own scope on a second connection: it would not see the command's uncommitted changes
/// and could wait on the command's own locks. Read through the handler's unit of work instead (ADR-0004).
/// Like a rejected nested command, the rejection dooms the open transaction, so a handler that catches
/// the exception still rolls back.
/// </summary>
public static class QueryInsideTransactionGuard
{
    public static void Before(Envelope envelope)
    {
        if (TransactionMiddleware.IsCommandTransactionActive)
        {
            TransactionMiddleware.MarkActiveTransactionRollbackOnly();
            throw new InvalidOperationException(
                $"'{envelope.Message?.GetType().Name}' was dispatched from inside a transactional command. " +
                "A dispatched query runs in its own scope on another connection: it cannot see the command's uncommitted changes and may block on its locks. " +
                "Read through the handler's IUnitOfWork instead, or dispatch the query before the command.");
        }
    }
}
