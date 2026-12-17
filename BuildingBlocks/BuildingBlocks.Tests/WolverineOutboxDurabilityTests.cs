using BuildingBlocks.Application;
using BuildingBlocks.Application.Cqrs;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Application.Mediation;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using BuildingBlocks.Infrastructure.EfCore;
using BuildingBlocks.Infrastructure.Wolverine;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace BuildingBlocks.Tests;

/// <summary>
/// Proves the outbox is durable with the real host wiring (AddWolverineEventBus) on SQL Server:
/// an integration event queued by a command is a row in wolverine_outgoing_envelopes inside the
/// command's own transaction, before the commit, and is gone again when the command rolls back.
/// Needs SQL Server LocalDB; the broker is stubbed (no RabbitMQ). Inconclusive when LocalDB is missing.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class WolverineOutboxDurabilityTests
{
    internal const string Schema = "wolverine_outbox_tests";
    private const string Server = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=True;Connect Timeout=15";

    private static readonly string DatabaseName = $"DddOutboxTests_{Guid.NewGuid():N}";
    private static string ConnectionString => $"{Server};Database={DatabaseName}";

    private static IHost? _host;
    private static string? _unavailable;

    [ClassInitialize]
    public static async Task ClassInitialize(TestContext _)
    {
        try
        {
            await ExecuteOnMasterAsync($"CREATE DATABASE [{DatabaseName}]");
        }
        catch (Exception ex) when (ex is SqlException or PlatformNotSupportedException or InvalidOperationException)
        {
            _unavailable = $"SQL Server LocalDB is not available: {ex.Message}";
            return;
        }

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MessageBroker"] = BrokerNames.RabbitMq,
            ["ConnectionStrings:messaging"] = "amqp://guest:guest@localhost:5672"
        });

        builder.Services.AddLogging();
        builder.Services.AddSingleton<OutboxProbe>();
        builder.Services.AddDbContext<OutboxTestDbContext>(options => options.UseSqlServer(ConnectionString));
        builder.Services.AddScoped<IUnitOfWork, EfCoreUnitOfWork<OutboxTestDbContext>>();
        builder.Services.AddBoundedContext(typeof(WolverineOutboxDurabilityTests).Assembly);
        builder.Services.AddDefaultPipelineBehaviors();

        // The production wiring, with the broker connection replaced by Wolverine's stub transport.
        builder.AddWolverineEventBus<OutboxTestDbContext>(ConnectionString, Schema,
            opts => opts.ApplicationAssembly = typeof(WolverineOutboxDurabilityTests).Assembly);
        builder.Services.DisableAllExternalWolverineTransports();

        _host = builder.Build();
        await _host.StartAsync();

        await using var scope = _host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OutboxTestDbContext>().Database.ExecuteSqlRawAsync(
            "CREATE TABLE OutboxThings (Id uniqueidentifier NOT NULL PRIMARY KEY, Name nvarchar(100) NOT NULL)");
    }

    [ClassCleanup]
    public static async Task ClassCleanup()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        if (_unavailable is null)
        {
            SqlConnection.ClearAllPools();
            await ExecuteOnMasterAsync($"ALTER DATABASE [{DatabaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{DatabaseName}]");
        }
    }

    [TestInitialize]
    public void SkipWithoutLocalDb()
    {
        if (_unavailable is not null)
        {
            Assert.Inconclusive(_unavailable);
        }
    }

    [TestMethod]
    public async Task OutgoingEnvelope_Should_BeARowInTheCommandsTransaction_BeforeTheCommit()
    {
        var name = $"committed-{Guid.NewGuid():N}";

        await InvokeAsync(new QueueOutboxEvent(name));

        Probe.EnvelopeRowsAddedInsideTheTransaction[name].ShouldBe(1);
        (await ThingExistsAsync(name)).ShouldBeTrue();
    }

    [TestMethod]
    public async Task OutgoingEnvelope_Should_Disappear_WhenTheCommandRollsBack()
    {
        var name = $"rolled-back-{Guid.NewGuid():N}";
        var before = await CountOutgoingEnvelopesAsync();

        await Should.ThrowAsync<InvalidOperationException>(async () => await InvokeAsync(new QueueOutboxEvent(name) { Fail = true }));

        Probe.EnvelopeRowsAddedInsideTheTransaction[name].ShouldBe(1);
        (await ThingExistsAsync(name)).ShouldBeFalse();
        (await CountOutgoingEnvelopesAsync()).ShouldBeLessThanOrEqualTo(before);
    }

    private static OutboxProbe Probe => _host!.Services.GetRequiredService<OutboxProbe>();

    private static async Task InvokeAsync(QueueOutboxEvent command)
    {
        await using var scope = _host!.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMediator>().Send(command);
    }

    private static async Task<bool> ThingExistsAsync(string name)
    {
        await using var scope = _host!.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OutboxTestDbContext>().Things.AnyAsync(t => t.Name == name);
    }

    private static async Task<int> CountOutgoingEnvelopesAsync()
    {
        await using var scope = _host!.Services.CreateAsyncScope();
        return await OutboxTestDbContext.CountOutgoingEnvelopesAsync(scope.ServiceProvider.GetRequiredService<OutboxTestDbContext>(), default);
    }

    private static async Task ExecuteOnMasterAsync(string sql)
    {
        await using var connection = new SqlConnection($"{Server};Database=master");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}

public record QueueOutboxEvent(string Name) : Command<bool>
{
    public bool Fail { get; init; }
}

public record OutboxThingCreated(string Name) : IntegrationEventBase;

public class QueueOutboxEventHandler(IUnitOfWork uow, OutboxTestDbContext dbContext, OutboxProbe probe)
    : IRequestHandler<QueueOutboxEvent, bool>
{
    public async Task<bool> Handle(QueueOutboxEvent command, CancellationToken cancellationToken)
    {
        // Same DbContext, same connection, same open transaction as the save below.
        var before = await OutboxTestDbContext.CountOutgoingEnvelopesAsync(dbContext, cancellationToken);

        uow.RepositoryFor<OutboxThing>().Add(new OutboxThing { Name = command.Name });
        uow.QueueIntegrationEvent(new OutboxThingCreated(command.Name));
        await uow.SaveChangesAsync(cancellationToken);

        probe.EnvelopeRowsAddedInsideTheTransaction[command.Name] =
            await OutboxTestDbContext.CountOutgoingEnvelopesAsync(dbContext, cancellationToken) - before;

        return command.Fail ? throw new InvalidOperationException("handler failed after saving") : true;
    }
}

public sealed class OutboxProbe
{
    public Dictionary<string, int> EnvelopeRowsAddedInsideTheTransaction { get; } = [];
}

public class OutboxThing : Entity
{
    public string Name { get; set; } = string.Empty;
}

public class OutboxTestDbContext(DbContextOptions<OutboxTestDbContext> options) : DbContext(options)
{
    public DbSet<OutboxThing> Things => Set<OutboxThing>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OutboxThing>(entity =>
        {
            entity.ToTable("OutboxThings");
            entity.HasKey(e => e.Id);
            entity.Ignore(e => e.DomainEvents);
        });

        modelBuilder.MapWolverineEnvelopeStorage(WolverineOutboxDurabilityTests.Schema);
    }

    public static Task<int> CountOutgoingEnvelopesAsync(OutboxTestDbContext dbContext, CancellationToken cancellationToken)
        => dbContext.Database
            .SqlQueryRaw<int>($"SELECT COUNT(*) AS [Value] FROM {WolverineOutboxDurabilityTests.Schema}.wolverine_outgoing_envelopes")
            .SingleAsync(cancellationToken);
}
