using BuildingBlocks.Application.Behaviors;
using BuildingBlocks.Application.DomainEvents;
using BuildingBlocks.Application.Mediation;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Reflection;

namespace BuildingBlocks.Application;

/// <summary>
/// Extension methods for configuring BuildingBlocks services.
/// </summary>
public static class BuildingBlocksServiceCollectionExtensions
{
    private static bool _fluentValidationDefaultsConfigured;

    /// <summary>
    /// Registers a bounded context's request handlers, domain-event handlers and FluentValidation validators.
    /// Add additional shared config for context services here.
    /// Also configures shared BuildingBlocks defaults (once).
    /// Does NOT register pipeline behaviors - call AddDefaultPipelineBehaviors() separately.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="boundedContextAssembly">The assembly containing handlers and validators.</param>
    public static IServiceCollection AddBoundedContext(this IServiceCollection services, Assembly boundedContextAssembly)
    {
        SetFluentValidationDefaults();

        services.TryAddTransient<IMediator, Mediator>();
        services.TryAddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
        services.AddHandlersFromAssembly(boundedContextAssembly);

        services.AddValidatorsFromAssembly(boundedContextAssembly, includeInternalTypes: true);

        return services;
    }

    /// <summary>
    /// Registers the default pipeline behaviors from BuildingBlocks.
    /// Order matters: behaviors execute in the order they are registered (first = outermost).
    /// </summary>
    public static IServiceCollection AddDefaultPipelineBehaviors(this IServiceCollection services)
    {
        // Order: Transaction -> Logging -> Validation -> Performance -> UnhandledException -> Handler
        // Transaction is first so validators run inside the transaction (if they need DB access)
        // TryAddEnumerable: calling this twice must not run every behaviour twice.
        services.TryAddEnumerable(ServiceDescriptor.Transient(typeof(IPipelineBehavior<,>), typeof(TransactionBehavior<,>)));
        services.TryAddEnumerable(ServiceDescriptor.Transient(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>)));
        services.TryAddEnumerable(ServiceDescriptor.Transient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>)));
        services.TryAddEnumerable(ServiceDescriptor.Transient(typeof(IPipelineBehavior<,>), typeof(PerformanceBehavior<,>)));
        services.TryAddEnumerable(ServiceDescriptor.Transient(typeof(IPipelineBehavior<,>), typeof(UnhandledExceptionBehavior<,>)));

        return services;
    }

    // Request handlers and domain-event handlers, public or internal.
    private static void AddHandlersFromAssembly(this IServiceCollection services, Assembly assembly)
    {
        foreach (var type in assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false }))
        {
            foreach (var handlerInterface in type.GetInterfaces().Where(i => i.IsGenericType))
            {
                var definition = handlerInterface.GetGenericTypeDefinition();

                if (definition == typeof(IRequestHandler<,>))
                {
                    services.TryAddTransient(handlerInterface, type);
                }
                else if (definition == typeof(IDomainEventHandler<>))
                {
                    services.TryAddEnumerable(ServiceDescriptor.Scoped(handlerInterface, type));
                }
            }
        }
    }

    private static void SetFluentValidationDefaults()
    {
        if (_fluentValidationDefaultsConfigured) return;

        // Use property names as-is (no PascalCase to "Display Name" conversion)
        ValidatorOptions.Global.DisplayNameResolver = (type, member, expression) => member?.Name;

        _fluentValidationDefaultsConfigured = true;
    }
}
