# Test Infrastructure

## Overview

This document covers setting up the shared test infrastructure in `BuildingBlocks.Tests`.

---

## Step 1: Create BuildingBlocks.Tests Project

Create a new test project at the solution root level:

```bash
dotnet new mstest -n BuildingBlocks.Tests -o BuildingBlocks/BuildingBlocks.Tests
dotnet sln add BuildingBlocks/BuildingBlocks.Tests
```

### BuildingBlocks.Tests.csproj

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net9.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" />
    <PackageReference Include="MSTest.TestAdapter" />
    <PackageReference Include="MSTest.TestFramework" />
    <PackageReference Include="Moq" />
    <PackageReference Include="Shouldly" />
    <PackageReference Include="NBuilder" />
    <PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" />
    <PackageReference Include="Microsoft.EntityFrameworkCore" />
    <PackageReference Include="FluentValidation.DependencyInjectionExtensions" />
    <PackageReference Include="Microsoft.Extensions.Configuration" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\BuildingBlocks.Application\BuildingBlocks.Application.csproj" />
    <ProjectReference Include="..\BuildingBlocks.Infrastructure.EfCore\BuildingBlocks.Infrastructure.EfCore.csproj" />
    <ProjectReference Include="..\BuildingBlocks.Domain\BuildingBlocks.Domain.csproj" />
    <ProjectReference Include="..\BuildingBlocks.Infrastructure.Wolverine\BuildingBlocks.Infrastructure.Wolverine.csproj" />
  </ItemGroup>

</Project>
```

**Note:** Package versions come from `Directory.Packages.props` (central package management).

---

## Step 2: Create ValidatorTestBase (Unit Tests)

This base class provides a DI container with **mocked `IUnitOfWork`** for fast validator unit tests.

Location: `BuildingBlocks.Tests/ValidatorTestBase.cs`

```csharp
using System.Diagnostics;
using System.Globalization;
using BuildingBlocks.Application.Auth;
using BuildingBlocks.Application.Interfaces;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Shouldly;

namespace BuildingBlocks.Tests;

/// <summary>
/// Base class for validator unit tests.
/// Provides DI container with validators and a mocked IUnitOfWork.
/// </summary>
[TestClass]
public abstract class ValidatorTestBase
{
    #region FluentValidation Error Codes

    protected const string VALIDATION_NULL_VALIDATOR = "NullValidator";
    protected const string VALIDATION_EMPTY_VALIDATOR = "EmptyValidator";
    protected const string VALIDATION_NOT_EMPTY_VALIDATOR = "NotEmptyValidator";
    protected const string VALIDATION_NOT_NULL_VALIDATOR = "NotNullValidator";
    protected const string VALIDATION_GREATERTHAN_VALIDATOR = "GreaterThanValidator";
    protected const string VALIDATION_GREATERTHANOREQUAL_VALIDATOR = "GreaterThanOrEqualValidator";
    protected const string VALIDATION_LESSTHAN_VALIDATOR = "LessThanValidator";
    protected const string VALIDATION_LESSTHANOREQUAL_VALIDATOR = "LessThanOrEqualValidator";
    protected const string VALIDATION_INCLUSIVEBETWEEN_VALIDATOR = "InclusiveBetweenValidator";
    protected const string VALIDATION_MAXLENGTH_VALIDATOR = "MaximumLengthValidator";
    protected const string VALIDATION_PREDICATE_VALIDATOR = "PredicateValidator";
    protected const string VALIDATION_ASYNCPREDICATE_VALIDATOR = "AsyncPredicateValidator";
    protected const string VALIDATION_EMAIL_VALIDATOR = "EmailValidator";
    protected const string VALIDATION_EQUAL_VALIDATOR = "EqualValidator";
    protected const string VALIDATION_NOT_EQUAL_VALIDATOR = "NotEqualValidator";
    protected const string VALIDATION_REGEX_VALIDATOR = "RegularExpressionValidator";
    protected const string VALIDATION_ENUM_VALIDATOR = "EnumValidator";

    #endregion

    private ServiceProvider? _serviceProvider;
    private Stopwatch? _stopwatch;

    protected Mock<IUnitOfWork> UnitOfWorkMock { get; private set; } = null!;

    public TestContext? TestContext { get; set; }

    protected Mock<ICurrentUser> CurrentUserMock { get; private set; } = null!;

    /// <summary>
    /// Override to register validators and any additional services.
    /// </summary>
    protected abstract void RegisterServices(IServiceCollection services);

    [TestInitialize]
    public virtual void TestInitialize()
    {
        _stopwatch = new Stopwatch();

        var services = new ServiceCollection();

        // Register mocked IUnitOfWork for validators that need it
        UnitOfWorkMock = new Mock<IUnitOfWork>();
        services.AddSingleton(UnitOfWorkMock.Object);

        // Authenticated, with no roles by default. Role-gated validators need SetupUserRoles(...).
        CurrentUserMock = new Mock<ICurrentUser>();
        CurrentUserMock.Setup(u => u.IsAuthenticated).Returns(true);
        CurrentUserMock.Setup(u => u.UserId).Returns("test-user-id");
        CurrentUserMock.Setup(u => u.Name).Returns("Test User");
        CurrentUserMock.Setup(u => u.Email).Returns("test@test.com");
        CurrentUserMock.Setup(u => u.Roles).Returns(Array.Empty<string>());
        CurrentUserMock.Setup(u => u.HasRole(It.IsAny<string>())).Returns(false);
        services.AddSingleton(CurrentUserMock.Object);

        // Let derived class register validators
        RegisterServices(services);

        _serviceProvider = services.BuildServiceProvider();
    }

    /// <summary>
    /// Configure the mocked ICurrentUser to return the given roles.
    /// Call this in the Arrange section of any test that exercises a role-gated validator.
    /// </summary>
    protected void SetupUserRoles(params string[] roles)
    {
        var list = roles.ToList();
        CurrentUserMock.Setup(u => u.Roles).Returns(list);
        CurrentUserMock.Setup(u => u.HasRole(It.IsAny<string>()))
            .Returns((string r) => list.Contains(r));
    }

    [TestCleanup]
    public virtual void TestCleanup()
    {
        _serviceProvider?.Dispose();
        _serviceProvider = null;
    }

    #region Service Accessors

    protected IValidator<T> ValidatorFor<T>()
    {
        return _serviceProvider!.GetRequiredService<IValidator<T>>();
    }

    protected T GetService<T>() where T : notnull
    {
        return _serviceProvider!.GetRequiredService<T>();
    }

    #endregion

    #region Stopwatch

    protected void StartStopwatch() => _stopwatch?.Restart();
    protected void StopStopwatch() => _stopwatch?.Stop();
    protected decimal ElapsedSeconds() => _stopwatch is not null
        ? (decimal)_stopwatch.Elapsed.TotalSeconds
        : -1;
    protected long ElapsedMilliseconds() => _stopwatch?.ElapsedMilliseconds ?? -1;

    #endregion

    #region Culture

    protected void SetCurrentCulture(string language = "en-GB")
    {
        CultureInfo.CurrentCulture = new CultureInfo(language);
        CultureInfo.CurrentUICulture = new CultureInfo(language);
    }

    #endregion
}

/// <summary>
/// Extension methods for FluentValidation assertions.
/// </summary>
public static class ValidationResultExtensions
{
    /// <summary>
    /// Assert if a validation message exists with specified property name and error code.
    /// Use with nameof() for property names.
    /// </summary>
    public static void ShouldContainValidation(this IEnumerable<ValidationFailure> actual, string propertyName, string errorCode)
    {
        actual.ShouldContain(e => e.FormattedMessagePlaceholderValues.Contains(new KeyValuePair<string, object>("PropertyName", propertyName)) && e.ErrorCode == errorCode,
            $"No validation message exists with property name '{propertyName}' for rule '{errorCode}'");
    }
}
```

### Key Features

| Feature | Description |
|---------|-------------|
| **Mocked `IUnitOfWork`** | Fast tests without database |
| **Mocked `ICurrentUser`** | Authenticated, no roles by default; `SetupUserRoles(...)` narrows them |
| **Validation error code constants** | For asserting specific validation rules |
| **`ShouldContainValidation()` extension** | Assert validation errors using `nameof()` |
| **Stopwatch helpers** | For performance assertions |
| **Culture helpers** | For localization tests |

---

## Step 3: Create TestBase<TContext> (Integration Tests)

This base class **inherits from `ValidatorTestBase`** and adds a real database and a Wolverine host that runs the handler pipeline.

Location: `BuildingBlocks.Tests/TestBase.cs`

```csharp
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;
using BuildingBlocks.Application.Auth;
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using BuildingBlocks.Infrastructure.EfCore;
using BuildingBlocks.Infrastructure.Wolverine;
using FizzWare.NBuilder;
using FluentValidation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Wolverine;
using Wolverine.Runtime;

namespace BuildingBlocks.Tests;

/// <summary>
/// Base class for integration tests. Commands and queries go through the real Wolverine pipeline
/// (transaction, logging, performance, validation) in mediator-only mode: no broker, no message store.
/// One Wolverine host per test class; every test gets its own SQLite in-memory database.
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
        // Not used: everything is registered in TestInitialize
    }

    [TestInitialize]
    public override void TestInitialize()
    {
        // Creates the stopwatch and the per-test mocks
        base.TestInitialize();

        // The caller is authorized for everything unless a test narrows it with SetupUserRoles(...)
        CurrentUserMock.Setup(u => u.HasRole(It.IsAny<string>())).Returns(true);

        _testHost = Hosts.GetOrAdd(GetType(), _ => new Lazy<TestHost>(BuildHost)).Value;

        // SQLite in-memory requires the connection to stay open
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _testHost.Session.Connection = _connection;
        _testHost.Session.CurrentUser = CurrentUserMock.Object;
        _testHost.Session.PublishedIntegrationEvents.Clear();

        // Scope for the test's own seeding and assertions. Every dispatched command runs in its own
        // scope, where TransactionMiddleware really commits or rolls back.
        _scope = _testHost.Host.Services.CreateScope();
        DbContext.Database.EnsureCreated();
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

        builder.Services.AddLogging();

        builder.Services.AddSingleton(session);
        builder.Services.AddScoped<ICurrentUser>(_ => session.CurrentUser);

        builder.Services.AddDbContext<TContext>(options => options.UseSqlite(session.Connection));

        builder.Services.AddScoped<IUnitOfWork, EfCoreUnitOfWork<TContext>>();

        RegisterBoundedContextServices(builder.Services);

        // No broker in tests: integration events handed to the outbox are recorded instead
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

        // Generate and compile every handler up front, so no test pays for code generation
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
            // The handler used its own DbContext; drop what this test's context still tracks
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
        BuilderSetup.DisablePropertyNamingFor<Entity, Guid>(x => x.Id);
    }

    #endregion
}

internal sealed record TestHost(IHost Host, TestSession Session);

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
```

### Key Differences from ValidatorTestBase

| Feature | ValidatorTestBase | TestBase<TContext> |
|---------|------------------|-------------------|
| Database | Mocked | Real SQLite in-memory |
| IUnitOfWork | Mocked | Real implementation |
| Dispatch | None | Wolverine host (mediator-only) with the full pipeline |
| Test isolation | DI scope | Fresh in-memory database per test |
| Use case | Validator unit tests | Handler integration tests |

---

## Available Test Helpers

### From ValidatorTestBase

| Helper | Description |
|--------|-------------|
| `ValidatorFor<T>()` | Returns `IValidator<T>` for direct validator testing |
| `UnitOfWorkMock` | Mocked `IUnitOfWork` for setup |
| `StartStopwatch()` / `StopStopwatch()` | Performance timing |
| `ElapsedSeconds()` / `ElapsedMilliseconds()` | Get timing results |
| `SetCurrentCulture(language)` | Set culture for localization tests |
| `SetupUserRoles(...)` | Set the roles of the mocked `ICurrentUser` |
| `CurrentUserMock` | Mocked `ICurrentUser` for further setup |

### From TestBase<TContext> (inherits ValidatorTestBase)

| Helper | Description |
|--------|-------------|
| `InvokeAsync(command)` / `InvokeAsync(query)` | Dispatches through the Wolverine pipeline, in a scope of its own |
| `GetMessageBus()` | Returns the scope's `IMessageBus` |
| `PublishedIntegrationEvents` | Integration events written to the outbox during the test |
| `Uow` | Returns real `IUnitOfWork` for repository access |
| `DbContext` | Returns the bounded context's `DbContext` |

### FluentValidation Error Codes

```csharp
VALIDATION_NOT_EMPTY_VALIDATOR
VALIDATION_NOT_NULL_VALIDATOR
VALIDATION_EMAIL_VALIDATOR
VALIDATION_PREDICATE_VALIDATOR
VALIDATION_ASYNCPREDICATE_VALIDATOR
VALIDATION_ENUM_VALIDATOR
VALIDATION_MAXLENGTH_VALIDATOR
VALIDATION_GREATERTHAN_VALIDATOR
// ... and more
```

### ShouldContainValidation Extension

```csharp
// For custom error codes (set with .WithErrorCode())
result.Errors.ShouldContainValidation(nameof(CreatePatientRequest.Email), ErrorCode.InvalidEmail.Value);

// For built-in FluentValidation rules (no custom error code)
result.Errors.ShouldContainValidation(nameof(CreatePatientCommand.Patient), VALIDATION_NOT_NULL_VALIDATOR);
```

---

→ Next: [03-validator-tests.md](./03-validator-tests.md)
