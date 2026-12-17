using System.Data.Common;
using BuildingBlocks.Application.Interfaces;
using BuildingBlocks.Domain;
using BuildingBlocks.Infrastructure.EfCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shouldly;

namespace BuildingBlocks.Tests;

/// <summary>
/// IQueryExecutor: a query composed from two repositories of one DbContext (a join) is materialised
/// asynchronously on SQLite, and plain in-memory queryables fall back to the synchronous operators.
/// </summary>
[TestClass]
public class QueryExecutorTests
{
    private SqliteConnection _connection = null!;
    private QueryContext _context = null!;
    private EfCoreUnitOfWork<QueryContext> _uow = null!;
    private readonly IQueryExecutor _executor = new EfCoreQueryExecutor();

    [TestInitialize]
    public void TestInitialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _context = new QueryContext(new DbContextOptionsBuilder<QueryContext>().UseSqlite(_connection).Options);
        _context.Database.EnsureCreated();
        _uow = new EfCoreUnitOfWork<QueryContext>(_context);

        _uow.RepositoryFor<ItemA>().Add(new ItemA { Name = "Lasagne" });
        _uow.RepositoryFor<ItemA>().Add(new ItemA { Name = "Soup" });
        _uow.RepositoryFor<ItemB>().Add(new ItemB { Name = "Lasagne" });
        _uow.RepositoryFor<ItemB>().Add(new ItemB { Name = "Lasagne" });
        _uow.RepositoryFor<ItemB>().Add(new ItemB { Name = "Unrelated" });
        _context.SaveChanges();
    }

    [TestCleanup]
    public void TestCleanup()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private IQueryable<string> JoinedQuery() =>
        from a in _uow.RepositoryFor<ItemA>().GetAll()
        join b in _uow.RepositoryFor<ItemB>().GetAll() on a.Name equals b.Name
        orderby a.Name
        select a.Name;

    [TestMethod]
    public async Task ToListAsync_Should_MaterialiseJoinAcrossTwoEntitiesOfOneContext()
    {
        var result = await _executor.ToListAsync(JoinedQuery());

        result.ShouldBe(["Lasagne", "Lasagne"]);
    }

    [TestMethod]
    public async Task FirstOrDefaultCountAny_Should_RunOnJoinedQuery()
    {
        (await _executor.FirstOrDefaultAsync(JoinedQuery())).ShouldBe("Lasagne");
        (await _executor.CountAsync(JoinedQuery())).ShouldBe(2);
        (await _executor.AnyAsync(JoinedQuery())).ShouldBeTrue();
        (await _executor.AnyAsync(JoinedQuery().Where(n => n == "Soup"))).ShouldBeFalse();
        (await _executor.FirstOrDefaultAsync(JoinedQuery().Where(n => n == "Soup"))).ShouldBeNull();
    }

    [TestMethod]
    public async Task EfQuery_Should_PassCancellationTokenToEveryOperator()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => _executor.ToListAsync(JoinedQuery(), cts.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => _executor.FirstOrDefaultAsync(JoinedQuery(), cts.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => _executor.CountAsync(JoinedQuery(), cts.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => _executor.AnyAsync(JoinedQuery(), cts.Token));
    }

    [TestMethod]
    public async Task EfQuery_Should_ExecuteReaderAsynchronously()
    {
        var interceptor = new ReaderRecorder();
        await using var context = new QueryContext(
            new DbContextOptionsBuilder<QueryContext>().UseSqlite(_connection).AddInterceptors(interceptor).Options);

        await _executor.ToListAsync(context.ItemAs.Where(i => i.Name == "Soup"));

        interceptor.AsyncCalls.ShouldBe(1);
        interceptor.SyncCalls.ShouldBe(0);
    }

    [TestMethod]
    public async Task InMemoryQueryable_Should_FallBackToSynchronousOperators()
    {
        IQueryable<int> query = new[] { 3, 1, 2 }.AsQueryable();
        query.ShouldNotBeAssignableTo<IAsyncEnumerable<int>>();

        (await _executor.ToListAsync(query.OrderBy(i => i))).ShouldBe([1, 2, 3]);
        (await _executor.FirstOrDefaultAsync(query.Where(i => i > 5))).ShouldBe(0);
        (await _executor.CountAsync(query)).ShouldBe(3);
        (await _executor.AnyAsync(query.Where(i => i > 2))).ShouldBeTrue();
        (await _executor.AnyAsync(query.Where(i => i > 5))).ShouldBeFalse();
    }

    private sealed class ReaderRecorder : DbCommandInterceptor
    {
        public int AsyncCalls { get; private set; }
        public int SyncCalls { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            AsyncCalls++;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            SyncCalls++;
            return base.ReaderExecuting(command, eventData, result);
        }
    }

    private sealed class QueryContext(DbContextOptions<QueryContext> options) : DbContext(options)
    {
        public DbSet<ItemA> ItemAs => Set<ItemA>();
        public DbSet<ItemB> ItemBs => Set<ItemB>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ItemA>().Ignore(e => e.DomainEvents);
            modelBuilder.Entity<ItemB>().Ignore(e => e.DomainEvents);
        }
    }

    private sealed class ItemA : Entity
    {
        public string Name { get; set; } = string.Empty;
    }

    private sealed class ItemB : Entity
    {
        public string Name { get; set; } = string.Empty;
    }
}
