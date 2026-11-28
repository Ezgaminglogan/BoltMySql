using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BoltMySql.Mapping;

namespace BoltMySql.Sql
{
    /// <summary>
    /// Everything a fluent query has collected (tables, join condition, filters, ordering, paging),
    /// turned into one parameterized SQL statement on demand.
    /// </summary>
    internal sealed class QueryModel
    {
        public QueryModel(params EntityMap[] maps) => Maps = maps;

        public EntityMap[] Maps { get; }
        public bool Qualify => Maps.Length > 1;
        public LambdaExpression? JoinOn { get; private set; }
        public List<LambdaExpression> Wheres { get; } = new List<LambdaExpression>();
        public List<(LambdaExpression Key, bool Descending)> Orders { get; } = new List<(LambdaExpression, bool)>();
        public (int Page, int Size)? Paging { get; set; }

        public QueryModel Clone() => CopyTo(new QueryModel(Maps));

        public QueryModel WithJoin(EntityMap other, LambdaExpression on)
        {
            if (on == null)
                throw new ArgumentNullException(nameof(on));
            if (string.Equals(Maps[0].TableName, other.TableName, StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException(
                    $"Joining '{other.TableName}' to itself is not supported. Use RawQueryAsync with parameters for self-joins.");

            var joined = CopyTo(new QueryModel(Maps[0], other));
            joined.JoinOn = on;
            return joined;
        }

        public void AddOrder(LambdaExpression key, bool descending, bool thenBy)
        {
            if (key == null)
                throw new ArgumentNullException(nameof(key));
            if (!thenBy)
                Orders.Clear();
            Orders.Add((key, descending));
        }

        public static (int Page, int Size) ValidatePaging(int page, int pageSize)
        {
            if (page < 1)
                throw new ArgumentOutOfRangeException(nameof(page), "Page number must be >= 1.");
            if (pageSize < 1)
                throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be >= 1.");
            return (page, pageSize);
        }

        public SqlFragment Select(string selectSql, (int Page, int Size)? paging)
        {
            var parameters = new List<SqlParam>();
            var next = 0;
            var sb = Start("SELECT " + selectSql, parameters, ref next);
            AppendOrderBy(sb, defaultToKey: paging.HasValue);

            if (paging.HasValue)
            {
                var limit = SqlDialect.ParamName(next++);
                var offset = SqlDialect.ParamName(next++);
                parameters.Add(new SqlParam(limit, paging.Value.Size));
                parameters.Add(new SqlParam(offset, (long)(paging.Value.Page - 1) * paging.Value.Size));
                sb.Append(" LIMIT ").Append(limit).Append(" OFFSET ").Append(offset);
            }

            return new SqlFragment(sb.ToString(), parameters);
        }

        public SqlFragment SelectFirst(string selectSql)
        {
            var parameters = new List<SqlParam>();
            var next = 0;
            var sb = Start("SELECT " + selectSql, parameters, ref next);
            AppendOrderBy(sb, defaultToKey: false);
            sb.Append(" LIMIT 1");
            return new SqlFragment(sb.ToString(), parameters);
        }

        public SqlFragment Count()
        {
            var parameters = new List<SqlParam>();
            var next = 0;
            return new SqlFragment(Start("SELECT COUNT(*)", parameters, ref next).ToString(), parameters);
        }

        // function is MIN, MAX, AVG or SUM, chosen by BoltMySql code, never by callers.
        public SqlFragment Aggregate(string function, LambdaExpression selector)
        {
            var col = WhereTranslator.ColumnSql(selector, Maps, Qualify);
            var head = function == "SUM" ? $"SELECT COALESCE(SUM({col}), 0)" : $"SELECT {function}({col})";
            var parameters = new List<SqlParam>();
            var next = 0;
            return new SqlFragment(Start(head, parameters, ref next).ToString(), parameters);
        }

        public async Task<long> CountAsync(ISqlRunner runner, CancellationToken ct)
        {
            var scalar = await runner.ScalarAsync(Count(), ct).ConfigureAwait(false);
            return scalar == null || scalar is DBNull ? 0L : Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
        }

        public async Task<bool> ExistsAsync(ISqlRunner runner, CancellationToken ct)
        {
            var scalar = await runner.ScalarAsync(SelectFirst("1"), ct).ConfigureAwait(false);
            return scalar != null && !(scalar is DBNull);
        }

        public async Task<TResult> AggregateAsync<TResult>(ISqlRunner runner, string function, LambdaExpression selector, CancellationToken ct)
        {
            var scalar = await runner.ScalarAsync(Aggregate(function, selector), ct).ConfigureAwait(false);
            return DataReaderHelpers.ConvertScalar<TResult>(scalar);
        }

        public async Task<TRow?> FirstOrDefaultAsync<TRow>(ISqlRunner runner, string selectSql, Func<DbDataReader, TRow> map, CancellationToken ct)
        {
            var rows = await runner.QueryAsync(SelectFirst(selectSql), map, ct).ConfigureAwait(false);
            return rows.Count > 0 ? rows[0] : default;
        }

        public async Task<PagedResult<TRow>> PageAsync<TRow>(ISqlRunner runner, string selectSql, Func<DbDataReader, TRow> map, CancellationToken ct)
        {
            var paging = Paging ?? (1, 50);
            var total = await CountAsync(runner, ct).ConfigureAwait(false);
            if (total == 0)
                return new PagedResult<TRow>(Array.Empty<TRow>(), 0, paging.Page, paging.Size);

            var items = await runner.QueryAsync(Select(selectSql, paging), map, ct).ConfigureAwait(false);
            return new PagedResult<TRow>(items, total, paging.Page, paging.Size);
        }

        private QueryModel CopyTo(QueryModel target)
        {
            target.JoinOn = JoinOn;
            target.Wheres.AddRange(Wheres);
            target.Orders.AddRange(Orders);
            target.Paging = Paging;
            return target;
        }

        private StringBuilder Start(string head, List<SqlParam> parameters, ref int next)
        {
            var sb = new StringBuilder(head);
            sb.Append(" FROM ").Append(Maps[0].QuotedTable);

            if (JoinOn != null)
            {
                sb.Append(" INNER JOIN ").Append(Maps[1].QuotedTable).Append(" ON ")
                  .Append(WhereTranslator.TranslateInto(JoinOn, Maps, Qualify, parameters, ref next));
            }

            for (var i = 0; i < Wheres.Count; i++)
            {
                sb.Append(i == 0 ? " WHERE " : " AND ")
                  .Append(WhereTranslator.TranslateInto(Wheres[i], Maps, Qualify, parameters, ref next));
            }

            return sb;
        }

        private void AppendOrderBy(StringBuilder sb, bool defaultToKey)
        {
            if (Orders.Count > 0)
            {
                for (var i = 0; i < Orders.Count; i++)
                {
                    sb.Append(i == 0 ? " ORDER BY " : ", ")
                      .Append(WhereTranslator.ColumnSql(Orders[i].Key, Maps, Qualify))
                      .Append(Orders[i].Descending ? " DESC" : " ASC");
                }
                return;
            }

            // Paging without ORDER BY returns rows in arbitrary order, so pages could overlap or skip rows.
            var key = Maps[0].KeyColumn;
            if (defaultToKey && key != null)
                sb.Append(" ORDER BY ").Append(Qualify ? Maps[0].QuotedTable + "." + key.QuotedColumn : key.QuotedColumn).Append(" ASC");
        }
    }
}
