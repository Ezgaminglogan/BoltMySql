using System;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using BoltMySql.Sql;

namespace BoltMySql
{
    /// <summary>
    /// Two-table inner join. Columns are qualified by table name (no aliases), every value is a parameter.
    /// Finish with <see cref="Select{TResult}"/> to choose the columns you want back.
    /// </summary>
    public sealed class BoltJoinQuery<T1, T2>
    {
        private readonly ISqlRunner _runner;
        private readonly QueryModel _model;

        internal BoltJoinQuery(ISqlRunner runner, QueryModel model)
        {
            _runner = runner;
            _model = model;
        }

        public BoltJoinQuery<T1, T2> Where(Expression<Func<T1, T2, bool>> predicate)
        {
            _model.Wheres.Add(predicate ?? throw new ArgumentNullException(nameof(predicate)));
            return this;
        }

        public BoltJoinQuery<T1, T2> OrderBy(Expression<Func<T1, T2, object>> selector) => Order(selector, false, false);
        public BoltJoinQuery<T1, T2> OrderByDesc(Expression<Func<T1, T2, object>> selector) => Order(selector, true, false);
        public BoltJoinQuery<T1, T2> ThenBy(Expression<Func<T1, T2, object>> selector) => Order(selector, false, true);
        public BoltJoinQuery<T1, T2> ThenByDesc(Expression<Func<T1, T2, object>> selector) => Order(selector, true, true);

        public BoltJoinQuery<T1, T2> Page(int page, int pageSize)
        {
            _model.Paging = QueryModel.ValidatePaging(page, pageSize);
            return this;
        }

        public Task<long> CountAsync(CancellationToken ct = default) => _model.CountAsync(_runner, ct);

        public Task<bool> ExistsAsync(CancellationToken ct = default) => _model.ExistsAsync(_runner, ct);

        /// <summary>Choose the result shape, e.g. <c>(loan, client) =&gt; new { loan.Id, client.FullName }</c>.</summary>
        public BoltSelect<TResult> Select<TResult>(Expression<Func<T1, T2, TResult>> projection) =>
            new BoltSelect<TResult>(_runner, _model.Clone(), projection ?? throw new ArgumentNullException(nameof(projection)));

        private BoltJoinQuery<T1, T2> Order(Expression<Func<T1, T2, object>> selector, bool descending, bool thenBy)
        {
            _model.AddOrder(selector, descending, thenBy);
            return this;
        }
    }
}
