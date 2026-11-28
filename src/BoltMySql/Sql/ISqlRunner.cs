using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace BoltMySql.Sql
{
    /// <summary>Executes already-built, fully parameterized SQL for the fluent query builders.</summary>
    internal interface ISqlRunner
    {
        Task<List<TRow>> QueryAsync<TRow>(SqlFragment sql, Func<DbDataReader, TRow> map, CancellationToken ct);
        Task<object?> ScalarAsync(SqlFragment sql, CancellationToken ct);
    }
}
