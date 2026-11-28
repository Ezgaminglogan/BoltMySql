using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BoltMySql.Mapping;

namespace BoltMySql.Sql
{
    /// <summary>
    /// Loads a navigation property for already-read rows with one <c>WHERE key IN (...)</c> query.
    /// Resolution (which foreign key, which table) happens when Include() is called, so mistakes fail early.
    /// </summary>
    internal static class IncludeLoader
    {
        public static Func<ISqlRunner, IReadOnlyList<T>, CancellationToken, Task> Build<T>(LambdaExpression navigation)
        {
            if (navigation == null)
                throw new ArgumentNullException(nameof(navigation));

            if (!(navigation.Body is MemberExpression member) ||
                member.Expression != navigation.Parameters[0] ||
                !(member.Member is PropertyInfo prop) ||
                prop.SetMethod == null || !prop.SetMethod.IsPublic)
            {
                throw new NotSupportedException(
                    $"Include needs a settable navigation property like x => x.Orders or x => x.Customer, not '{navigation}'.");
            }

            if (!TypeMap.IsNavigation(prop.PropertyType, out var target, out var isCollection))
                throw new NotSupportedException(
                    $"'{typeof(T).Name}.{prop.Name}' is a column, not a navigation property. Include works on entity or List<entity> properties.");

            var loader = typeof(IncludeLoader)
                .GetMethod(isCollection ? nameof(Many) : nameof(One), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(typeof(T), target);

            try
            {
                return (Func<ISqlRunner, IReadOnlyList<T>, CancellationToken, Task>)loader.Invoke(null, new object[] { prop, BuildSetter<T>(prop) })!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        // One-to-many: parent.Children = children WHERE child.Fk IN (parent keys)
        private static Func<ISqlRunner, IReadOnlyList<TParent>, CancellationToken, Task> Many<TParent, TChild>(
            PropertyInfo navigation, Action<TParent, object?> setter)
        {
            var parentKey = EntityMap.For<TParent>().RequireKey();
            var childMap = EntityMap.For<TChild>();
            var fk = FindForeignKey(childMap, typeof(TParent), navName: null);
            var parentKeyOf = CompiledMapper<TParent>.RawGetters[parentKey.OrdinalIndex];
            var fkOf = CompiledMapper<TChild>.RawGetters[fk.OrdinalIndex];

            return async (runner, parents, ct) =>
            {
                var groups = new Dictionary<object, List<TChild>>();
                var keys = DistinctKeys(parents, parentKeyOf);
                if (keys.Count > 0)
                {
                    var children = await runner.QueryAsync(SqlBuilder.BuildSelectWhereIn(childMap, fk, keys), ReadEntity<TChild>, ct).ConfigureAwait(false);
                    foreach (var child in children)
                    {
                        var k = NormalizeKey(fkOf(child));
                        if (k == null)
                            continue;
                        if (!groups.TryGetValue(k, out var list))
                            groups[k] = list = new List<TChild>();
                        list.Add(child);
                    }
                }

                foreach (var parent in parents)
                {
                    var k = NormalizeKey(parentKeyOf(parent));
                    setter(parent, k != null && groups.TryGetValue(k, out var list) ? list : new List<TChild>());
                }
            };
        }

        // Many-to-one: owner.Ref = principal WHERE principal.Key IN (owner foreign keys)
        private static Func<ISqlRunner, IReadOnlyList<TOwner>, CancellationToken, Task> One<TOwner, TRef>(
            PropertyInfo navigation, Action<TOwner, object?> setter)
        {
            var refMap = EntityMap.For<TRef>();
            var refKey = refMap.RequireKey();
            var fk = FindForeignKey(EntityMap.For<TOwner>(), typeof(TRef), navigation.Name);
            var fkOf = CompiledMapper<TOwner>.RawGetters[fk.OrdinalIndex];
            var refKeyOf = CompiledMapper<TRef>.RawGetters[refKey.OrdinalIndex];

            return async (runner, owners, ct) =>
            {
                var byKey = new Dictionary<object, TRef>();
                var keys = DistinctKeys(owners, fkOf);
                if (keys.Count > 0)
                {
                    var refs = await runner.QueryAsync(SqlBuilder.BuildSelectWhereIn(refMap, refKey, keys), ReadEntity<TRef>, ct).ConfigureAwait(false);
                    foreach (var r in refs)
                    {
                        var k = NormalizeKey(refKeyOf(r));
                        if (k != null)
                            byKey[k] = r;
                    }
                }

                foreach (var owner in owners)
                {
                    var k = NormalizeKey(fkOf(owner));
                    setter(owner, k != null && byKey.TryGetValue(k, out var r) ? (object?)r : null);
                }
            };
        }

        /// <summary>[ForeignKey(typeof(principal))] first, then the {NavName}Id / {Principal}Id naming convention.</summary>
        private static ColumnMap FindForeignKey(EntityMap dependent, Type principal, string? navName)
        {
            var explicitKeys = new List<ColumnMap>();
            foreach (var col in dependent.Columns)
            {
                if (col.References == principal)
                    explicitKeys.Add(col);
            }

            if (explicitKeys.Count == 1)
                return explicitKeys[0];

            // shortcut: two [ForeignKey]s to the same principal are only resolvable from the reference side ({NavName}Id)
            foreach (var name in new[] { navName + "Id", principal.Name + "Id" })
            {
                if (navName == null && name == "Id")
                    continue;
                if (dependent.ByPropertyName.TryGetValue(name, out var col) && (explicitKeys.Count == 0 || explicitKeys.Contains(col)))
                    return col;
            }

            throw new InvalidOperationException(explicitKeys.Count > 1
                ? $"'{dependent.EntityType.Name}' has several [ForeignKey(typeof({principal.Name}))] columns; Include can't tell which one to use. Use Join instead."
                : $"No foreign key from '{dependent.EntityType.Name}' to '{principal.Name}'. Add [ForeignKey(typeof({principal.Name}))] to the column " +
                  $"(or name it {principal.Name}Id).");
        }

        private static List<object> DistinctKeys<TRow>(IReadOnlyList<TRow> rows, Func<TRow, object?> keyOf)
        {
            var seen = new HashSet<object>();
            var keys = new List<object>();
            foreach (var row in rows)
            {
                var k = NormalizeKey(keyOf(row));
                if (k != null && seen.Add(k))
                    keys.Add(k);
            }
            return keys;
        }

        /// <summary>Makes int/long/short keys compare equal (FK may be int? while the key is long).</summary>
        private static object? NormalizeKey(object? value)
        {
            // shortcut: string keys compare ordinally, while MySQL's _ci collation ignores case
            if (value == null || value is DBNull)
                return null;
            if (value is string || value is Guid)
                return value;
            if (value is IConvertible)
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            return value;
        }

        private static TRow ReadEntity<TRow>(DbDataReader reader) => CompiledMapper<TRow>.Reader(reader, CompiledMapper<TRow>.SelectOrdinals);

        private static Action<T, object?> BuildSetter<T>(PropertyInfo prop)
        {
            var entity = Expression.Parameter(typeof(T), "entity");
            var value = Expression.Parameter(typeof(object), "value");
            var assign = Expression.Assign(Expression.Property(entity, prop), Expression.Convert(value, prop.PropertyType));
            return Expression.Lambda<Action<T, object?>>(assign, entity, value).Compile();
        }
    }
}
