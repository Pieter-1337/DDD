# 06 — The in-house mediator

The tutorials 01–05 were written with MediatR. MediatR became commercial from v13 (12.x is frozen), so the repo now ships its own mediator with **the same interfaces**: `BuildingBlocks/BuildingBlocks.Application/Mediation`. Handlers, behaviours and controllers only changed their `using`. Decision: [ADR-0005](../adr/0005-in-house-mediator-and-framework-switch.md).

## The contracts

```csharp
namespace BuildingBlocks.Application.Mediation;

public interface IRequest<out TResponse>;

public interface IRequestHandler<in TRequest, TResponse> where TRequest : IRequest<TResponse>
{
    Task<TResponse> Handle(TRequest request, CancellationToken cancellationToken);
}

public delegate Task<TResponse> RequestHandlerDelegate<TResponse>();

public interface IPipelineBehavior<in TRequest, TResponse> where TRequest : notnull
{
    Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken);
}

public interface IMediator
{
    Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default);
}
```

`Command<TResponse>` and `Query<TResponse>` implement `IRequest<TResponse>`, so `_mediator.Send(command)` infers the response type.

## How `Send` works

`Mediator.Send` (internal, about 50 lines):

1. Looks up a cached invoker for the request's runtime type.
2. Resolves `IRequestHandler<TRequest, TResponse>` from the **caller's scope** (a missing handler throws `InvalidOperationException` naming the request).
3. Resolves every `IPipelineBehavior<TRequest, TResponse>` from the same scope and wraps them around the handler, innermost first, so **the first registered behaviour runs outermost**.

Because everything comes from the caller's scope, a handler that sends another command shares its `DbContext` and `IUnitOfWork`. The nested command's `TransactionBehavior` joins the outer transaction (the unit of work counts depth), and a failure inside it marks the outer transaction rollback-only.

## Registration

```csharp
services.AddBoundedContext(typeof(ServiceCollectionExtensions).Assembly); // IMediator, handlers, domain-event handlers, validators
services.AddDefaultPipelineBehaviors();                                   // Transaction -> Logging -> Validation -> Performance -> UnhandledException
```

`AddBoundedContext` registers every `IRequestHandler<,>` in the assembly, public or internal. Domain-event handlers (`IDomainEventHandler<T>`) are registered by the same call but are not requests: `EfCoreUnitOfWork` dispatches them through `IDomainEventDispatcher` during `SaveChangesAsync`, before the save.

## What it deliberately does not do

- **No notifications / `Publish`.** Domain events have their own dispatcher; integration events go through `IEventBus` and the outbox.
- **No assembly scanning for behaviours.** The pipeline is registered explicitly, so its order is visible in one place.
- **No messaging.** The mediator is in-process only. MassTransit or Wolverine (chosen by `MessagingFramework`) only carry integration events between services; their consumers call `IMediator.Send`.

## Tests

`BuildingBlocks.Tests/MediatorTests` covers the response, behaviour order, the caller's scope for nested sends, the missing-handler error and exception propagation. Handler tests (`TestBase<TContext>`) dispatch through the same mediator with the full default pipeline.
