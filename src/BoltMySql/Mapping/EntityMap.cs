using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using BoltMySql.Sql;

namespace BoltMySql.Mapping
{
    internal sealed class ColumnMap
    {
        public PropertyInfo Property { get; }
        public string PropertyName { get; }
        public string ColumnName { get; }
        public string QuotedColumn { get; }
        public Type PropertyType { get; }
        public Type UnderlyingType { get; }
        public bool IsNullable { get; }
        public bool IsKey { get; }
        public bool IsAutoIncrement { get; }
        public string MySqlType { get; }
        public int OrdinalIndex { get; }
        /// <summary>Principal entity type from <see cref="ForeignKeyAttribute"/>, or null.</summary>
        public Type? References { get; }

        public ColumnMap(
            PropertyInfo property,
            string columnName,
            Type underlyingType,
            bool isNullable,
            bool isKey,
            bool isAutoIncrement,
            string mySqlType,
            int ordinalIndex,
            Type? references = null)
        {
            References = references;
            Property = property;
            PropertyName = property.Name;
            ColumnName = columnName;
            QuotedColumn = SqlDialect.QuoteIdentifier(columnName, "column");
            PropertyType = property.PropertyType;
            UnderlyingType = underlyingType;
            IsNullable = isNullable;
            IsKey = isKey;
            IsAutoIncrement = isAutoIncrement;
            MySqlType = mySqlType;
            OrdinalIndex = ordinalIndex;
        }
    }

    internal sealed class IndexMap
    {
        public string Name { get; }
        public string QuotedName { get; }
        public ColumnMap Column { get; }
        public bool IsUnique { get; }

        public IndexMap(string name, ColumnMap column, bool isUnique)
        {
            Name = SqlDialect.ValidateIdentifier(name, "index");
            QuotedName = SqlDialect.QuoteIdentifier(Name, "index");
            Column = column;
            IsUnique = isUnique;
        }
    }

    internal sealed class EntityMap
    {
        private static readonly ConcurrentDictionary<Type, EntityMap> Cache = new ConcurrentDictionary<Type, EntityMap>();

        public Type EntityType { get; }
        public string TableName { get; }
        public string QuotedTable { get; }
        public IReadOnlyList<ColumnMap> Columns { get; }
        public ColumnMap? KeyColumn { get; }
        public IReadOnlyList<ColumnMap> InsertColumns { get; }
        public IReadOnlyList<ColumnMap> UpdateColumns { get; }
        public IReadOnlyDictionary<string, ColumnMap> ByPropertyName { get; }
        public IReadOnlyDictionary<string, ColumnMap> ByColumnName { get; }
        public IReadOnlyList<IndexMap> Indexes { get; }
        /// <summary>Columns with an explicit [ForeignKey].</summary>
        public IReadOnlyList<ColumnMap> ForeignKeys { get; }
        public string SelectColumnsSql { get; }

        private EntityMap(Type entityType)
        {
            EntityType = entityType;

            var tableAttr = entityType.GetCustomAttribute<TableAttribute>();
            var rawTableName = tableAttr?.Name ?? entityType.Name;
            TableName = SqlDialect.ValidateIdentifier(rawTableName, "table");
            QuotedTable = SqlDialect.QuoteIdentifier(TableName, "table");

            var columns = new List<ColumnMap>();
            var insertCols = new List<ColumnMap>();
            var updateCols = new List<ColumnMap>();
            var byProp = new Dictionary<string, ColumnMap>(StringComparer.Ordinal);
            var byCol = new Dictionary<string, ColumnMap>(StringComparer.OrdinalIgnoreCase);
            var indexes = new List<IndexMap>();
            var indexNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ColumnMap? keyCol = null;

            var props = entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            foreach (var prop in props)
            {
                if (!prop.CanRead || !prop.CanWrite)
                    continue;
                if (prop.GetMethod == null || !prop.GetMethod.IsPublic || prop.SetMethod == null || !prop.SetMethod.IsPublic)
                    continue;
                if (prop.GetIndexParameters().Length > 0)
                    continue;
                if (prop.GetCustomAttribute<IgnoreAttribute>() != null)
                    continue;
                if (TypeMap.IsNavigation(prop.PropertyType, out _, out _))
                    continue; // loaded with Include(), never a column

                var colAttr = prop.GetCustomAttribute<ColumnAttribute>();
                var colName = SqlDialect.ValidateIdentifier(colAttr?.Name ?? prop.Name, "column");

                if (byCol.ContainsKey(colName))
                    throw new InvalidOperationException($"Duplicate column '{colName}' mapped on entity '{entityType.Name}'.");

                var underlying = TypeMap.UnwrapNullable(prop.PropertyType);
                var isKey = prop.GetCustomAttribute<KeyAttribute>() != null;
                var isAutoInc = prop.GetCustomAttribute<AutoIncrementAttribute>() != null;
                var isRequired = prop.GetCustomAttribute<RequiredAttribute>() != null;

                if (isAutoInc)
                {
                    if (!isKey)
                        throw new InvalidOperationException($"[AutoIncrement] on '{entityType.Name}.{prop.Name}' requires [Key].");
                    if (!TypeMap.IsAutoIncrementSupported(prop.PropertyType))
                        throw new InvalidOperationException($"[AutoIncrement] on '{entityType.Name}.{prop.Name}' is only supported on int, long, or short.");
                }

                var isNullableValueType = Nullable.GetUnderlyingType(prop.PropertyType) != null;
                var isNullable = !isKey && !isRequired && (isNullableValueType || !prop.PropertyType.IsValueType);

                var mySqlType = TypeMap.GetMySqlColumnType(prop, underlying);
                var references = prop.GetCustomAttribute<ForeignKeyAttribute>()?.Principal;
                var colMap = new ColumnMap(prop, colName, underlying, isNullable, isKey, isAutoInc, mySqlType, columns.Count, references);

                if (isKey)
                {
                    if (keyCol != null)
                        throw new InvalidOperationException($"Entity '{entityType.Name}' defines multiple [Key] properties. BoltMySql supports a single primary key per entity.");
                    keyCol = colMap;
                }

                columns.Add(colMap);
                byProp[prop.Name] = colMap;
                byCol[colName] = colMap;

                if (!isAutoInc)
                    insertCols.Add(colMap);
                if (!isKey)
                    updateCols.Add(colMap);

                var idxAttr = prop.GetCustomAttribute<IndexAttribute>();
                if (idxAttr != null)
                {
                    var idxName = idxAttr.Name ?? $"IX_{TableName}_{colName}";
                    if (!indexNames.Add(idxName))
                        throw new InvalidOperationException($"Duplicate index name '{idxName}' on entity '{entityType.Name}'.");
                    indexes.Add(new IndexMap(idxName, colMap, isUnique: false));
                }

                var uniqAttr = prop.GetCustomAttribute<UniqueIndexAttribute>();
                if (uniqAttr != null)
                {
                    var idxName = uniqAttr.Name ?? $"UX_{TableName}_{colName}";
                    if (!indexNames.Add(idxName))
                        throw new InvalidOperationException($"Duplicate index name '{idxName}' on entity '{entityType.Name}'.");
                    indexes.Add(new IndexMap(idxName, colMap, isUnique: true));
                }
            }

            if (columns.Count == 0)
                throw new InvalidOperationException($"Entity '{entityType.Name}' has no mappable public read/write properties.");

            Columns = columns;
            KeyColumn = keyCol;
            InsertColumns = insertCols;
            UpdateColumns = updateCols;
            ByPropertyName = byProp;
            ByColumnName = byCol;
            Indexes = indexes;
            ForeignKeys = columns.FindAll(c => c.References != null);

            var quotedCols = new string[columns.Count];
            for (var i = 0; i < columns.Count; i++)
                quotedCols[i] = columns[i].QuotedColumn;
            SelectColumnsSql = string.Join(", ", quotedCols);
        }

        public static EntityMap For<T>() => For(typeof(T));

        public static EntityMap For(Type entityType)
        {
            if (entityType == null)
                throw new ArgumentNullException(nameof(entityType));

            return Cache.GetOrAdd(entityType, static t => new EntityMap(t));
        }

        public ColumnMap RequireKey()
        {
            if (KeyColumn == null)
                throw new InvalidOperationException($"Entity '{EntityType.Name}' must define a [Key] property for this operation.");
            return KeyColumn;
        }
    }
}
