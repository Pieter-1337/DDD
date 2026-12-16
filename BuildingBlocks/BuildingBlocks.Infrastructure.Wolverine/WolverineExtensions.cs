using System.Reflection;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Messaging;
using FluentValidation;
using JasperFx;
using JasperFx.CodeGeneration.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;
using Wolverine.AzureServiceBus;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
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

    public static IHostApplicationBuilder AddWolverineEventBus<TDbContext>(
        this IHostApplicationBuilder builder,
        string dbConnectionString,
        string schemaName,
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
            if (selection.Broker == BrokerNames.AzureServiceBus)
            {
                // Emulator only: topology provisioning uses a separate HTTP management
                // port the 'messaging' data-plane string can't reach, so wire the admin
                // string below. Null (and skipped) on RabbitMQ / real namespaces, where one
                // endpoint serves both planes. See ADR-0003.
                opts.UseAzureServiceBus(selection.ConnectionString)
                    .AutoProvision()
                    .UseConventionalRouting();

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
                    .UseConventionalRouting();
            }

            // --- Broker-agnostic configuration (shared above the transport branch) ---

            // Wolverine 6 flipped the default ServiceLocationPolicy to NotAllowed, which
            // rejects our consumers' IMediator dispatch (MediatR resolves via IServiceProvider).
            // Restore the 5.x default; AllowedButWarn keeps the reliance visible in logs. See ADR-0003.
            opts.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

            // Only discover handlers where the first parameter implements IIntegrationEvent.
            // This prevents accidental handler registration for non-event types.
            opts.Discovery.CustomizeHandlerDiscovery(q =>
            {
                q.Excludes.WithCondition("Non-IIntegrationEvent handlers", t =>
                    !HasIntegrationEventHandlerMethod(t));
            });

            // Configure transactional outbox with SQL Server (per-BC schema).
            // The at-least-once delivery guarantee is identical across both brokers.
            opts.PersistMessagesWithSqlServer(dbConnectionString, schemaName);
            opts.AutoBuildMessageStorageOnStartup = autoBuildMessageStorage;

            // Use EF Core transactions for atomic outbox
            opts.UseEntityFrameworkCoreTransactions();

            // Global on 'opts' so retries are identical across both brokers.
            opts.OnException<ValidationException>().MoveToErrorQueue();
            opts.OnException<ArgumentException>().MoveToErrorQueue();
            opts.OnAnyException().RetryWithCooldown(
                TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(15),
                TimeSpan.FromSeconds(30));

            configureWolverine?.Invoke(opts);
        });

        return builder;
    }

    private static bool HasIntegrationEventHandlerMethod(Type type)
    {
        return type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Any(m =>
                m.Name is "Handle" or "HandleAsync" &&
                m.GetParameters().FirstOrDefault()?.ParameterType
                    .IsAssignableTo(typeof(IIntegrationEvent)) == true);
    }
}
