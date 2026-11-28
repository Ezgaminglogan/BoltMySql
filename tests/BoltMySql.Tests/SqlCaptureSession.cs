using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using BoltMySql.Sql;

namespace BoltMySql.Tests;

/// <summary>Records SQL from fluent queries; returns <see cref="NextScalar"/> / <see cref="Rows"/> instead of hitting a database.</summary>
internal sealed class SqlCaptureSession : IBoltSession, ISqlRunner
{
    public List<SqlFragment> Executed { get; } = new();
    public string LastSql => Executed[^1].Sql;
    public IReadOnlyList<SqlParam> LastParams => Executed[^1].Parameters;
    public object? NextScalar { get; set; }
    public DataTable? Rows { get; set; }
    /// <summary>One table per query, in order; falls back to <see cref="Rows"/> when empty.</summary>
    public Queue<DataTable> Results { get; } = new();

    public Task<List<TRow>> QueryAsync<TRow>(SqlFragment sql, Func<DbDataReader, TRow> map, CancellationToken ct)
    {
        Executed.Add(sql);
        var list = new List<TRow>();
        var table = Results.Count > 0 ? Results.Dequeue() : Rows;
        if (table != null)
        {
            using var reader = table.CreateDataReader();
            while (reader.Read())
                list.Add(map(reader));
        }
        return Task.FromResult(list);
    }

    public Task<object?> ScalarAsync(SqlFragment sql, CancellationToken ct)
    {
        Executed.Add(sql);
        return Task.FromResult(NextScalar);
    }

    public Task EnsureTableAsync<T>(CancellationToken ct = default) => throw new NotImplementedException();
    public Task<long> InsertAsync<T>(T entity, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<long> UpsertAsync<T>(T entity, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<int> InsertManyAsync<T>(IEnumerable<T> entities, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<T?> FindAsync<T>(object id, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<T?> FirstOrDefaultAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<List<T>> GetAsync<T>(Expression<Func<T, bool>>? where = null, Expression<Func<T, object>>? orderBy = null, bool descending = false, int? page = null, int? pageSize = null, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<PagedResult<T>> GetPageAsync<T>(int page, int pageSize, Expression<Func<T, bool>>? where = null, Expression<Func<T, object>>? orderBy = null, bool descending = false, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<long> CountAsync<T>(Expression<Func<T, bool>>? where = null, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<bool> ExistsAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<decimal> SumAsync<T>(Expression<Func<T, decimal>> selector, Expression<Func<T, bool>>? where = null, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<int> UpdateAsync<T>(T entity, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<int> PatchAsync<T>(Expression<Func<T, bool>> where, Action<PatchBuilder<T>> set, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<int> DeleteAsync<T>(object id, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<int> DeleteWhereAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<List<T>> RawQueryAsync<T>(string sql, object? parameters = null, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<int> RawExecuteAsync(string sql, object? parameters = null, CancellationToken ct = default) => throw new NotImplementedException();
}
