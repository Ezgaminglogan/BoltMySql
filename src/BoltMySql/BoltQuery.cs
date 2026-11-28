using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;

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

    public sealed class BoltQuery<T>
    {
        private readonly IBoltSession _session;
        private Expression<Func<T, bool>>? _where;
        private Expression<Func<T, object>>? _orderBy;
        private bool _descending;
        private int? _page;
        private int? _pageSize;

        internal BoltQuery(IBoltSession session) => _session = session;

        public BoltQuery<T> Where(Expression<Func<T, bool>> predicate)
        {
            if (predicate == null)
                throw new ArgumentNullException(nameof(predicate));

            _where = _where == null ? predicate : CombineAnd(_where, predicate);
            return this;
        }

        public BoltQuery<T> OrderBy(Expression<Func<T, object>> selector)
        {
            _orderBy = selector ?? throw new ArgumentNullException(nameof(selector));
            _descending = false;
            return this;
        }

        public BoltQuery<T> OrderByDesc(Expression<Func<T, object>> selector)
        {
            _orderBy = selector ?? throw new ArgumentNullException(nameof(selector));
            _descending = true;
            return this;
        }

        public BoltQuery<T> Page(int page, int pageSize)
        {
            if (page < 1)
                throw new ArgumentOutOfRangeException(nameof(page), "Page number must be >= 1.");
            if (pageSize < 1)
                throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be >= 1.");

            _page = page;
            _pageSize = pageSize;
            return this;
        }

        public Task<List<T>> ToListAsync(CancellationToken ct = default) =>
            _session.GetAsync(_where, _orderBy, _descending, _page, _pageSize, ct);

        public Task<PagedResult<T>> ToPageAsync(CancellationToken ct = default)
        {
            var page = _page ?? 1;
            var pageSize = _pageSize ?? 50;
            return _session.GetPageAsync(page, pageSize, _where, _orderBy, _descending, ct);
        }

        public async Task<T?> FirstOrDefaultAsync(CancellationToken ct = default)
        {
            if (_orderBy == null && _where != null)
                return await _session.FirstOrDefaultAsync(_where, ct).ConfigureAwait(false);

            var list = await _session.GetAsync(_where, _orderBy, _descending, page: 1, pageSize: 1, ct).ConfigureAwait(false);
            return list.Count > 0 ? list[0] : default;
        }

        public Task<long> CountAsync(CancellationToken ct = default) =>
            _session.CountAsync(_where, ct);

        public Task<bool> ExistsAsync(CancellationToken ct = default)
        {
            if (_where == null)
                return ExistsAnyAsync(ct);

            return _session.ExistsAsync(_where, ct);
        }

        private async Task<bool> ExistsAnyAsync(CancellationToken ct) =>
            await _session.CountAsync<T>(null, ct).ConfigureAwait(false) > 0;

        private static Expression<Func<T, bool>> CombineAnd(
            Expression<Func<T, bool>> left,
            Expression<Func<T, bool>> right)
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
}
