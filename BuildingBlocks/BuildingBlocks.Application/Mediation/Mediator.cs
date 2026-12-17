using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Application.Mediation;

internal sealed class Mediator : IMediator
{
    private readonly IServiceProvider _serviceProvider;

    public Mediator(IServiceProvider serviceProvider)
        => _serviceProvider = serviceProvider;

    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var invoker = InvokerCache<TResponse>.Invokers.GetOrAdd(
            request.GetType(),
            static type => (Invoker<TResponse>)Activator.CreateInstance(
                typeof(Invoker<,>).MakeGenericType(type, typeof(TResponse)))!);

        return invoker.InvokeAsync(_serviceProvider, request, cancellationToken);
    }

    // One cache per response type: the closed handler type depends on both the request and the response type.
    private static class InvokerCache<TResponse>
    {
        public static readonly ConcurrentDictionary<Type, Invoker<TResponse>> Invokers = new();
    }

    private abstract class Invoker<TResponse>
    {
        public abstract Task<TResponse> InvokeAsync(IServiceProvider serviceProvider, IRequest<TResponse> request, CancellationToken cancellationToken);
    }

    private sealed class Invoker<TRequest, TResponse> : Invoker<TResponse>
        where TRequest : IRequest<TResponse>
    {
        public override Task<TResponse> InvokeAsync(IServiceProvider serviceProvider, IRequest<TResponse> request, CancellationToken cancellationToken)
        {
            var typedRequest = (TRequest)request;
            var handler = serviceProvider.GetService<IRequestHandler<TRequest, TResponse>>()
                ?? throw new InvalidOperationException(
                    $"No handler registered for '{typeof(TRequest).Name}'. Register its bounded context with AddBoundedContext.");

            RequestHandlerDelegate<TResponse> next = () => handler.Handle(typedRequest, cancellationToken);

            // Wrap from the innermost behaviour outwards, so the first registered behaviour runs first.
            var behaviors = serviceProvider.GetServices<IPipelineBehavior<TRequest, TResponse>>().ToArray();
            for (var i = behaviors.Length - 1; i >= 0; i--)
            {
                var behavior = behaviors[i];
                var inner = next;
                next = () => behavior.Handle(typedRequest, inner, cancellationToken);
            }

            return next();
        }
    }
}
