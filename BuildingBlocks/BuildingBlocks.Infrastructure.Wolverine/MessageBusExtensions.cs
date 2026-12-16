using BuildingBlocks.Application.Cqrs;
using Wolverine;

namespace BuildingBlocks.Infrastructure.Wolverine;

/// <summary>
/// Typed in-process dispatch for the CQRS base records. <c>IMessageBus.InvokeAsync&lt;T&gt;</c> takes
/// the message as <c>object</c>, so a wrong <c>T</c> compiles and returns null at runtime; these
/// take the response type from the command/query itself.
/// </summary>
public static class MessageBusExtensions
{
    public static Task<TResponse> InvokeCommandAsync<TResponse>(
        this IMessageBus bus, Command<TResponse> command, CancellationToken cancellationToken = default)
        => bus.InvokeAsync<TResponse>(command, cancellationToken);

    public static Task<TResponse> InvokeQueryAsync<TResponse>(
        this IMessageBus bus, Query<TResponse> query, CancellationToken cancellationToken = default)
        => bus.InvokeAsync<TResponse>(query, cancellationToken);
}
