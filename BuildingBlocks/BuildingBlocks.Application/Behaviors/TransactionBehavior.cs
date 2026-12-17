using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Mediation;

namespace BuildingBlocks.Application.Behaviors
{
    /// <summary>
    /// Wraps command handlers in a database transaction.
    /// Queries and OrchestrationCommands are NOT wrapped.
    /// </summary>
    public class TransactionBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
        where TRequest : notnull
    {
        protected readonly IUnitOfWork UnitOfWork;

        public TransactionBehavior(IUnitOfWork unitOfWork)
        {
            UnitOfWork = unitOfWork;
        }

        public virtual async Task<TResponse> Handle(
            TRequest request,
            RequestHandlerDelegate<TResponse> next,
            CancellationToken cancellationToken)
        {
            // Only wrap commands in transactions (not queries, not orchestration commands)
            if (!ShouldApplyTransaction(request))
            {
                return await next();
            }

            await UnitOfWork.BeginTransactionAsync(cancellationToken);

            TResponse response;
            try
            {
                response = await next();
            }
            catch (Exception ex)
            {
                // Any exception (including ValidationException thrown by a handler after it saved)
                // rolls back: the caller is told the command failed, so nothing may be committed.
                // Rollback is best-effort inside the unit of work and never masks 'ex'.
                await UnitOfWork.CloseTransactionAsync(ex, CancellationToken.None);
                throw;
            }

            // Commit/rollback deliberately ignore the request token: cancelling after the handler
            // finished must not abort the commit or replace an exception with OperationCanceledException.
            await UnitOfWork.CloseTransactionAsync(cancellationToken: CancellationToken.None);
            return response;
        }

        /// <summary>
        /// Determines if this request should be wrapped in a transaction.
        /// Override to customize transaction behavior.
        /// </summary>
        protected virtual bool ShouldApplyTransaction(TRequest request)
        {
            // Check if it's a Command with transaction enabled
            if (request is Command<TResponse> command)
            {
                return !command.SkipTransaction;
            }

            // Queries and other request types don't get transactions
            return false;
        }
    }
}
