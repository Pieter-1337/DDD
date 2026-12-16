using BuildingBlocks.Application.DomainEvents;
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
    /// Registers a bounded context's FluentValidation validators and domain-event handlers.
    /// Add additional shared config for context services here.
    /// Also configures shared BuildingBlocks defaults (once).
    /// Command/query handlers are NOT registered here: Wolverine discovers them by convention
    /// from the assemblies handed to UseBuildingBlocksPipeline.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="boundedContextAssembly">The assembly containing validators and domain-event handlers.</param>
    public static IServiceCollection AddBoundedContext(this IServiceCollection services, Assembly boundedContextAssembly)
    {
        SetFluentValidationDefaults();

        services.AddValidatorsFromAssembly(boundedContextAssembly, includeInternalTypes: true);

        services.TryAddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
        services.AddDomainEventHandlersFromAssembly(boundedContextAssembly);

        return services;
    }

    private static void AddDomainEventHandlersFromAssembly(this IServiceCollection services, Assembly assembly)
    {
        foreach (var handlerType in assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false }))
        {
            foreach (var handlerInterface in handlerType.GetInterfaces().Where(IsDomainEventHandler))
            {
                services.TryAddEnumerable(ServiceDescriptor.Scoped(handlerInterface, handlerType));
            }
        }
    }

    private static bool IsDomainEventHandler(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IDomainEventHandler<>);

    private static void SetFluentValidationDefaults()
    {
        if (_fluentValidationDefaultsConfigured) return;

        // Use property names as-is (no PascalCase to "Display Name" conversion)
        ValidatorOptions.Global.DisplayNameResolver = (type, member, expression) => member?.Name;

        _fluentValidationDefaultsConfigured = true;
    }
}
