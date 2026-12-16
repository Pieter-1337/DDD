using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using BuildingBlocks.Application.Auth;
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.DomainEvents;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Application.Validators;
using BuildingBlocks.Infrastructure.Wolverine;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Wolverine;

namespace BuildingBlocks.Tests.Pipeline;

// Messages, handlers and validators for WolverinePipelineTests. Handlers are public because
// Wolverine generates code that calls them; validators and domain-event handlers stay internal,
// like in the bounded contexts.

public record ThingResult(Guid Id);

public record CreateThing(string Name) : Command<ThingResult>
{
    public bool QueueIntegrationEvent { get; init; }
    public bool ThrowAfterSave { get; init; }
    public bool ThrowValidationAfterSave { get; init; }
}

public record CreateThingAsAdmin(string Name) : Command<ThingResult>;

public record CreateThingWithEvents(string Name) : Command<ThingResult>
{
    public bool ThrowAfterSave { get; init; }
}

public record CreateThingThenDispatch(string Name) : Command<ThingResult>
{
    public bool SwallowNestedFailure { get; init; }
}

public record CreateThingThenQuery(string Name) : Command<bool>
{
    public bool SwallowQueryRejection { get; init; }
}

public record CreateThings(params string[] Names) : OrchestrationCommand<int>
{
    public bool SwallowChildFailures { get; init; }
}

public record ThingExists(string Name) : Query<bool>;

public record DescribeScopes : Query<ScopeDescription>;

public record DescribeScope : Query<int>;

public record ScopeDescription(int OuterUnitOfWork, int NestedUnitOfWork);

public record SlowQuery(int DelayMilliseconds) : Query<bool>;

public record ThingImported(string Name) : IntegrationEventBase;

public class CreateThingHandler(IUnitOfWork uow)
{
    public const string FailingName = "bad";

    public async Task<ThingResult> Handle(CreateThing command, PipelineProbe probe, CancellationToken cancellationToken)
    {
        probe.HandlerUnitsOfWork.Add(RuntimeHelpers.GetHashCode(uow));

        var entity = new TestEntity { Name = command.Name };
        uow.RepositoryFor<TestEntity>().Add(entity);

        if (command.QueueIntegrationEvent)
        {
            uow.QueueIntegrationEvent(new TestIntegrationEvent(Guid.NewGuid(), DateTime.UtcNow));
        }

        await uow.SaveChangesAsync(cancellationToken);

        if (command.ThrowAfterSave || command.Name == FailingName)
        {
            throw new InvalidOperationException("handler failed after saving");
        }

        if (command.ThrowValidationAfterSave)
        {
            throw new ValidationException("handler rejected the command after saving");
        }

        return new ThingResult(entity.Id);
    }
}

public class CreateThingAsAdminHandler(IUnitOfWork uow)
{
    public async Task<ThingResult> Handle(CreateThingAsAdmin command, CancellationToken cancellationToken)
    {
        var entity = new TestEntity { Name = command.Name };
        uow.RepositoryFor<TestEntity>().Add(entity);
        await uow.SaveChangesAsync(cancellationToken);
        return new ThingResult(entity.Id);
    }
}

public class CreateThingWithEventsHandler(IUnitOfWork uow)
{
    public async Task<ThingResult> Handle(CreateThingWithEvents command, CancellationToken cancellationToken)
    {
        var entity = new EventfulEntity();
        entity.Raise(new TestDomainEvent(command.Name));
        uow.RepositoryFor<EventfulEntity>().Add(entity);

        await uow.SaveChangesAsync(cancellationToken);

        if (command.ThrowAfterSave)
        {
            throw new InvalidOperationException("handler failed after saving");
        }

        return new ThingResult(entity.Id);
    }
}

public class CreateThingThenDispatchHandler(IUnitOfWork uow)
{
    public async Task<ThingResult> Handle(CreateThingThenDispatch command, IMessageBus bus, CancellationToken cancellationToken)
    {
        var entity = new TestEntity { Name = command.Name };
        uow.RepositoryFor<TestEntity>().Add(entity);
        await uow.SaveChangesAsync(cancellationToken);

        try
        {
            await bus.InvokeCommandAsync(new CreateThing($"{command.Name}-nested"), cancellationToken);
        }
        catch (InvalidOperationException) when (command.SwallowNestedFailure)
        {
        }

        return new ThingResult(entity.Id);
    }
}

public class CreateThingThenQueryHandler(IUnitOfWork uow)
{
    public async Task<bool> Handle(CreateThingThenQuery command, IMessageBus bus, CancellationToken cancellationToken)
    {
        uow.RepositoryFor<TestEntity>().Add(new TestEntity { Name = command.Name });
        await uow.SaveChangesAsync(cancellationToken);

        try
        {
            return await bus.InvokeQueryAsync(new ThingExists(command.Name), cancellationToken);
        }
        catch (InvalidOperationException) when (command.SwallowQueryRejection)
        {
            return false;
        }
    }
}

public class CreateThingsHandler
{
    public async Task<int> Handle(CreateThings command, IMessageBus bus, CancellationToken cancellationToken)
    {
        var created = 0;

        foreach (var name in command.Names)
        {
            try
            {
                await bus.InvokeCommandAsync(new CreateThing(name), cancellationToken);
                created++;
            }
            catch (InvalidOperationException) when (command.SwallowChildFailures)
            {
            }
        }

        return created;
    }
}

public class ThingExistsHandler(IUnitOfWork uow)
{
    public Task<bool> Handle(ThingExists query, CancellationToken cancellationToken)
        => uow.RepositoryFor<TestEntity>().ExistsAsync(e => e.Name == query.Name, cancellationToken);
}

public class DescribeScopesHandler(IUnitOfWork uow)
{
    public async Task<ScopeDescription> Handle(DescribeScopes query, IMessageBus bus, CancellationToken cancellationToken)
        => new(RuntimeHelpers.GetHashCode(uow), await bus.InvokeQueryAsync(new DescribeScope(), cancellationToken));
}

public class DescribeScopeHandler(IUnitOfWork uow)
{
    public Task<int> Handle(DescribeScope query, CancellationToken cancellationToken) => Task.FromResult(RuntimeHelpers.GetHashCode(uow));
}

public class SlowQueryHandler
{
    public async Task<bool> Handle(SlowQuery query, CancellationToken cancellationToken)
    {
        await Task.Delay(query.DelayMilliseconds, cancellationToken);
        return true;
    }
}

public class ThingImportedHandler
{
    public Task Handle(ThingImported message, IMessageBus bus, CancellationToken cancellationToken)
        => bus.InvokeCommandAsync(new CreateThing(message.Name), cancellationToken);
}

internal class CreateThingValidator : AbstractValidator<CreateThing>
{
    public const string NameRequired = "ERR_TEST_NAME_REQUIRED";
    public const string NameTaken = "ERR_TEST_NAME_TAKEN";

    public CreateThingValidator(IUnitOfWork uow, PipelineProbe probe)
    {
        probe.ValidatorUnitsOfWork.Add(RuntimeHelpers.GetHashCode(uow));

        RuleFor(c => c.Name)
            .NotEmpty().WithErrorCode(NameRequired)
            .MustAsync(async (name, ct) => !await uow.RepositoryFor<TestEntity>().ExistsAsync(e => e.Name == name, ct))
            .WithErrorCode(NameTaken);
    }
}

internal class CreateThingAsAdminValidator : UserValidator<CreateThingAsAdmin>
{
    public const string AdminRole = "Admin";

    public const string NameRequired = "ERR_TEST_ADMIN_NAME_REQUIRED";

    public CreateThingAsAdminValidator(ICurrentUser currentUser) : base(currentUser, new[] { AdminRole })
    {
        RuleFor(c => c.Name).NotEmpty().WithErrorCode(NameRequired);
    }
}

internal class PipelineDomainEventHandler(IUnitOfWork uow, PipelineProbe probe) : IDomainEventHandler<TestDomainEvent>
{
    public const string CascadeSuffix = "-cascade";

    public Task Handle(TestDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        probe.DomainEvents.Add(domainEvent.Name);

        // Same unit of work as the command handler: this row is saved and committed with it.
        uow.RepositoryFor<TestEntity>().Add(new TestEntity { Name = $"from-{domainEvent.Name}" });

        if (!domainEvent.Name.EndsWith(CascadeSuffix, StringComparison.Ordinal))
        {
            var cascading = new EventfulEntity();
            cascading.Raise(new TestDomainEvent(domainEvent.Name + CascadeSuffix));
            uow.RepositoryFor<EventfulEntity>().Add(cascading);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Singleton in the test host; reset before every test.
/// </summary>
public sealed class PipelineProbe
{
    public ConcurrentQueue<string> PublishedIntegrationEvents { get; } = new();
    public ConcurrentQueue<LogEntry> Logs { get; } = new();
    public ConcurrentBag<int> ValidatorUnitsOfWork { get; } = [];
    public ConcurrentBag<int> HandlerUnitsOfWork { get; } = [];
    public List<string> DomainEvents { get; } = [];
    public int Flushes;
    public bool FailFlush;

    public void Reset()
    {
        PublishedIntegrationEvents.Clear();
        Logs.Clear();
        ValidatorUnitsOfWork.Clear();
        HandlerUnitsOfWork.Clear();
        DomainEvents.Clear();
        Flushes = 0;
        FailFlush = false;
    }
}

public sealed record LogEntry(LogLevel Level, string Category, string Message, Exception? Exception);

internal sealed class ProbeEventBus(PipelineProbe probe) : IEventBus
{
    public Task PublishAsync<TEvent>(TEvent @event, CancellationToken ct = default) where TEvent : class, IIntegrationEvent
    {
        probe.PublishedIntegrationEvents.Enqueue(typeof(TEvent).Name);
        return Task.CompletedTask;
    }
}

internal sealed class ProbeCommitStrategy(PipelineProbe probe) : ICommitStrategy
{
    public Task FlushAsync()
    {
        Interlocked.Increment(ref probe.Flushes);
        return probe.FailFlush ? throw new InvalidOperationException("broker unavailable") : Task.CompletedTask;
    }
}

internal sealed class ProbeLoggerProvider(PipelineProbe probe) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new ProbeLogger(categoryName, probe);

    public void Dispose()
    {
    }

    private sealed class ProbeLogger(string category, PipelineProbe probe) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                probe.Logs.Enqueue(new LogEntry(logLevel, category, formatter(state, exception), exception));
            }
        }
    }
}
