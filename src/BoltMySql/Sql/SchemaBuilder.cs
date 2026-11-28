using System;
using System.Collections.Generic;
using System.Text;
using BoltMySql.Mapping;

namespace BoltMySql.Sql
{
    internal static class SchemaBuilder
    {
        public static string BuildCreateTableSql(EntityMap map)
        {
            var sb = new StringBuilder();
            sb.Append("CREATE TABLE IF NOT EXISTS ")
              .Append(map.QuotedTable)
              .AppendLine(" (");

            var defs = new List<string>(map.Columns.Count + map.Indexes.Count + 1);

            foreach (var col in map.Columns)
            {
                var line = new StringBuilder();
                line.Append("  ")
                    .Append(col.QuotedColumn)
                    .Append(' ')
                    .Append(col.MySqlType)
                    .Append(col.IsNullable ? " NULL" : " NOT NULL");

                if (col.IsAutoIncrement)
                    line.Append(" AUTO_INCREMENT");

                defs.Add(line.ToString());
            }

            if (map.KeyColumn != null)
            {
                defs.Add($"  PRIMARY KEY ({map.KeyColumn.QuotedColumn})");
            }

            foreach (var idx in map.Indexes)
            {
                var keyword = idx.IsUnique ? "UNIQUE INDEX" : "INDEX";
                defs.Add($"  {keyword} {idx.QuotedName} ({idx.Column.QuotedColumn})");
            }

            sb.AppendLine(string.Join(",\n", defs));
            sb.Append(") ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");
            return sb.ToString();
        }

        public static List<string> BuildAddMissingColumnsSql(
            EntityMap map,
            IReadOnlyCollection<string> existingColumns)
        {
            var existing = new HashSet<string>(existingColumns, StringComparer.OrdinalIgnoreCase);
            var statements = new List<string>();

            foreach (var col in map.Columns)
            {
                if (existing.Contains(col.ColumnName))
                    continue;

                var sb = new StringBuilder();
                sb.Append("ALTER TABLE ")
                  .Append(map.QuotedTable)
                  .Append(" ADD COLUMN ")
                  .Append(col.QuotedColumn)
                  .Append(' ')
                  .Append(col.MySqlType)
                  .Append(col.IsNullable ? " NULL" : " NOT NULL");

                if (!col.IsNullable && !col.IsAutoIncrement)
                {
                    var fallbackDefault = GetAddColumnDefaultClause(col);
                    if (fallbackDefault != null)
                        sb.Append(' ').Append(fallbackDefault);
                }

                sb.Append(';');
                statements.Add(sb.ToString());
            }

            return statements;
        }

        public static List<string> BuildCreateMissingIndexesSql(
            EntityMap map,
            IReadOnlyCollection<string> existingIndexes)
        {
            var existing = new HashSet<string>(existingIndexes, StringComparer.OrdinalIgnoreCase);
            var statements = new List<string>();

            foreach (var idx in map.Indexes)
            {
                if (existing.Contains(idx.Name))
                    continue;

                var unique = idx.IsUnique ? "UNIQUE " : string.Empty;
                statements.Add($"CREATE {unique}INDEX {idx.QuotedName} ON {map.QuotedTable} ({idx.Column.QuotedColumn});");
            }

            return statements;
        }

        public static string ForeignKeyName(EntityMap map, ColumnMap fk) =>
            SqlDialect.ValidateIdentifier($"FK_{map.TableName}_{fk.ColumnName}", "foreign key");

        /// <summary>
        /// ADD CONSTRAINT ... FOREIGN KEY for each [ForeignKey] column whose constraint is missing.
        /// Default ON DELETE/UPDATE RESTRICT: deleting a parent with children fails instead of silently deleting data.
        /// </summary>
        public static List<string> BuildAddMissingForeignKeysSql(EntityMap map, IReadOnlyCollection<string> existingConstraints)
        {
            var existing = new HashSet<string>(existingConstraints, StringComparer.OrdinalIgnoreCase);
            var statements = new List<string>();

            foreach (var fk in map.ForeignKeys)
            {
                var principal = EntityMap.For(fk.References!);
                var key = principal.RequireKey();
                if (!string.Equals(fk.MySqlType, key.MySqlType, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"[ForeignKey] '{map.EntityType.Name}.{fk.PropertyName}' is {fk.MySqlType} but '{principal.EntityType.Name}.{key.PropertyName}' is {key.MySqlType}. " +
                        "MySQL requires the same column type; change the property type to match the key.");

                var name = ForeignKeyName(map, fk);
                if (existing.Contains(name))
                    continue;

                statements.Add(
                    $"ALTER TABLE {map.QuotedTable} ADD CONSTRAINT {SqlDialect.QuoteIdentifier(name, "foreign key")} " +
                    $"FOREIGN KEY ({fk.QuotedColumn}) REFERENCES {principal.QuotedTable} ({key.QuotedColumn});");
            }

            return statements;
        }

        /// <summary>
        /// Supplies a safe DEFAULT when adding a NOT NULL column to a table that may already contain rows.
        /// MySQL/MariaDB disallows literal defaults on TEXT/BLOB columns, so those return null.
        /// </summary>
        private static string? GetAddColumnDefaultClause(ColumnMap col)
        {
            var u = col.UnderlyingType;
            if (u == typeof(int) || u == typeof(long) || u == typeof(short) || u == typeof(byte) ||
                u == typeof(bool) || u == typeof(decimal) || u == typeof(double) || u == typeof(float) || u.IsEnum)
                return "DEFAULT 0";

            if (u == typeof(string))
                return col.MySqlType.StartsWith("VARCHAR", StringComparison.Ordinal) ? "DEFAULT ''" : null;

            if (u == typeof(Guid))
                return "DEFAULT '00000000-0000-0000-0000-000000000000'";

            if (u == typeof(DateTime) || u == typeof(DateTimeOffset))
                return "DEFAULT '1970-01-01 00:00:00'";

#if NET8_0_OR_GREATER
            if (u == typeof(DateOnly))
                return "DEFAULT '1970-01-01'";
#endif

            return null;
        }
    }
}
