using BuildingBlocks.Application.Messaging;
using FluentValidation;
using JasperFx;
using JasperFx.CodeGeneration;
using Wolverine.Configuration;
using Wolverine.ErrorHandling;
using Wolverine.Runtime.Handlers;

namespace BuildingBlocks.Infrastructure.Wolverine;

/// <summary>
/// Error handling for messages that arrive from the broker. Scoped to integration-event chains
/// because Wolverine applies retry rules to inline <c>InvokeAsync</c> calls as well: a global
/// retry would silently re-run a failed, non-idempotent command behind an HTTP request.
/// </summary>
internal sealed class IntegrationEventErrorPolicy : IHandlerPolicy
{
    public void Apply(IReadOnlyList<HandlerChain> chains, GenerationRules rules, IServiceContainer container)
    {
        foreach (var chain in chains.Where(c => c.MessageType.IsAssignableTo(typeof(IIntegrationEvent))))
        {
            chain.OnException<ValidationException>().MoveToErrorQueue();
            chain.OnException<ArgumentException>().MoveToErrorQueue();
            chain.OnAnyException().RetryWithCooldown(
                TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(15),
                TimeSpan.FromSeconds(30));
        }
    }
}
