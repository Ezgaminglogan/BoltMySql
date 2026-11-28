using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;

namespace BoltMySql
{
    public interface IBoltSession
    {
        // Schema (additive-only: creates missing table, adds missing columns/indexes, never drops)
        Task EnsureTableAsync<T>(CancellationToken ct = default);

        // Create
        Task<long> InsertAsync<T>(T entity, CancellationToken ct = default);
        /// <summary>Insert, or update every non-key column when the key/unique index already exists. Returns the id like <see cref="InsertAsync{T}"/>.</summary>
        Task<long> UpsertAsync<T>(T entity, CancellationToken ct = default);
        Task<int> InsertManyAsync<T>(IEnumerable<T> entities, CancellationToken ct = default);

        // Read
        Task<T?> FindAsync<T>(object id, CancellationToken ct = default);
        Task<T?> FirstOrDefaultAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default);
        Task<List<T>> GetAsync<T>(
            Expression<Func<T, bool>>? where = null,
            Expression<Func<T, object>>? orderBy = null,
            bool descending = false,
            int? page = null,
            int? pageSize = null,
            CancellationToken ct = default);
        Task<PagedResult<T>> GetPageAsync<T>(
            int page,
            int pageSize,
            Expression<Func<T, bool>>? where = null,
            Expression<Func<T, object>>? orderBy = null,
            bool descending = false,
            CancellationToken ct = default);

        // Aggregates
        Task<long> CountAsync<T>(Expression<Func<T, bool>>? where = null, CancellationToken ct = default);
        Task<bool> ExistsAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default);
        Task<decimal> SumAsync<T>(Expression<Func<T, decimal>> selector, Expression<Func<T, bool>>? where = null, CancellationToken ct = default);

        // Update
        Task<int> UpdateAsync<T>(T entity, CancellationToken ct = default);
        Task<int> PatchAsync<T>(
            Expression<Func<T, bool>> where,
            Action<PatchBuilder<T>> set,
            CancellationToken ct = default);

        // Delete
        Task<int> DeleteAsync<T>(object id, CancellationToken ct = default);
        Task<int> DeleteWhereAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default);

        // Safe parameterized escape hatch (for rare multi-table reports)
        Task<List<T>> RawQueryAsync<T>(string sql, object? parameters = null, CancellationToken ct = default);
        Task<int> RawExecuteAsync(string sql, object? parameters = null, CancellationToken ct = default);
    }
}
