using BuildingBlocks.Domain;
using BuildingBlocks.Infrastructure.EfCore;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using BuildingBlocks.Application.Mediation;
using FluentValidation;
using FizzWare.NBuilder;
using BuildingBlocks.Application;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Messaging;
using Moq;

namespace BuildingBlocks.Tests;

/// <summary>
/// Base class for integration tests.
/// Each test gets its own SQLite in-memory database that is disposed after the test, so commands run
/// at transaction depth 1 (TransactionBehavior really commits / rolls back) while tests stay isolated.
/// </summary>
[TestClass]
public abstract class TestBase<TContext> : ValidatorTestBase where TContext : DbContext
{
    private ServiceProvider? _serviceProvider;
    private SqliteConnection? _connection;
    private IServiceScope? _scope;

    static TestBase()
    {
        ConfigureNBuilder();
    }

    /// <summary>
    /// Override to register bounded context-specific services (handlers, validators, etc.)
    /// </summary>
    protected abstract void RegisterBoundedContextServices(IServiceCollection services);

    protected sealed override void RegisterServices(IServiceCollection services)
    {
        // This is called by ValidatorTestBase, but we override the full initialization
        // So this won't be used - we register everything in TestInitialize
    }

    [TestInitialize]
    public override void TestInitialize()
    {
        // Don't call base - we handle everything here with real database
        base.TestInitialize(); // For stopwatch and the ICurrentUser mock

        // The caller is authorized for everything unless a test narrows it with SetupUserRoles(...).
        CurrentUserMock.Setup(u => u.HasRole(It.IsAny<string>())).Returns(true);

        // SQLite in-memory requires the connection to stay open
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();

        // Register logging (required by event handlers)
        services.AddLogging();

        // Register DbContext with SQLite
        services.AddDbContext<TContext>(options =>
            options.UseSqlite(_connection));

        // Register UnitOfWork (real implementation, not mock)
        services.AddScoped<IUnitOfWork, EfCoreUnitOfWork<TContext>>();
        services.AddSingleton<IQueryExecutor, EfCoreQueryExecutor>();

        services.AddSingleton(CurrentUserMock.Object);

        // No broker in tests: integration events handed to the outbox are recorded instead
        PublishedIntegrationEvents = [];
        services.AddSingleton<IEventBus>(new RecordingEventBus(PublishedIntegrationEvents));

        // Register bounded context services (handlers, validators, etc.)
        RegisterBoundedContextServices(services);

        // Same pipeline as the WebApis: transaction, logging, validation, performance
        services.AddDefaultPipelineBehaviors();

        _serviceProvider = services.BuildServiceProvider();

        // Ensure database is created
        using var scope = _serviceProvider.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TContext>();
        dbContext.Database.EnsureCreated();

        // Scope for the test. No outer transaction: every command's TransactionBehavior runs at
        // depth 1 and really commits or rolls back. Isolation comes from the fresh in-memory
        // database per test, which is discarded in TestCleanup.
        _scope = _serviceProvider.CreateScope();
    }

    [TestCleanup]
    public override void TestCleanup()
    {
        _scope?.Dispose();
        _scope = null;

        _serviceProvider?.Dispose();
        _serviceProvider = null;

        _connection?.Dispose();
        _connection = null;

        base.TestCleanup();
    }

    #region Service Accessors

    protected IMediator GetMediator()
    {
        return _scope!.ServiceProvider.GetRequiredService<IMediator>();
    }

    protected new IValidator<T> ValidatorFor<T>()
    {
        return _scope!.ServiceProvider.GetRequiredService<IValidator<T>>();
    }

    /// <summary>Integration events the unit of work handed to the outbox during this test.</summary>
    protected List<IIntegrationEvent> PublishedIntegrationEvents { get; private set; } = [];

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

internal sealed class RecordingEventBus(List<IIntegrationEvent> published) : IEventBus
{
    public Task PublishAsync<TEvent>(TEvent @event, CancellationToken ct = default) where TEvent : class, IIntegrationEvent
    {
        published.Add(@event);
        return Task.CompletedTask;
    }
}
