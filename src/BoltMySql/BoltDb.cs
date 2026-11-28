using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using BoltMySql.Sql;
using MySqlConnector;

namespace BoltMySql
{
    public sealed class BoltDb : IBoltSession, ISqlRunner
    {
        private readonly string _connectionString;
        private readonly BoltOptions _options;

        public BoltDb(string connectionString, BoltOptions? options = null)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new ArgumentException("Connection string cannot be null or empty.", nameof(connectionString));

            _connectionString = connectionString;
            _options = options ?? new BoltOptions();
        }

        private async Task<TResult> WithConnectionAsync<TResult>(Func<IBoltSession, Task<TResult>> action, CancellationToken ct)
        {
            using var conn = new MySqlConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            var session = new BoltSession(conn, null, _options);
            return await action(session).ConfigureAwait(false);
        }

        private async Task WithConnectionAsync(Func<IBoltSession, Task> action, CancellationToken ct)
        {
            using var conn = new MySqlConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            var session = new BoltSession(conn, null, _options);
            await action(session).ConfigureAwait(false);
        }

        public async Task TransactionAsync(Func<IBoltSession, Task> work, CancellationToken ct = default)
        {
            if (work == null)
                throw new ArgumentNullException(nameof(work));

            using var conn = new MySqlConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            try
            {
                var session = new BoltSession(conn, tx, _options);
                await work(session).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                try
                {
                    await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Preserve original exception if rollback fails on a broken connection
                }
                throw;
            }
        }

        public async Task<TResult> TransactionAsync<TResult>(Func<IBoltSession, Task<TResult>> work, CancellationToken ct = default)
        {
            if (work == null)
                throw new ArgumentNullException(nameof(work));

            using var conn = new MySqlConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            try
            {
                var session = new BoltSession(conn, tx, _options);
                var result = await work(session).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return result;
            }
            catch
            {
                try
                {
                    await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Preserve original exception if rollback fails on a broken connection
                }
                throw;
            }
        }

        public Task EnsureTableAsync<T>(CancellationToken ct = default) =>
            WithConnectionAsync(s => s.EnsureTableAsync<T>(ct), ct);

        public Task<long> InsertAsync<T>(T entity, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.InsertAsync(entity, ct), ct);

        public Task<long> UpsertAsync<T>(T entity, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.UpsertAsync(entity, ct), ct);

        Task<List<TRow>> ISqlRunner.QueryAsync<TRow>(SqlFragment sql, Func<DbDataReader, TRow> map, CancellationToken ct) =>
            WithConnectionAsync(s => ((ISqlRunner)s).QueryAsync(sql, map, ct), ct);

        Task<object?> ISqlRunner.ScalarAsync(SqlFragment sql, CancellationToken ct) =>
            WithConnectionAsync(s => ((ISqlRunner)s).ScalarAsync(sql, ct), ct);

        public Task<int> InsertManyAsync<T>(IEnumerable<T> entities, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.InsertManyAsync(entities, ct), ct);

        public Task<T?> FindAsync<T>(object id, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.FindAsync<T>(id, ct), ct);

        public Task<T?> FirstOrDefaultAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.FirstOrDefaultAsync(where, ct), ct);

        public Task<List<T>> GetAsync<T>(
            Expression<Func<T, bool>>? where = null,
            Expression<Func<T, object>>? orderBy = null,
            bool descending = false,
            int? page = null,
            int? pageSize = null,
            CancellationToken ct = default) =>
            WithConnectionAsync(s => s.GetAsync(where, orderBy, descending, page, pageSize, ct), ct);

        public Task<PagedResult<T>> GetPageAsync<T>(
            int page,
            int pageSize,
            Expression<Func<T, bool>>? where = null,
            Expression<Func<T, object>>? orderBy = null,
            bool descending = false,
            CancellationToken ct = default) =>
            WithConnectionAsync(s => s.GetPageAsync(page, pageSize, where, orderBy, descending, ct), ct);

        public Task<long> CountAsync<T>(Expression<Func<T, bool>>? where = null, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.CountAsync(where, ct), ct);

        public Task<bool> ExistsAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.ExistsAsync(where, ct), ct);

        public Task<decimal> SumAsync<T>(Expression<Func<T, decimal>> selector, Expression<Func<T, bool>>? where = null, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.SumAsync(selector, where, ct), ct);

        public Task<int> UpdateAsync<T>(T entity, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.UpdateAsync(entity, ct), ct);

        public Task<int> PatchAsync<T>(Expression<Func<T, bool>> where, Action<PatchBuilder<T>> set, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.PatchAsync(where, set, ct), ct);

        public Task<int> DeleteAsync<T>(object id, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.DeleteAsync<T>(id, ct), ct);

        public Task<int> DeleteWhereAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.DeleteWhereAsync(where, ct), ct);

        public Task<List<T>> RawQueryAsync<T>(string sql, object? parameters = null, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.RawQueryAsync<T>(sql, parameters, ct), ct);

        public Task<int> RawExecuteAsync(string sql, object? parameters = null, CancellationToken ct = default) =>
            WithConnectionAsync(s => s.RawExecuteAsync(sql, parameters, ct), ct);
    }
}
