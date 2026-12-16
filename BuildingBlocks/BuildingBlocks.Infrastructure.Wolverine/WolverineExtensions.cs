using System.Reflection;
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.DomainEvents;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Messaging;
using JasperFx;
using JasperFx.CodeGeneration.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;
using Wolverine.AzureServiceBus;
using Wolverine.EntityFrameworkCore;
using BuildingBlocks.Infrastructure.Wolverine.Middleware;
using Wolverine.RabbitMQ;
using Wolverine.SqlServer;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("BuildingBlocks.Tests")]

namespace BuildingBlocks.Infrastructure.Wolverine;

public static class WolverineExtensions
{
    /// <summary>
    /// Optional second connection string, injected by the Aspire AppHost only on the
    /// Azure Service Bus *emulator* path. It targets the emulator's separate HTTP
    /// management plane (port 5300) for topology provisioning, while the single
    /// <c>messaging</c> string (owned by <see cref="BrokerSelector"/>) targets the AMQP
    /// data plane (5672). See ADR-0001/ADR-0003.
    /// </summary>
    internal const string MessagingAdminConnectionStringName = "messaging-admin";

    /// <summary>
    /// Config key (an <see cref="AutoCreate"/> name: None, CreateOnly, CreateOrUpdate, All) controlling whether
    /// Wolverine builds/updates its message-storage tables on startup. Unset means CreateOrUpdate in Development
    /// and None everywhere else, so a production login does not need DDL rights.
    /// </summary>
    internal const string AutoBuildMessageStorageKey = "Wolverine:AutoBuildMessageStorageOnStartup";

    internal static AutoCreate ResolveAutoBuildMessageStorage(IConfiguration configuration, bool isDevelopment)
    {
        var configured = configuration[AutoBuildMessageStorageKey];

        if (string.IsNullOrWhiteSpace(configured))
        {
            return isDevelopment ? AutoCreate.CreateOrUpdate : AutoCreate.None;
        }

        // Names only: Enum.TryParse also accepts numeric strings, including undefined ones like "999".
        if (int.TryParse(configured.Trim(), out _) ||
            !Enum.TryParse<AutoCreate>(configured, ignoreCase: true, out var mode) ||
            !Enum.IsDefined(mode))
        {
            throw new InvalidOperationException(
                $"'{AutoBuildMessageStorageKey}' value '{configured}' is not valid. " +
                $"Use one of: {string.Join(", ", Enum.GetNames<AutoCreate>())}.");
        }

        return mode;
    }

    /// <summary>
    /// Wires Wolverine as both the in-process mediator (commands, queries) and the messaging
    /// framework (integration events over RabbitMQ or Azure Service Bus, chosen by 'MessageBroker'),
    /// with the transactional outbox in <typeparamref name="TDbContext"/>'s SQL Server database.
    /// </summary>
    /// <param name="handlerAssemblies">
    /// Assemblies holding command/query handlers and integration-event consumers (typically the
    /// context's Application and Infrastructure assemblies).
    /// </param>
    public static IHostApplicationBuilder AddWolverineMessaging<TDbContext>(
        this IHostApplicationBuilder builder,
        string dbConnectionString,
        string schemaName,
        Assembly[] handlerAssemblies,
        Action<WolverineOptions>? configureWolverine = null)
        where TDbContext : DbContext
    {
        // Single source for the broker decision: reads 'MessageBroker', resolves the
        // 'messaging' connection string, and runs the format guards (see ADR-0001).
        // Note: the old 'RabbitMQ:' config-section fallback is gone — 'messaging' is
        // now required for every broker, including non-Aspire environments.
        var selection = BrokerSelector.Resolve(builder.Configuration);

        // Captured here (outside the host-build lambda, which runs after this method
        // returns) so the ASB branch can wire the emulator's management plane. Null on
        // RabbitMQ and on real Azure namespaces (one endpoint serves both planes there).
        var adminConnectionString = builder.Configuration.GetConnectionString(MessagingAdminConnectionStringName);

        var autoBuildMessageStorage = ResolveAutoBuildMessageStorage(
            builder.Configuration, builder.Environment.IsDevelopment());

        builder.Services.AddScoped<IEventBus, WolverineDbContextEventBus<TDbContext>>();
        builder.Services.AddScoped<ICommitStrategy, WolverineCommitStrategy<TDbContext>>();
        builder.Services.AddScoped(typeof(IDbContextOutbox<TDbContext>), typeof(DbContextOutbox<TDbContext>));

        builder.UseWolverine(opts =>
        {
            // --- Transport branch (the only broker-specific code) ---
            // Only integration events travel over the broker. Commands and queries are handled by
            // Wolverine too now, and conventional routing would otherwise give each of them a queue.
            if (selection.Broker == BrokerNames.AzureServiceBus)
            {
                // Emulator only: topology provisioning uses a separate HTTP management
                // port the 'messaging' data-plane string can't reach, so wire the admin
                // string below. Null (and skipped) on RabbitMQ / real namespaces, where one
                // endpoint serves both planes. See ADR-0003.
                opts.UseAzureServiceBus(selection.ConnectionString)
                    .AutoProvision()
                    .UseConventionalRouting(routing => routing.IncludeTypes(IsIntegrationEvent));

                if (!string.IsNullOrWhiteSpace(adminConnectionString))
                {
                    opts.Transports.GetOrCreate<AzureServiceBusTransport>()
                        .ManagementConnectionString = adminConnectionString;
                }
            }
            else
            {
                // The broker-selection module already validated this is an AMQP URI
                // (e.g. Aspire's amqp://guest:guest@localhost:5672).
                opts.UseRabbitMq(new Uri(selection.ConnectionString))
                    .AutoProvision()
                    .UseConventionalRouting(routing => routing.IncludeTypes(IsIntegrationEvent));
            }

            // --- Broker-agnostic configuration (shared above the transport branch) ---

            opts.UseBuildingBlocksPipeline(handlerAssemblies);

            // Configure transactional outbox with SQL Server (per-BC schema).
            // The at-least-once delivery guarantee is identical across both brokers.
            opts.PersistMessagesWithSqlServer(dbConnectionString, schemaName);
            opts.AutoBuildMessageStorageOnStartup = autoBuildMessageStorage;

            // Durable endpoints are what make the outbox an outbox: an outgoing envelope is written to
            // wolverine_outgoing_envelopes inside the unit of work's transaction and deleted once the
            // broker has it, so a crash or broker outage between commit and flush loses nothing (the
            // durability agent re-sends it). Without this, senders are buffered in memory only.
            // The durable inbox does the same for received messages and de-duplicates redeliveries by id.
            opts.Policies.UseDurableOutboxOnAllSendingEndpoints();
            opts.Policies.UseDurableInboxOnAllListeners();

            // Enrols the DbContext's transaction in the outbox (IDbContextOutbox). The transaction
            // itself is owned by the unit of work via TransactionMiddleware, not by AutoApplyTransactions.
            opts.UseEntityFrameworkCoreTransactions();

            configureWolverine?.Invoke(opts);
        });

        return builder;
    }

    /// <summary>
    /// The handler pipeline shared by the real hosts and the in-process test host: handler
    /// discovery plus the middleware that used to be MediatR pipeline behaviours.
    /// Order (outermost first): Transaction -> Logging -> Performance -> Validation -> handler.
    /// Transaction is first so validators run inside the transaction and a validation failure
    /// rolls back like any other exception.
    /// </summary>
    public static WolverineOptions UseBuildingBlocksPipeline(this WolverineOptions opts, params Assembly[] handlerAssemblies)
    {
        foreach (var assembly in handlerAssemblies)
        {
            opts.Discovery.IncludeAssembly(assembly);
        }

        // Domain-event handlers run in-process inside the unit of work that raised the event
        // (IDomainEventDispatcher); they must never be picked up as message handlers.
        opts.Discovery.CustomizeHandlerDiscovery(q =>
            q.Excludes.WithCondition("Domain event handlers", IsDomainEventHandler));

        // Every handled message runs in its own DI scope, and the unit of work, its DbContext,
        // the (internal) validators and ICurrentUser are resolved from that scope by design.
        // AllowedButWarn would log a service-location warning for practically every handler chain,
        // for a pattern that is intentional here, so the warnings would only bury real ones.
        opts.ServiceLocationPolicy = ServiceLocationPolicy.AlwaysAllowed;
        opts.CodeGeneration.AlwaysUseServiceLocationFor<IUnitOfWork>();

        opts.Policies.AddMiddleware(typeof(TransactionMiddleware), chain => chain.MessageType.IsAssignableTo(typeof(ICommand)));
        opts.Policies.AddMiddleware(typeof(QueryInsideTransactionGuard), chain => chain.MessageType.IsAssignableTo(typeof(IQuery)));
        opts.Policies.AddMiddleware(typeof(LoggingMiddleware));
        opts.Policies.AddMiddleware(typeof(PerformanceMiddleware));
        opts.Policies.Add<ValidationPolicy>();
        opts.Policies.Add<IntegrationEventErrorPolicy>();

        return opts;
    }

    internal static bool IsIntegrationEvent(Type type) => type.IsAssignableTo(typeof(IIntegrationEvent));

    private static bool IsDomainEventHandler(Type type) =>
        type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDomainEventHandler<>));
}
