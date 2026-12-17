using BuildingBlocks.Application.Auth;
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using BuildingBlocks.Infrastructure.EfCore;
using BuildingBlocks.Infrastructure.Wolverine;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using FluentValidation;
using FizzWare.NBuilder;
using Moq;
using Wolverine;
using Wolverine.Runtime;

namespace BuildingBlocks.Tests;

/// <summary>
/// Base class for integration tests. Commands and queries go through the real Wolverine pipeline
/// (transaction, logging, performance, validation) in mediator-only mode: no broker, no message store.
/// One Wolverine host per test class (its handler code is generated once, up front); every test gets
/// its own SQLite in-memory database, so commands really commit / roll back while tests stay isolated.
/// Tests of one class must not run in parallel.
/// </summary>
[TestClass]
public abstract class TestBase<TContext> : ValidatorTestBase where TContext : DbContext
{
    private static readonly ConcurrentDictionary<Type, Lazy<TestHost>> Hosts = new();

    private TestHost? _testHost;
    private SqliteConnection? _connection;
    private IServiceScope? _scope;

    static TestBase()
    {
        ConfigureNBuilder();
    }

    /// <summary>
    /// Override to register bounded context-specific services (validators, domain-event handlers, etc.)
    /// </summary>
    protected abstract void RegisterBoundedContextServices(IServiceCollection services);

    /// <summary>
    /// Assemblies Wolverine scans for command/query handlers and integration-event consumers.
    /// </summary>
    protected abstract Assembly[] HandlerAssemblies { get; }

    /// <summary>
    /// Override to add test-only Wolverine configuration on top of the shared pipeline.
    /// </summary>
    protected virtual void ConfigureWolverine(WolverineOptions options)
    {
    }

    protected sealed override void RegisterServices(IServiceCollection services)
    {
        // This is called by ValidatorTestBase, but we override the full initialization
        // So this won't be used - we register everything in TestInitialize
    }

    [TestInitialize]
    public override void TestInitialize()
    {
        // Creates the stopwatch and the per-test mocks (IUnitOfWork is unused here: the real one is registered)
        base.TestInitialize();

        // The caller is authorized for everything unless a test narrows it with SetupUserRoles(...).
        CurrentUserMock.Setup(u => u.HasRole(It.IsAny<string>())).Returns(true);

        _testHost = Hosts.GetOrAdd(GetType(), _ => new Lazy<TestHost>(BuildHost)).Value;

        // SQLite in-memory requires the connection to stay open
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _testHost.Session.Connection = _connection;
        _testHost.Session.CurrentUser = CurrentUserMock.Object;
        _testHost.Session.PublishedIntegrationEvents.Clear();

        // Scope for the test's own seeding and assertions. No outer transaction: every dispatched
        // command runs in its own scope, where TransactionMiddleware really commits or rolls back.
        // Isolation comes from the fresh in-memory database per test, which is discarded in TestCleanup.
        _scope = _testHost.Host.Services.CreateScope();
        DbContext.Database.EnsureCreated();
    }

    // Runs once per derived test class (classes of a context run one after another): stops and disposes
    // the host this class used, so no started Wolverine host lingers until the test process exits.
    // A later class of the same context simply builds its own host again.
    [ClassCleanup(InheritanceBehavior.BeforeEachDerivedClass)]
    public static async Task DisposeHostsAsync()
    {
        foreach (var key in Hosts.Keys.ToArray())
        {
            if (Hosts.TryRemove(key, out var lazy) && lazy.IsValueCreated)
            {
                var host = lazy.Value.Host;
                await host.StopAsync();
                host.Dispose();
            }
        }
    }

    [TestCleanup]
    public override void TestCleanup()
    {
        _scope?.Dispose();
        _scope = null;

        _connection?.Dispose();
        _connection = null;

        base.TestCleanup();
    }

    private TestHost BuildHost()
    {
        var session = new TestSession();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());

        // Register logging (required by event handlers)
        builder.Services.AddLogging();

        builder.Services.AddSingleton(session);
        builder.Services.AddScoped<ICurrentUser>(_ => session.CurrentUser);

        // Register DbContext with the current test's SQLite connection
        builder.Services.AddDbContext<TContext>(options => options.UseSqlite(session.Connection));

        // Register UnitOfWork (real implementation, not mock)
        builder.Services.AddScoped<IUnitOfWork, EfCoreUnitOfWork<TContext>>();
        builder.Services.AddSingleton<IQueryExecutor, EfCoreQueryExecutor>();

        // Register bounded context services (validators, domain-event handlers, etc.)
        RegisterBoundedContextServices(builder.Services);

        // No broker in tests: integration events handed to the outbox are recorded instead
        // (unless the derived class registered its own IEventBus).
        builder.Services.TryAddScoped<IEventBus, RecordingEventBus>();

        builder.UseWolverine(options =>
        {
            options.Durability.Mode = DurabilityMode.MediatorOnly;
            options.ApplicationAssembly = HandlerAssemblies[0];
            options.UseBuildingBlocksPipeline(HandlerAssemblies);
            ConfigureWolverine(options);
        });

        var host = builder.Build();
        host.Start();

        // Generate and compile every handler up front: a handler Wolverine cannot build fails here,
        // and no test pays the code generation inside its measured section.
        var handlers = ((WolverineRuntime)host.Services.GetRequiredService<IWolverineRuntime>()).Handlers;
        foreach (var chain in handlers.Chains)
        {
            handlers.HandlerFor(chain.MessageType);
        }

        return new TestHost(host, session);
    }

    #region Service Accessors

    /// <summary>
    /// Dispatches a command through the full Wolverine pipeline, in a scope of its own.
    /// </summary>
    protected async Task<TResponse> InvokeAsync<TResponse>(Command<TResponse> command, CancellationToken cancellationToken = default)
    {
        try
        {
            return await GetMessageBus().InvokeCommandAsync(command, cancellationToken);
        }
        finally
        {
            // The handler used its own DbContext; drop what this test's context still tracks so
            // assertions read what was really committed.
            DbContext.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// Dispatches a query through the full Wolverine pipeline, in a scope of its own.
    /// </summary>
    protected Task<TResponse> InvokeAsync<TResponse>(Query<TResponse> query, CancellationToken cancellationToken = default)
        => GetMessageBus().InvokeQueryAsync(query, cancellationToken);

    protected IMessageBus GetMessageBus()
    {
        return _scope!.ServiceProvider.GetRequiredService<IMessageBus>();
    }

    protected new T GetService<T>() where T : notnull
    {
        return _scope!.ServiceProvider.GetRequiredService<T>();
    }

    protected new IValidator<T> ValidatorFor<T>()
    {
        return _scope!.ServiceProvider.GetRequiredService<IValidator<T>>();
    }

    /// <summary>
    /// Integration events written to the outbox during this test, committed or not.
    /// </summary>
    protected IReadOnlyCollection<IIntegrationEvent> PublishedIntegrationEvents => _testHost!.Session.PublishedIntegrationEvents;

    protected IUnitOfWork Uow => _scope!.ServiceProvider.GetRequiredService<IUnitOfWork>();

    protected TContext DbContext => _scope!.ServiceProvider.GetRequiredService<TContext>();

    #endregion

    #region Validation Helpers

    /// <summary>
    /// Returns true if the errorMessage matches the validationMessage with arguments matching pattern
    /// </summary>
    protected bool RegexMatchValidation(string errorMessage, string validationMessage)
    {
        string patternForArguments = Regex.Escape("{") + @"[\w.,:\/ ]+}";
        string valMessagePattern = Regex.Replace(validationMessage, patternForArguments, @"[\w.,:\/ ]+");
        return Regex.IsMatch(errorMessage, valMessagePattern.Replace("(", "\\(").Replace(")", "\\)"));
    }

    #endregion

    #region NBuilder Configuration

    private static void ConfigureNBuilder()
    {
        // Disable auto-naming for base entity properties
        BuilderSetup.DisablePropertyNamingFor<Entity, Guid>(x => x.Id);
    }

    #endregion
}

internal sealed record TestHost(IHost Host, TestSession Session);

/// <summary>
/// Per-test state the shared host resolves lazily: the current test's database connection and user.
/// </summary>
internal sealed class TestSession
{
    public SqliteConnection Connection { get; set; } = null!;
    public ICurrentUser CurrentUser { get; set; } = null!;
    public ConcurrentQueue<IIntegrationEvent> PublishedIntegrationEvents { get; } = new();
}

internal sealed class RecordingEventBus(TestSession session) : IEventBus
{
    public Task PublishAsync<TEvent>(TEvent @event, CancellationToken ct = default) where TEvent : class, IIntegrationEvent
    {
        session.PublishedIntegrationEvents.Enqueue(@event);
        return Task.CompletedTask;
    }
}
