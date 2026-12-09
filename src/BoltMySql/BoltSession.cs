using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BoltMySql.Mapping;
using BoltMySql.Sql;
using MySqlConnector;

namespace BoltMySql
{
    internal sealed class BoltSession : IBoltSession, ISqlRunner
    {
        private readonly MySqlConnection _connection;
        private readonly MySqlTransaction? _transaction;
        private readonly BoltOptions _options;

        public BoltSession(MySqlConnection connection, MySqlTransaction? transaction, BoltOptions options)
        {
            _connection = connection;
            _transaction = transaction;
            _options = options;
        }

        public async Task EnsureTableAsync<T>(CancellationToken ct = default)
        {
            var map = EntityMap.For<T>();

            // 1. Create table if missing (includes primary key & indexes)
            var createSql = SchemaBuilder.BuildCreateTableSql(map);
            await ExecuteNonQueryInternalAsync(createSql, Array.Empty<SqlParam>(), ct).ConfigureAwait(false);

            // 2. Discover existing columns and add any missing ones (strictly additive)
            var existingColumns = await QuerySingleStringColumnAsync(
                "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @p0",
                map.TableName,
                ct).ConfigureAwait(false);

            var addColStatements = SchemaBuilder.BuildAddMissingColumnsSql(map, existingColumns);
            foreach (var stmt in addColStatements)
            {
                await ExecuteNonQueryInternalAsync(stmt, Array.Empty<SqlParam>(), ct).ConfigureAwait(false);
            }

            // 3. Discover existing indexes and add any missing ones (strictly additive)
            if (map.Indexes.Count > 0)
            {
                var existingIndexes = await QuerySingleStringColumnAsync(
                    "SELECT DISTINCT INDEX_NAME FROM INFORMATION_SCHEMA.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @p0",
                    map.TableName,
                    ct).ConfigureAwait(false);

                var addIndexStatements = SchemaBuilder.BuildCreateMissingIndexesSql(map, existingIndexes);
                foreach (var stmt in addIndexStatements)
                {
                    await ExecuteNonQueryInternalAsync(stmt, Array.Empty<SqlParam>(), ct).ConfigureAwait(false);
                }
            }

            // 4. Add missing [ForeignKey] constraints (strictly additive, never cascades)
            if (map.ForeignKeys.Count > 0)
            {
                foreach (var fk in map.ForeignKeys)
                {
                    var principal = EntityMap.For(fk.References!);
                    var found = await QuerySingleStringColumnAsync(
                        "SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @p0",
                        principal.TableName,
                        ct).ConfigureAwait(false);
                    if (found.Count == 0)
                        throw new InvalidOperationException(
                            $"Call EnsureTableAsync<{principal.EntityType.Name}>() before EnsureTableAsync<{typeof(T).Name}>(): " +
                            $"'{typeof(T).Name}.{fk.PropertyName}' references table '{principal.TableName}', which does not exist yet.");
                }

                var existingConstraints = await QuerySingleStringColumnAsync(
                    "SELECT CONSTRAINT_NAME FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @p0 AND CONSTRAINT_TYPE = 'FOREIGN KEY'",
                    map.TableName,
                    ct).ConfigureAwait(false);

                foreach (var stmt in SchemaBuilder.BuildAddMissingForeignKeysSql(map, existingConstraints))
                {
                    await ExecuteNonQueryInternalAsync(stmt, Array.Empty<SqlParam>(), ct).ConfigureAwait(false);
                }
            }
        }

        public Task<long> InsertAsync<T>(T entity, CancellationToken ct = default)
        {
            var fragment = SqlBuilder.BuildInsert(entity, out var hasAutoInc);
            return ExecuteInsertAsync(entity, fragment, hasAutoInc, ct);
        }

        public Task<long> UpsertAsync<T>(T entity, CancellationToken ct = default)
        {
            var fragment = SqlBuilder.BuildUpsert(entity, out var hasAutoInc);
            return ExecuteInsertAsync(entity, fragment, hasAutoInc, ct);
        }

        private async Task<long> ExecuteInsertAsync<T>(T entity, SqlFragment fragment, bool hasAutoInc, CancellationToken ct)
        {
            using var cmd = CreateCommand(fragment.Sql, fragment.Parameters);
            var sw = StartTimer();
            var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            LogIfNeeded(fragment.Sql, sw);

            if (!hasAutoInc)
                return affected;

            var id = cmd.LastInsertedId;
            CompiledMapper<T>.KeySetter?.Invoke(entity, id);
            return id;
        }

        public async Task<int> InsertManyAsync<T>(IEnumerable<T> entities, CancellationToken ct = default)
        {
            if (entities == null)
                throw new ArgumentNullException(nameof(entities));

            var batchSize = _options.InsertBatchSize > 0 ? _options.InsertBatchSize : 200;
            var batch = new List<T>(batchSize);
            var totalAffected = 0;

            foreach (var entity in entities)
            {
                batch.Add(entity);
                if (batch.Count >= batchSize)
                {
                    var frag = SqlBuilder.BuildInsertBatch(batch);
                    totalAffected += await ExecuteNonQueryInternalAsync(frag.Sql, frag.Parameters, ct).ConfigureAwait(false);
                    batch.Clear();
                }
            }

            if (batch.Count > 0)
            {
                var frag = SqlBuilder.BuildInsertBatch(batch);
                totalAffected += await ExecuteNonQueryInternalAsync(frag.Sql, frag.Parameters, ct).ConfigureAwait(false);
            }

            return totalAffected;
        }

        public async Task<T?> FindAsync<T>(object id, CancellationToken ct = default)
        {
            var frag = SqlBuilder.BuildFind<T>(id);
            return await QueryFirstOrDefaultInternalAsync<T>(frag.Sql, frag.Parameters, CompiledMapper<T>.SelectOrdinals, ct).ConfigureAwait(false);
        }

        public async Task<T?> FirstOrDefaultAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default)
        {
            var frag = SqlBuilder.BuildFirstOrDefault(where);
            return await QueryFirstOrDefaultInternalAsync<T>(frag.Sql, frag.Parameters, CompiledMapper<T>.SelectOrdinals, ct).ConfigureAwait(false);
        }

        public async Task<List<T>> GetAsync<T>(
            Expression<Func<T, bool>>? where = null,
            Expression<Func<T, object>>? orderBy = null,
            bool descending = false,
            int? page = null,
            int? pageSize = null,
            CancellationToken ct = default)
        {
            var frag = SqlBuilder.BuildSelect(where, orderBy, descending, page, pageSize);
            return await QueryListInternalAsync<T>(frag.Sql, frag.Parameters, CompiledMapper<T>.SelectOrdinals, ct).ConfigureAwait(false);
        }

        public async Task<PagedResult<T>> GetPageAsync<T>(
            int page,
            int pageSize,
            Expression<Func<T, bool>>? where = null,
            Expression<Func<T, object>>? orderBy = null,
            bool descending = false,
            CancellationToken ct = default)
        {
            if (page < 1)
                throw new ArgumentOutOfRangeException(nameof(page), "Page number must be >= 1.");
            if (pageSize < 1)
                throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be >= 1.");

            var totalCount = await CountAsync(where, ct).ConfigureAwait(false);
            if (totalCount == 0)
                return new PagedResult<T>(Array.Empty<T>(), 0, page, pageSize);

            var items = await GetAsync(where, orderBy, descending, page, pageSize, ct).ConfigureAwait(false);
            return new PagedResult<T>(items, totalCount, page, pageSize);
        }

        public async Task<long> CountAsync<T>(Expression<Func<T, bool>>? where = null, CancellationToken ct = default)
        {
            var frag = SqlBuilder.BuildCount(where);
            var scalar = await ExecuteScalarInternalAsync(frag.Sql, frag.Parameters, ct).ConfigureAwait(false);
            return scalar == null || scalar is DBNull ? 0L : Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
        }

        public async Task<bool> ExistsAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default)
        {
            var frag = SqlBuilder.BuildExists(where);
            var scalar = await ExecuteScalarInternalAsync(frag.Sql, frag.Parameters, ct).ConfigureAwait(false);
            return scalar != null && !(scalar is DBNull);
        }

        public async Task<decimal> SumAsync<T>(
            Expression<Func<T, decimal>> selector,
            Expression<Func<T, bool>>? where = null,
            CancellationToken ct = default)
        {
            var frag = SqlBuilder.BuildSum(selector, where);
            var scalar = await ExecuteScalarInternalAsync(frag.Sql, frag.Parameters, ct).ConfigureAwait(false);
            return scalar == null || scalar is DBNull ? 0m : Convert.ToDecimal(scalar, CultureInfo.InvariantCulture);
        }

        public async Task<int> UpdateAsync<T>(T entity, CancellationToken ct = default)
        {
            var frag = SqlBuilder.BuildUpdate(entity);
            return await ExecuteNonQueryInternalAsync(frag.Sql, frag.Parameters, ct).ConfigureAwait(false);
        }

        public async Task<int> PatchAsync<T>(
            Expression<Func<T, bool>> where,
            Action<PatchBuilder<T>> set,
            CancellationToken ct = default)
        {
            if (set == null)
                throw new ArgumentNullException(nameof(set));

            var builder = new PatchBuilder<T>();
            set(builder);
            var frag = SqlBuilder.BuildPatch(where, builder);
            return await ExecuteNonQueryInternalAsync(frag.Sql, frag.Parameters, ct).ConfigureAwait(false);
        }

        public async Task<int> DeleteAsync<T>(object id, CancellationToken ct = default)
        {
            var frag = SqlBuilder.BuildDeleteById<T>(id);
            return await ExecuteNonQueryInternalAsync(frag.Sql, frag.Parameters, ct).ConfigureAwait(false);
        }

        public async Task<int> DeleteWhereAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default)
        {
            var frag = SqlBuilder.BuildDeleteWhere(where);
            return await ExecuteNonQueryInternalAsync(frag.Sql, frag.Parameters, ct).ConfigureAwait(false);
        }

        public async Task<List<T>> RawQueryAsync<T>(string sql, object? parameters = null, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(sql))
                throw new ArgumentException("SQL cannot be null or empty.", nameof(sql));

            var paramList = ExtractRawParameters(parameters);
            if (TypeMap.IsScalarType(typeof(T)))
                return await QueryScalarListInternalAsync<T>(sql, paramList, ct).ConfigureAwait(false);

            return await QueryListInternalAsync<T>(sql, paramList, null, ct).ConfigureAwait(false);
        }

        public async Task<int> RawExecuteAsync(string sql, object? parameters = null, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(sql))
                throw new ArgumentException("SQL cannot be null or empty.", nameof(sql));

            var paramList = ExtractRawParameters(parameters);
            return await ExecuteNonQueryInternalAsync(sql, paramList, ct).ConfigureAwait(false);
        }

        async Task<List<TRow>> ISqlRunner.QueryAsync<TRow>(SqlFragment sql, Func<DbDataReader, TRow> map, CancellationToken ct)
        {
            using var cmd = CreateCommand(sql.Sql, sql.Parameters);
            var sw = StartTimer();
            var list = new List<TRow>();
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                list.Add(map(reader));
            LogIfNeeded(sql.Sql, sw);
            return list;
        }

        Task<object?> ISqlRunner.ScalarAsync(SqlFragment sql, CancellationToken ct) =>
            ExecuteScalarInternalAsync(sql.Sql, sql.Parameters, ct);

        private MySqlCommand CreateCommand(string sql, IReadOnlyList<SqlParam> parameters)
        {
            var cmd = _connection.CreateCommand();
            cmd.Transaction = _transaction;
            cmd.CommandText = sql;
            cmd.CommandTimeout = _options.CommandTimeoutSeconds;

            for (var i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                cmd.Parameters.AddWithValue(p.Name, p.Value ?? DBNull.Value);
            }

            return cmd;
        }

        private Stopwatch? StartTimer() => _options.Logger != null ? Stopwatch.StartNew() : null;

        private void LogIfNeeded(string sql, Stopwatch? sw)
        {
            if (sw == null || _options.Logger == null)
                return;

            sw.Stop();
            if (_options.SlowQueryThresholdMs <= 0 || sw.ElapsedMilliseconds >= _options.SlowQueryThresholdMs)
            {
                _options.Logger($"[BoltMySql] ({sw.ElapsedMilliseconds}ms) {sql}");
            }
        }

        private async Task<int> ExecuteNonQueryInternalAsync(string sql, IReadOnlyList<SqlParam> parameters, CancellationToken ct)
        {
            using var cmd = CreateCommand(sql, parameters);
            var sw = StartTimer();
            var result = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            LogIfNeeded(sql, sw);
            return result;
        }

        private async Task<object?> ExecuteScalarInternalAsync(string sql, IReadOnlyList<SqlParam> parameters, CancellationToken ct)
        {
            using var cmd = CreateCommand(sql, parameters);
            var sw = StartTimer();
            var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            LogIfNeeded(sql, sw);
            return result;
        }

        // ordinals: null for caller-written SQL (match columns by name); SelectOrdinals for SQL built from the entity map.
        private async Task<T?> QueryFirstOrDefaultInternalAsync<T>(string sql, IReadOnlyList<SqlParam> parameters, int[]? ordinals, CancellationToken ct)
        {
            using var cmd = CreateCommand(sql, parameters);
            var sw = StartTimer();
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            T? item = default;
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                ordinals ??= CompiledMapper<T>.ResolveOrdinals(reader);
                item = CompiledMapper<T>.Choose(reader, ordinals)(reader, ordinals);
            }
            LogIfNeeded(sql, sw);
            return item;
        }

        private async Task<List<T>> QueryListInternalAsync<T>(string sql, IReadOnlyList<SqlParam> parameters, int[]? ordinals, CancellationToken ct)
        {
            using var cmd = CreateCommand(sql, parameters);
            var sw = StartTimer();
            var list = new List<T>();
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                ordinals ??= CompiledMapper<T>.ResolveOrdinals(reader);
                var mapper = CompiledMapper<T>.Choose(reader, ordinals);
                do
                {
                    list.Add(mapper(reader, ordinals));
                }
                while (await reader.ReadAsync(ct).ConfigureAwait(false));
            }
            LogIfNeeded(sql, sw);
            return list;
        }

        private async Task<List<T>> QueryScalarListInternalAsync<T>(string sql, IReadOnlyList<SqlParam> parameters, CancellationToken ct)
        {
            using var cmd = CreateCommand(sql, parameters);
            var sw = StartTimer();
            var list = new List<T>();
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                list.Add(DataReaderHelpers.ReadScalar<T>(reader, 0));
            }
            LogIfNeeded(sql, sw);
            return list;
        }

        private async Task<List<string>> QuerySingleStringColumnAsync(string sql, string paramValue, CancellationToken ct)
        {
            var parameters = new[] { new SqlParam("@p0", paramValue) };
            using var cmd = CreateCommand(sql, parameters);
            var results = new List<string>();
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (!reader.IsDBNull(0))
                    results.Add(reader.GetString(0));
            }
            return results;
        }

        internal static List<SqlParam> ExtractRawParameters(object? parameters)
        {
            var list = new List<SqlParam>();
            if (parameters == null)
                return list;

            if (parameters is IEnumerable<KeyValuePair<string, object?>> dict)
            {
                foreach (var kv in dict)
                {
                    var name = kv.Key.StartsWith("@", StringComparison.Ordinal) ? kv.Key : "@" + kv.Key;
                    list.Add(new SqlParam(name, TypeMap.ToDbValue(kv.Value)));
                }
                return list;
            }

            var props = parameters.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
            foreach (var prop in props)
            {
                if (!prop.CanRead || prop.GetIndexParameters().Length > 0)
                    continue;

                var val = prop.GetValue(parameters);
                list.Add(new SqlParam("@" + prop.Name, TypeMap.ToDbValue(val)));
            }

            return list;
        }
    }
}
