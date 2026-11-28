using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using BoltMySql.Mapping;
using BoltMySql.Sql;

namespace BoltMySql
{
    public static class BoltSessionQueryExtensions
    {
        public static BoltQuery<T> From<T>(this IBoltSession session)
        {
            if (session == null)
                throw new ArgumentNullException(nameof(session));
            return new BoltQuery<T>(session);
        }
    }

    /// <summary>Fluent single-table query: <c>db.From&lt;T&gt;().Where(...).OrderBy(...).Page(...).ToListAsync()</c>.</summary>
    public sealed class BoltQuery<T>
    {
        private readonly IBoltSession _session;
        private readonly QueryModel _model = new QueryModel(EntityMap.For<T>());
        private readonly List<Func<ISqlRunner, IReadOnlyList<T>, CancellationToken, Task>> _includes =
            new List<Func<ISqlRunner, IReadOnlyList<T>, CancellationToken, Task>>();

        internal BoltQuery(IBoltSession session) => _session = session;

        private async Task LoadIncludesAsync(ISqlRunner runner, IReadOnlyList<T> rows, CancellationToken ct)
        {
            if (rows.Count == 0)
                return;
            foreach (var include in _includes)
                await include(runner, rows, ct).ConfigureAwait(false);
        }

        public BoltQuery<T> Where(Expression<Func<T, bool>> predicate)
        {
            _model.Wheres.Add(predicate ?? throw new ArgumentNullException(nameof(predicate)));
            return this;
        }

        public BoltQuery<T> OrderBy(Expression<Func<T, object>> selector) => Order(selector, false, false);
        public BoltQuery<T> OrderByDesc(Expression<Func<T, object>> selector) => Order(selector, true, false);
        public BoltQuery<T> ThenBy(Expression<Func<T, object>> selector) => Order(selector, false, true);
        public BoltQuery<T> ThenByDesc(Expression<Func<T, object>> selector) => Order(selector, true, true);

        public BoltQuery<T> Page(int page, int pageSize)
        {
            _model.Paging = QueryModel.ValidatePaging(page, pageSize);
            return this;
        }

        /// <summary>
        /// Also loads a related entity or list, e.g. <c>.Include(c =&gt; c.Orders)</c> or <c>.Include(o =&gt; o.Customer)</c>.
        /// Costs one extra <c>WHERE key IN (...)</c> query per Include; no lazy loading, no tracking.
        /// </summary>
        public BoltQuery<T> Include<TNavigation>(Expression<Func<T, TNavigation>> navigation)
        {
            _includes.Add(IncludeLoader.Build<T>(navigation));
            return this;
        }

        public async Task<List<T>> ToListAsync(CancellationToken ct = default)
        {
            if (!(_session is ISqlRunner runner))
                return await _session.GetAsync(CombinedWhere(), SingleOrder(), SingleDescending(), _model.Paging?.Page, _model.Paging?.Size, ct).ConfigureAwait(false);

            var rows = await runner.QueryAsync(_model.Select(EntityMap.For<T>().SelectColumnsSql, _model.Paging), ReadEntity, ct).ConfigureAwait(false);
            await LoadIncludesAsync(runner, rows, ct).ConfigureAwait(false);
            return rows;
        }

        public async Task<PagedResult<T>> ToPageAsync(CancellationToken ct = default)
        {
            if (_session is ISqlRunner runner)
            {
                var page = await _model.PageAsync(runner, EntityMap.For<T>().SelectColumnsSql, ReadEntity, ct).ConfigureAwait(false);
                await LoadIncludesAsync(runner, page.Items, ct).ConfigureAwait(false);
                return page;
            }

            var paging = _model.Paging ?? (1, 50);
            return await _session.GetPageAsync(paging.Page, paging.Size, CombinedWhere(), SingleOrder(), SingleDescending(), ct).ConfigureAwait(false);
        }

        public async Task<T?> FirstOrDefaultAsync(CancellationToken ct = default)
        {
            if (_session is ISqlRunner runner)
            {
                var row = await _model.FirstOrDefaultAsync(runner, EntityMap.For<T>().SelectColumnsSql, ReadEntity, ct).ConfigureAwait(false);
                if (row != null)
                    await LoadIncludesAsync(runner, new[] { row }, ct).ConfigureAwait(false);
                return row;
            }

            var list = await _session.GetAsync(CombinedWhere(), SingleOrder(), SingleDescending(), page: 1, pageSize: 1, ct).ConfigureAwait(false);
            return list.Count > 0 ? list[0] : default;
        }

        public Task<long> CountAsync(CancellationToken ct = default) =>
            _session is ISqlRunner runner ? _model.CountAsync(runner, ct) : _session.CountAsync(CombinedWhere(), ct);

        public async Task<bool> ExistsAsync(CancellationToken ct = default)
        {
            if (_session is ISqlRunner runner)
                return await _model.ExistsAsync(runner, ct).ConfigureAwait(false);

            var where = CombinedWhere();
            return where != null
                ? await _session.ExistsAsync(where, ct).ConfigureAwait(false)
                : await _session.CountAsync<T>(null, ct).ConfigureAwait(false) > 0;
        }

        /// <summary>Smallest value of a column; <c>default</c> when no rows match.</summary>
        public Task<TResult> MinAsync<TResult>(Expression<Func<T, TResult>> selector, CancellationToken ct = default) =>
            _model.AggregateAsync<TResult>(Runner, "MIN", selector, ct);

        /// <summary>Largest value of a column; <c>default</c> when no rows match.</summary>
        public Task<TResult> MaxAsync<TResult>(Expression<Func<T, TResult>> selector, CancellationToken ct = default) =>
            _model.AggregateAsync<TResult>(Runner, "MAX", selector, ct);

        /// <summary>Sum of a numeric column; 0 when no rows match.</summary>
        public Task<TResult> SumAsync<TResult>(Expression<Func<T, TResult>> selector, CancellationToken ct = default) =>
            _model.AggregateAsync<TResult>(Runner, "SUM", selector, ct);

        /// <summary>Average of a numeric column; 0 when no rows match.</summary>
        public Task<decimal> AvgAsync<TResult>(Expression<Func<T, TResult>> selector, CancellationToken ct = default) =>
            _model.AggregateAsync<decimal>(Runner, "AVG", selector, ct);

        /// <summary>Reads only the columns used in <paramref name="projection"/>, e.g. <c>x =&gt; new { x.Id, x.Name }</c>.</summary>
        public BoltSelect<TResult> Select<TResult>(Expression<Func<T, TResult>> projection) =>
            new BoltSelect<TResult>(Runner, _model.Clone(), projection ?? throw new ArgumentNullException(nameof(projection)));

        /// <summary>Inner-joins <typeparamref name="T2"/>, e.g. <c>.Join&lt;Client&gt;((loan, client) =&gt; loan.ClientId == client.Id)</c>.</summary>
        public BoltJoinQuery<T, T2> Join<T2>(Expression<Func<T, T2, bool>> on) =>
            new BoltJoinQuery<T, T2>(Runner, _model.WithJoin(EntityMap.For<T2>(), on));

        private ISqlRunner Runner => _session as ISqlRunner ?? throw new NotSupportedException(
            "Aggregates, Select and Join need a BoltDb or TransactionAsync session.");

        private BoltQuery<T> Order(Expression<Func<T, object>> selector, bool descending, bool thenBy)
        {
            _model.AddOrder(selector, descending, thenBy);
            return this;
        }

        private static T ReadEntity(DbDataReader reader) => CompiledMapper<T>.Reader(reader, CompiledMapper<T>.SelectOrdinals);

        // ---- fallback for custom IBoltSession implementations (no ISqlRunner) ----

        private Expression<Func<T, bool>>? CombinedWhere()
        {
            if (_includes.Count > 0)
                throw new NotSupportedException("Include needs a BoltDb or TransactionAsync session.");

            Expression<Func<T, bool>>? combined = null;
            foreach (Expression<Func<T, bool>> where in _model.Wheres)
                combined = combined == null ? where : CombineAnd(combined, where);
            return combined;
        }

        private Expression<Func<T, object>>? SingleOrder()
        {
            if (_model.Orders.Count > 1)
                throw new NotSupportedException("ThenBy needs a BoltDb or TransactionAsync session.");
            return _model.Orders.Count == 1 ? (Expression<Func<T, object>>)_model.Orders[0].Key : null;
        }

        private bool SingleDescending() => _model.Orders.Count == 1 && _model.Orders[0].Descending;

        private static Expression<Func<T, bool>> CombineAnd(Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
        {
            var param = left.Parameters[0];
            var reboundRight = new ParameterReplacer(right.Parameters[0], param).Visit(right.Body);
            return Expression.Lambda<Func<T, bool>>(Expression.AndAlso(left.Body, reboundRight), param);
        }

        private sealed class ParameterReplacer : ExpressionVisitor
        {
            private readonly ParameterExpression _from;
            private readonly ParameterExpression _to;

            public ParameterReplacer(ParameterExpression from, ParameterExpression to)
            {
                _from = from;
                _to = to;
            }

            protected override Expression VisitParameter(ParameterExpression node) =>
                node == _from ? _to : base.VisitParameter(node);
        }
    }

    /// <summary>A projected query; only the columns the projection reads are fetched.</summary>
    public sealed class BoltSelect<TResult>
    {
        private readonly ISqlRunner _runner;
        private readonly QueryModel _model;
        private readonly string _selectSql;
        private readonly Func<DbDataReader, TResult> _map;

        internal BoltSelect(ISqlRunner runner, QueryModel model, LambdaExpression projection)
        {
            _runner = runner;
            _model = model;
            (_selectSql, _map) = WhereTranslator.BuildProjection<TResult>(projection, model.Maps, model.Qualify);
        }

        public Task<List<TResult>> ToListAsync(CancellationToken ct = default) =>
            _runner.QueryAsync(_model.Select(_selectSql, _model.Paging), _map, ct);

        public Task<TResult?> FirstOrDefaultAsync(CancellationToken ct = default) =>
            _model.FirstOrDefaultAsync(_runner, _selectSql, _map, ct);

        public Task<PagedResult<TResult>> ToPageAsync(CancellationToken ct = default) =>
            _model.PageAsync(_runner, _selectSql, _map, ct);
    }
}
