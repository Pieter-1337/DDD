namespace BuildingBlocks.Application.Mediation;

/// <summary>
/// A message handled by exactly one <see cref="IRequestHandler{TRequest,TResponse}"/>.
/// The CQRS base records (Command, Query) implement it.
/// </summary>
public interface IRequest<out TResponse>;

public interface IRequestHandler<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    Task<TResponse> Handle(TRequest request, CancellationToken cancellationToken);
}

/// <summary>Continues the pipeline: the next behaviour, or the handler itself.</summary>
public delegate Task<TResponse> RequestHandlerDelegate<TResponse>();

/// <summary>
/// Cross-cutting step wrapped around every request handler. Behaviours run in registration
/// order: the first registered is the outermost.
/// </summary>
public interface IPipelineBehavior<in TRequest, TResponse>
    where TRequest : notnull
{
    Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken);
}

/// <summary>
/// In-process dispatch of commands and queries. The handler and the behaviours are resolved
/// from the caller's service scope, so a nested Send shares the caller's unit of work.
/// </summary>
public interface IMediator
{
    Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default);
}
