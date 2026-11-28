using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using BoltMySql.Mapping;
using BoltMySql.Sql;

namespace BoltMySql
{
    public sealed class PatchBuilder<T>
    {
        private readonly List<(ColumnMap Column, object? Value)> _assignments = new List<(ColumnMap, object?)>();

        internal IReadOnlyList<(ColumnMap Column, object? Value)> Assignments => _assignments;

        public PatchBuilder<T> Set<TValue>(Expression<Func<T, TValue>> property, TValue value)
        {
            var col = WhereTranslator.ExtractColumn<T>(property);
            if (col.IsAutoIncrement)
                throw new InvalidOperationException($"Cannot patch [AutoIncrement] column '{col.ColumnName}'.");

            for (var i = 0; i < _assignments.Count; i++)
            {
                if (_assignments[i].Column == col)
                {
                    _assignments[i] = (col, value);
                    return this;
                }
            }

            _assignments.Add((col, value));
            return this;
        }
    }
}
