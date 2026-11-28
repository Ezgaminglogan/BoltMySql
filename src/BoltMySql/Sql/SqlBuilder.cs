using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using BoltMySql.Mapping;

namespace BoltMySql.Sql
{
    internal static class SqlBuilder
    {
        public static SqlFragment BuildFind<T>(object id)
        {
            if (id == null)
                throw new ArgumentNullException(nameof(id));

            var map = EntityMap.For<T>();
            var key = map.RequireKey();
            var sql = $"SELECT {map.SelectColumnsSql} FROM {map.QuotedTable} WHERE {key.QuotedColumn} = @p0 LIMIT 1";
            return new SqlFragment(sql, new[] { new SqlParam("@p0", TypeMap.ToDbValue(id)) });
        }

        public static SqlFragment BuildFirstOrDefault<T>(Expression<Func<T, bool>> where)
        {
            if (where == null)
                throw new ArgumentNullException(nameof(where));

            var map = EntityMap.For<T>();
            var parameters = new List<SqlParam>();
            var nextIndex = 0;
            var whereSql = WhereTranslator.TranslateInto(where, parameters, ref nextIndex);
            var sql = $"SELECT {map.SelectColumnsSql} FROM {map.QuotedTable} WHERE {whereSql} LIMIT 1";
            return new SqlFragment(sql, parameters);
        }

        public static SqlFragment BuildSelect<T>(
            Expression<Func<T, bool>>? where,
            Expression<Func<T, object>>? orderBy,
            bool descending,
            int? page,
            int? pageSize)
        {
            if (page.HasValue && page.Value < 1)
                throw new ArgumentOutOfRangeException(nameof(page), "Page number must be >= 1.");
            if (pageSize.HasValue && pageSize.Value < 1)
                throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be >= 1.");
            if (page.HasValue != pageSize.HasValue)
                throw new ArgumentException("Both page and pageSize must be specified together.");

            var map = EntityMap.For<T>();
            var parameters = new List<SqlParam>();
            var nextIndex = 0;
            var sb = new StringBuilder();

            sb.Append("SELECT ")
              .Append(map.SelectColumnsSql)
              .Append(" FROM ")
              .Append(map.QuotedTable);

            if (where != null)
            {
                var whereSql = WhereTranslator.TranslateInto(where, parameters, ref nextIndex);
                sb.Append(" WHERE ").Append(whereSql);
            }

            if (orderBy != null)
            {
                var orderCol = WhereTranslator.ExtractColumn<T>(orderBy);
                sb.Append(" ORDER BY ")
                  .Append(orderCol.QuotedColumn)
                  .Append(descending ? " DESC" : " ASC");
            }
            else if (page.HasValue && map.KeyColumn != null)
            {
                // Paging without ORDER BY returns rows in arbitrary order, so pages could overlap or skip rows.
                sb.Append(" ORDER BY ").Append(map.KeyColumn.QuotedColumn).Append(descending ? " DESC" : " ASC");
            }

            if (page.HasValue && pageSize.HasValue)
            {
                var offset = (long)(page.Value - 1) * pageSize.Value;
                var limitParam = SqlDialect.ParamName(nextIndex++);
                var offsetParam = SqlDialect.ParamName(nextIndex++);
                parameters.Add(new SqlParam(limitParam, pageSize.Value));
                parameters.Add(new SqlParam(offsetParam, offset));
                sb.Append(" LIMIT ").Append(limitParam).Append(" OFFSET ").Append(offsetParam);
            }

            return new SqlFragment(sb.ToString(), parameters);
        }

        public static SqlFragment BuildCount<T>(Expression<Func<T, bool>>? where)
        {
            var map = EntityMap.For<T>();
            var parameters = new List<SqlParam>();
            var nextIndex = 0;
            var sb = new StringBuilder();
            sb.Append("SELECT COUNT(*) FROM ").Append(map.QuotedTable);

            if (where != null)
            {
                var whereSql = WhereTranslator.TranslateInto(where, parameters, ref nextIndex);
                sb.Append(" WHERE ").Append(whereSql);
            }

            return new SqlFragment(sb.ToString(), parameters);
        }

        public static SqlFragment BuildExists<T>(Expression<Func<T, bool>> where)
        {
            if (where == null)
                throw new ArgumentNullException(nameof(where));

            var map = EntityMap.For<T>();
            var parameters = new List<SqlParam>();
            var nextIndex = 0;
            var whereSql = WhereTranslator.TranslateInto(where, parameters, ref nextIndex);
            var sql = $"SELECT 1 FROM {map.QuotedTable} WHERE {whereSql} LIMIT 1";
            return new SqlFragment(sql, parameters);
        }

        public static SqlFragment BuildSum<T>(Expression<Func<T, decimal>> selector, Expression<Func<T, bool>>? where)
        {
            if (selector == null)
                throw new ArgumentNullException(nameof(selector));

            var map = EntityMap.For<T>();
            var sumCol = WhereTranslator.ExtractColumn<T>(selector);
            var parameters = new List<SqlParam>();
            var nextIndex = 0;
            var sb = new StringBuilder();
            sb.Append("SELECT COALESCE(SUM(").Append(sumCol.QuotedColumn).Append("), 0) FROM ").Append(map.QuotedTable);

            if (where != null)
            {
                var whereSql = WhereTranslator.TranslateInto(where, parameters, ref nextIndex);
                sb.Append(" WHERE ").Append(whereSql);
            }

            return new SqlFragment(sb.ToString(), parameters);
        }

        public static SqlFragment BuildInsert<T>(T entity, out bool hasAutoIncrementKey)
        {
            if (entity == null)
                throw new ArgumentNullException(nameof(entity));

            var map = CompiledMapper<T>.Map;
            EnsureGuidKey(entity, map);

            hasAutoIncrementKey = map.KeyColumn != null && map.KeyColumn.IsAutoIncrement;
            var parameters = new List<SqlParam>(map.InsertColumns.Count);
            var sb = AppendInsert(entity, map, map.InsertColumns, parameters);

            if (hasAutoIncrementKey)
                sb.Append("; SELECT LAST_INSERT_ID();");

            return new SqlFragment(sb.ToString(), parameters);
        }

        /// <summary>
        /// INSERT that updates the existing row when the key (or a unique index) already exists.
        /// Uses <c>VALUES(col)</c>, which both MySQL 8 and MariaDB 10.4 accept.
        /// </summary>
        public static SqlFragment BuildUpsert<T>(T entity, out bool hasAutoIncrementKey)
        {
            if (entity == null)
                throw new ArgumentNullException(nameof(entity));

            var map = CompiledMapper<T>.Map;
            var key = map.RequireKey();
            EnsureGuidKey(entity, map);
            hasAutoIncrementKey = key.IsAutoIncrement;

            // An auto-increment key of 0 means "new row": let the server assign it.
            var keyValue = CompiledMapper<T>.RawGetters[key.OrdinalIndex](entity);
            var isNewAutoIncrement = hasAutoIncrementKey && Convert.ToInt64(keyValue, CultureInfo.InvariantCulture) == 0;
            var cols = isNewAutoIncrement ? map.InsertColumns : map.Columns;

            var parameters = new List<SqlParam>(cols.Count);
            var sb = AppendInsert(entity, map, cols, parameters);

            var assignments = new List<string>(map.UpdateColumns.Count + 1);
            if (hasAutoIncrementKey) // makes LAST_INSERT_ID() return the existing row's id on update
                assignments.Add($"{key.QuotedColumn} = LAST_INSERT_ID({key.QuotedColumn})");
            foreach (var col in map.UpdateColumns)
                assignments.Add($"{col.QuotedColumn} = VALUES({col.QuotedColumn})");
            if (assignments.Count == 0)
                assignments.Add($"{key.QuotedColumn} = {key.QuotedColumn}");

            sb.Append(" ON DUPLICATE KEY UPDATE ").Append(string.Join(", ", assignments));
            if (hasAutoIncrementKey)
                sb.Append("; SELECT LAST_INSERT_ID();");

            return new SqlFragment(sb.ToString(), parameters);
        }

        private static StringBuilder AppendInsert<T>(T entity, EntityMap map, IReadOnlyList<ColumnMap> cols, List<SqlParam> parameters)
        {
            var getters = CompiledMapper<T>.RawGetters;
            var sb = new StringBuilder();
            sb.Append("INSERT INTO ").Append(map.QuotedTable).Append(" (");

            for (var i = 0; i < cols.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(cols[i].QuotedColumn);
            }

            sb.Append(") VALUES (");

            for (var i = 0; i < cols.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                var pName = SqlDialect.ParamName(i);
                sb.Append(pName);
                parameters.Add(new SqlParam(pName, TypeMap.ToDbValue(getters[cols[i].OrdinalIndex](entity))));
            }

            return sb.Append(')');
        }

        public static SqlFragment BuildInsertBatch<T>(IReadOnlyList<T> batch)
        {
            if (batch == null || batch.Count == 0)
                throw new ArgumentException("Batch cannot be null or empty.", nameof(batch));

            var map = CompiledMapper<T>.Map;
            var cols = map.InsertColumns;
            var getters = CompiledMapper<T>.RawGetters;
            var parameters = new List<SqlParam>(batch.Count * cols.Count);

            var sb = new StringBuilder();
            sb.Append("INSERT INTO ").Append(map.QuotedTable).Append(" (");

            for (var c = 0; c < cols.Count; c++)
            {
                if (c > 0) sb.Append(", ");
                sb.Append(cols[c].QuotedColumn);
            }

            sb.Append(") VALUES ");

            var pIndex = 0;
            for (var r = 0; r < batch.Count; r++)
            {
                var entity = batch[r];
                if (entity == null)
                    throw new ArgumentException($"Entity at batch index {r} is null.", nameof(batch));

                EnsureGuidKey(entity, map);

                if (r > 0) sb.Append(", ");
                sb.Append('(');

                for (var c = 0; c < cols.Count; c++)
                {
                    if (c > 0) sb.Append(", ");
                    var pName = SqlDialect.ParamName(pIndex++);
                    sb.Append(pName);
                    var val = getters[cols[c].OrdinalIndex](entity);
                    parameters.Add(new SqlParam(pName, TypeMap.ToDbValue(val)));
                }

                sb.Append(')');
            }

            return new SqlFragment(sb.ToString(), parameters);
        }

        public static SqlFragment BuildUpdate<T>(T entity)
        {
            if (entity == null)
                throw new ArgumentNullException(nameof(entity));

            var map = CompiledMapper<T>.Map;
            var key = map.RequireKey();
            var cols = map.UpdateColumns;
            if (cols.Count == 0)
                throw new InvalidOperationException($"Entity '{map.EntityType.Name}' has no updatable non-key columns.");

            var getters = CompiledMapper<T>.RawGetters;
            var parameters = new List<SqlParam>(cols.Count + 1);
            var sb = new StringBuilder();

            sb.Append("UPDATE ").Append(map.QuotedTable).Append(" SET ");

            for (var i = 0; i < cols.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                var pName = SqlDialect.ParamName(i);
                sb.Append(cols[i].QuotedColumn).Append(" = ").Append(pName);
                parameters.Add(new SqlParam(pName, TypeMap.ToDbValue(getters[cols[i].OrdinalIndex](entity))));
            }

            var keyParam = SqlDialect.ParamName(cols.Count);
            sb.Append(" WHERE ").Append(key.QuotedColumn).Append(" = ").Append(keyParam);
            parameters.Add(new SqlParam(keyParam, TypeMap.ToDbValue(getters[key.OrdinalIndex](entity))));

            return new SqlFragment(sb.ToString(), parameters);
        }

        public static SqlFragment BuildPatch<T>(Expression<Func<T, bool>> where, PatchBuilder<T> patch)
        {
            if (where == null)
                throw new ArgumentNullException(nameof(where));
            if (patch == null)
                throw new ArgumentNullException(nameof(patch));
            if (patch.Assignments.Count == 0)
                throw new InvalidOperationException("PatchAsync requires at least one .Set(...) assignment.");

            var map = EntityMap.For<T>();
            var parameters = new List<SqlParam>(patch.Assignments.Count + 4);
            var nextIndex = 0;
            var sb = new StringBuilder();

            sb.Append("UPDATE ").Append(map.QuotedTable).Append(" SET ");

            for (var i = 0; i < patch.Assignments.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                var assignment = patch.Assignments[i];
                var pName = SqlDialect.ParamName(nextIndex++);
                sb.Append(assignment.Column.QuotedColumn).Append(" = ").Append(pName);
                parameters.Add(new SqlParam(pName, TypeMap.ToDbValue(assignment.Value)));
            }

            var whereSql = WhereTranslator.TranslateInto(where, parameters, ref nextIndex);
            sb.Append(" WHERE ").Append(whereSql);

            return new SqlFragment(sb.ToString(), parameters);
        }

        /// <summary>SELECT all columns WHERE col IN (@p0, ...). Caller guarantees at least one value.</summary>
        public static SqlFragment BuildSelectWhereIn(EntityMap map, ColumnMap column, IReadOnlyList<object> values)
        {
            // shortcut: one IN list per Include, no chunking; split into batches if parents ever exceed ~10k rows
            var parameters = new List<SqlParam>(values.Count);
            var sb = new StringBuilder();
            sb.Append("SELECT ").Append(map.SelectColumnsSql)
              .Append(" FROM ").Append(map.QuotedTable)
              .Append(" WHERE ").Append(column.QuotedColumn).Append(" IN (");

            for (var i = 0; i < values.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                var name = SqlDialect.ParamName(i);
                sb.Append(name);
                parameters.Add(new SqlParam(name, TypeMap.ToDbValue(values[i])));
            }

            sb.Append(')');
            return new SqlFragment(sb.ToString(), parameters);
        }

        public static SqlFragment BuildDeleteById<T>(object id)
        {
            if (id == null)
                throw new ArgumentNullException(nameof(id));

            var map = EntityMap.For<T>();
            var key = map.RequireKey();
            // Never emit table alias on DELETE (MariaDB 10.4 rejects aliased single-table DELETE)
            var sql = $"DELETE FROM {map.QuotedTable} WHERE {key.QuotedColumn} = @p0";
            return new SqlFragment(sql, new[] { new SqlParam("@p0", TypeMap.ToDbValue(id)) });
        }

        public static SqlFragment BuildDeleteWhere<T>(Expression<Func<T, bool>> where)
        {
            if (where == null)
                throw new ArgumentNullException(nameof(where));

            var map = EntityMap.For<T>();
            var parameters = new List<SqlParam>();
            var nextIndex = 0;
            var whereSql = WhereTranslator.TranslateInto(where, parameters, ref nextIndex);
            // Never emit table alias on DELETE (MariaDB 10.4 rejects aliased single-table DELETE)
            var sql = $"DELETE FROM {map.QuotedTable} WHERE {whereSql}";
            return new SqlFragment(sql, parameters);
        }

        private static void EnsureGuidKey<T>(T entity, EntityMap map)
        {
            if (map.KeyColumn != null &&
                map.KeyColumn.UnderlyingType == typeof(Guid) &&
                CompiledMapper<T>.KeySetter != null)
            {
                var current = CompiledMapper<T>.RawGetters[map.KeyColumn.OrdinalIndex](entity);
                if (current == null || (current is Guid g && g == Guid.Empty))
                {
                    CompiledMapper<T>.KeySetter(entity, Guid.NewGuid());
                }
            }
        }
    }
}
