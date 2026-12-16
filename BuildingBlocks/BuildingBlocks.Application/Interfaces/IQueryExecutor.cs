namespace BuildingBlocks.Application.Interfaces;

/// <summary>
/// Materialises an <see cref="IQueryable{T}"/> asynchronously without Application referencing EF Core.
/// Use it for queries composed from several <c>RepositoryFor&lt;T&gt;().GetAll()</c> calls (joins across
/// aggregates). All repositories in one composed query must belong to the same DbContext.
/// </summary>
public interface IQueryExecutor
{
    Task<List<T>> ToListAsync<T>(IQueryable<T> query, CancellationToken ct = default);
    Task<T?> FirstOrDefaultAsync<T>(IQueryable<T> query, CancellationToken ct = default);
    Task<int> CountAsync<T>(IQueryable<T> query, CancellationToken ct = default);
    Task<bool> AnyAsync<T>(IQueryable<T> query, CancellationToken ct = default);
}
