using BuildingBlocks.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace BuildingBlocks.Infrastructure.EfCore;

/// <summary>
/// Delegates to EF Core's async operators when the query's provider is an <see cref="IAsyncQueryProvider"/>
/// (EF's own requirement). Queries from other providers (for example in-memory queryables in unit tests) fall back to the synchronous LINQ operator.
/// </summary>
public sealed class EfCoreQueryExecutor : IQueryExecutor
{
    public Task<List<T>> ToListAsync<T>(IQueryable<T> query, CancellationToken ct = default) =>
        query.Provider is IAsyncQueryProvider
            ? EntityFrameworkQueryableExtensions.ToListAsync(query, ct)
            : Task.FromResult(query.ToList());

    public Task<T?> FirstOrDefaultAsync<T>(IQueryable<T> query, CancellationToken ct = default) =>
        query.Provider is IAsyncQueryProvider
            ? EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(query, ct)
            : Task.FromResult(query.FirstOrDefault());

    public Task<int> CountAsync<T>(IQueryable<T> query, CancellationToken ct = default) =>
        query.Provider is IAsyncQueryProvider
            ? EntityFrameworkQueryableExtensions.CountAsync(query, ct)
            : Task.FromResult(query.Count());

    public Task<bool> AnyAsync<T>(IQueryable<T> query, CancellationToken ct = default) =>
        query.Provider is IAsyncQueryProvider
            ? EntityFrameworkQueryableExtensions.AnyAsync(query, ct)
            : Task.FromResult(query.Any());
}
