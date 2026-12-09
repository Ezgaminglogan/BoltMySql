using System;
using System.Data.Common;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace BoltMySql.Mapping
{
    internal static class CompiledMapper<T>
    {
        public static readonly EntityMap Map = EntityMap.For<T>();
        /// <summary>Works for any column types: checks each cell's type and converts when it differs.</summary>
        public static readonly Func<DbDataReader, int[], T> Reader = BuildReader(fast: false);

        /// <summary>Calls typed getters directly; only valid when <see cref="Choose"/> confirmed the column types.</summary>
        private static readonly Func<DbDataReader, int[], T> FastReader = BuildReader(fast: true);

        // Per column: the reader field type the fast path needs, or null when that column always goes through a helper.
        private static readonly Type?[] FastTypes = System.Linq.Enumerable.ToArray(
            System.Linq.Enumerable.Select(Map.Columns, c => DirectGetter(c.UnderlyingType) != null ? c.UnderlyingType : null));
        public static readonly Func<T, object?>[] RawGetters = BuildGetters();
        public static readonly Action<T, object>? KeySetter = BuildKeySetter();

        /// <summary>Ordinals for SQL that selects <see cref="EntityMap.SelectColumnsSql"/> (columns in map order).</summary>
        public static readonly int[] SelectOrdinals = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Range(0, Map.Columns.Count));

        /// <summary>Checks the result's column types once and returns the typed reader when they all match.</summary>
        public static Func<DbDataReader, int[], T> Choose(DbDataReader reader, int[] ordinals)
        {
            for (var i = 0; i < FastTypes.Length; i++)
            {
                var ord = ordinals[i];
                if (ord >= 0 && FastTypes[i] != null && reader.GetFieldType(ord) != FastTypes[i])
                    return Reader;
            }
            return FastReader;
        }

        /// <summary>Per-row mapper for one result set; picks the reader on the first row and reuses it.</summary>
        public static Func<DbDataReader, T> RowMapper(int[] ordinals)
        {
            Func<DbDataReader, int[], T>? chosen = null;
            return r => (chosen ??= Choose(r, ordinals))(r, ordinals);
        }

        public static int[] ResolveOrdinals(DbDataReader reader)
        {
            var cols = Map.Columns;
            var ordinals = new int[cols.Count];
            for (var i = 0; i < ordinals.Length; i++)
                ordinals[i] = -1;

            for (var i = 0; i < reader.FieldCount; i++)
            {
                var name = reader.GetName(i);
                if (Map.ByColumnName.TryGetValue(name, out var col) ||
                    Map.ByPropertyName.TryGetValue(name, out col))
                {
                    ordinals[col.OrdinalIndex] = i;
                }
            }

            return ordinals;
        }

        private static Func<DbDataReader, int[], T> BuildReader(bool fast)
        {
            var readerParam = Expression.Parameter(typeof(DbDataReader), "reader");
            var ordinalsParam = Expression.Parameter(typeof(int[]), "ordinals");
            var entityVar = Expression.Variable(typeof(T), "entity");
            var ordVar = Expression.Variable(typeof(int), "ord");

            var ctor = typeof(T).GetConstructor(Type.EmptyTypes);
            if (ctor == null && !typeof(T).IsValueType)
            {
                throw new InvalidOperationException(
                    $"Entity type '{typeof(T).Name}' must have a public parameterless constructor.");
            }

            var isDbNullMethod = typeof(DbDataReader).GetMethod(nameof(DbDataReader.IsDBNull), new[] { typeof(int) })!;
            var expressions = new System.Collections.Generic.List<Expression>
            {
                Expression.Assign(entityVar, ctor != null ? (Expression)Expression.New(ctor) : Expression.Default(typeof(T)))
            };

            foreach (var col in Map.Columns)
            {
                var assignOrd = Expression.Assign(
                    ordVar,
                    Expression.ArrayIndex(ordinalsParam, Expression.Constant(col.OrdinalIndex)));

                var direct = fast ? DirectGetter(col.UnderlyingType) : null;
                var readExpr = direct != null
                    ? ConvertTo(Expression.Call(readerParam, direct, ordVar), col.PropertyType)
                    : BuildColumnReadExpression(readerParam, ordVar, col.PropertyType, col.UnderlyingType);
                var setProp = Expression.Assign(Expression.Property(entityVar, col.Property), readExpr);

                var condition = Expression.AndAlso(
                    Expression.GreaterThanOrEqual(ordVar, Expression.Constant(0)),
                    Expression.Not(Expression.Call(readerParam, isDbNullMethod, ordVar)));

                expressions.Add(assignOrd);
                expressions.Add(Expression.IfThen(condition, setProp));
            }

            expressions.Add(entityVar);

            var body = Expression.Block(new[] { entityVar, ordVar }, expressions);
            return Expression.Lambda<Func<DbDataReader, int[], T>>(body, readerParam, ordinalsParam).Compile();
        }

        private static Expression BuildColumnReadExpression(
            ParameterExpression readerParam,
            ParameterExpression ordVar,
            Type propertyType,
            Type underlyingType)
        {
            Expression readValue;

            if (underlyingType == typeof(int))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadInt32), readerParam, ordVar);
            else if (underlyingType == typeof(long))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadInt64), readerParam, ordVar);
            else if (underlyingType == typeof(short))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadInt16), readerParam, ordVar);
            else if (underlyingType == typeof(byte))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadByte), readerParam, ordVar);
            else if (underlyingType == typeof(bool))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadBool), readerParam, ordVar);
            else if (underlyingType == typeof(decimal))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadDecimal), readerParam, ordVar);
            else if (underlyingType == typeof(double))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadDouble), readerParam, ordVar);
            else if (underlyingType == typeof(float))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadFloat), readerParam, ordVar);
            else if (underlyingType == typeof(string))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadString), readerParam, ordVar);
            else if (underlyingType == typeof(Guid))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadGuid), readerParam, ordVar);
            else if (underlyingType == typeof(DateTime))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadDateTime), readerParam, ordVar);
            else if (underlyingType == typeof(DateTimeOffset))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadDateTimeOffset), readerParam, ordVar);
#if NET8_0_OR_GREATER
            else if (underlyingType == typeof(DateOnly))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadDateOnly), readerParam, ordVar);
#endif
            else if (underlyingType == typeof(byte[]))
                readValue = CallHelper(nameof(DataReaderHelpers.ReadBytes), readerParam, ordVar);
            else if (underlyingType.IsEnum)
            {
                var longVal = CallHelper(nameof(DataReaderHelpers.ReadInt64), readerParam, ordVar);
                readValue = Expression.Convert(longVal, underlyingType);
            }
            else
            {
                throw new NotSupportedException($"Unsupported column CLR type '{propertyType.FullName}'.");
            }

            if (propertyType != underlyingType)
                return Expression.Convert(readValue, propertyType);

            return readValue;
        }

        private static Expression ConvertTo(Expression value, Type type) =>
            value.Type == type ? value : Expression.Convert(value, type);

        /// <summary>The DbDataReader typed getter for <paramref name="t"/>, or null when the column needs a helper (enums, byte[], dates with offsets).</summary>
        private static MethodInfo? DirectGetter(Type t)
        {
            string? name =
                t == typeof(int) ? nameof(DbDataReader.GetInt32) :
                t == typeof(long) ? nameof(DbDataReader.GetInt64) :
                t == typeof(short) ? nameof(DbDataReader.GetInt16) :
                t == typeof(byte) ? nameof(DbDataReader.GetByte) :
                t == typeof(bool) ? nameof(DbDataReader.GetBoolean) :
                t == typeof(decimal) ? nameof(DbDataReader.GetDecimal) :
                t == typeof(double) ? nameof(DbDataReader.GetDouble) :
                t == typeof(float) ? nameof(DbDataReader.GetFloat) :
                t == typeof(string) ? nameof(DbDataReader.GetString) :
                t == typeof(Guid) ? nameof(DbDataReader.GetGuid) :
                t == typeof(DateTime) ? nameof(DbDataReader.GetDateTime) :
                null;
            return name == null ? null : typeof(DbDataReader).GetMethod(name, new[] { typeof(int) });
        }

        private static Expression CallHelper(string methodName, ParameterExpression readerParam, ParameterExpression ordVar)
        {
            var method = typeof(DataReaderHelpers).GetMethod(methodName, BindingFlags.Public | BindingFlags.Static)!;
            return Expression.Call(method, readerParam, ordVar);
        }

        private static Func<T, object?>[] BuildGetters()
        {
            var cols = Map.Columns;
            var getters = new Func<T, object?>[cols.Count];
            var entityParam = Expression.Parameter(typeof(T), "entity");

            for (var i = 0; i < cols.Count; i++)
            {
                var propAccess = Expression.Property(entityParam, cols[i].Property);
                var boxed = cols[i].PropertyType.IsValueType
                    ? (Expression)Expression.Convert(propAccess, typeof(object))
                    : propAccess;
                getters[i] = Expression.Lambda<Func<T, object?>>(boxed, entityParam).Compile();
            }

            return getters;
        }

        private static Action<T, object>? BuildKeySetter()
        {
            var keyCol = Map.KeyColumn;
            if (keyCol == null)
                return null;

            var entityParam = Expression.Parameter(typeof(T), "entity");
            var valParam = Expression.Parameter(typeof(object), "val");

            var convertMethod = typeof(DataReaderHelpers).GetMethod(nameof(DataReaderHelpers.ConvertKeyValue), BindingFlags.Public | BindingFlags.Static)!;
            var converted = Expression.Convert(
                Expression.Call(convertMethod, valParam, Expression.Constant(keyCol.UnderlyingType)),
                keyCol.PropertyType);

            var assign = Expression.Assign(Expression.Property(entityParam, keyCol.Property), converted);
            return Expression.Lambda<Action<T, object>>(assign, entityParam, valParam).Compile();
        }
    }

    internal static class DataReaderHelpers
    {
        // Each reader uses the typed getter when the server column already has the CLR type (no boxing),
        // and falls back to GetValue + Convert for anything else (SUM/CAST results, raw SQL, other servers).

        public static int ReadInt32(DbDataReader r, int ord) =>
            r.GetFieldType(ord) == typeof(int) ? r.GetInt32(ord) : Convert.ToInt32(r.GetValue(ord), CultureInfo.InvariantCulture);

        public static long ReadInt64(DbDataReader r, int ord)
        {
            var t = r.GetFieldType(ord);
            if (t == typeof(long)) return r.GetInt64(ord);
            if (t == typeof(int)) return r.GetInt32(ord); // INT columns behind long properties and enums
            return Convert.ToInt64(r.GetValue(ord), CultureInfo.InvariantCulture);
        }

        public static short ReadInt16(DbDataReader r, int ord) =>
            r.GetFieldType(ord) == typeof(short) ? r.GetInt16(ord) : Convert.ToInt16(r.GetValue(ord), CultureInfo.InvariantCulture);

        public static byte ReadByte(DbDataReader r, int ord) =>
            r.GetFieldType(ord) == typeof(byte) ? r.GetByte(ord) : Convert.ToByte(r.GetValue(ord), CultureInfo.InvariantCulture);

        public static bool ReadBool(DbDataReader r, int ord)
        {
            if (r.GetFieldType(ord) == typeof(bool)) return r.GetBoolean(ord);
            var v = r.GetValue(ord);
            if (v is bool b) return b;
            return Convert.ToInt64(v, CultureInfo.InvariantCulture) != 0;
        }

        public static decimal ReadDecimal(DbDataReader r, int ord) =>
            r.GetFieldType(ord) == typeof(decimal) ? r.GetDecimal(ord) : Convert.ToDecimal(r.GetValue(ord), CultureInfo.InvariantCulture);

        public static double ReadDouble(DbDataReader r, int ord) =>
            r.GetFieldType(ord) == typeof(double) ? r.GetDouble(ord) : Convert.ToDouble(r.GetValue(ord), CultureInfo.InvariantCulture);

        public static float ReadFloat(DbDataReader r, int ord) =>
            r.GetFieldType(ord) == typeof(float) ? r.GetFloat(ord) : Convert.ToSingle(r.GetValue(ord), CultureInfo.InvariantCulture);

        public static string ReadString(DbDataReader r, int ord) =>
            r.GetFieldType(ord) == typeof(string)
                ? r.GetString(ord)
                : Convert.ToString(r.GetValue(ord), CultureInfo.InvariantCulture) ?? string.Empty;

        public static Guid ReadGuid(DbDataReader r, int ord)
        {
            if (r.GetFieldType(ord) == typeof(Guid)) return r.GetGuid(ord);
            var v = r.GetValue(ord);
            if (v is Guid g) return g;
            return Guid.Parse(v.ToString()!);
        }

        public static DateTime ReadDateTime(DbDataReader r, int ord)
        {
            if (r.GetFieldType(ord) == typeof(DateTime)) return r.GetDateTime(ord);
            var v = r.GetValue(ord);
            if (v is DateTime dt) return dt;
            return Convert.ToDateTime(v, CultureInfo.InvariantCulture);
        }

        public static DateTimeOffset ReadDateTimeOffset(DbDataReader r, int ord)
        {
            if (r.GetFieldType(ord) == typeof(DateTime))
                return new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(ord), DateTimeKind.Utc));
            var v = r.GetValue(ord);
            if (v is DateTimeOffset dto) return dto;
            var dt = v is DateTime d ? d : Convert.ToDateTime(v, CultureInfo.InvariantCulture);
            return new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
        }

#if NET8_0_OR_GREATER
        public static DateOnly ReadDateOnly(DbDataReader r, int ord)
        {
            var v = r.GetValue(ord);
            if (v is DateOnly d) return d;
            if (v is DateTime dt) return DateOnly.FromDateTime(dt);
            return DateOnly.Parse(v.ToString()!, CultureInfo.InvariantCulture);
        }
#endif

        public static byte[] ReadBytes(DbDataReader r, int ord) => (byte[])r.GetValue(ord);

        public static object ConvertKeyValue(object val, Type targetType)
        {
            if (val.GetType() == targetType)
                return val;
            if (targetType == typeof(Guid))
                return val is Guid g ? g : Guid.Parse(val.ToString()!);
            return Convert.ChangeType(val, targetType, CultureInfo.InvariantCulture);
        }

        /// <summary>Converts a scalar result (MIN/MAX/SUM/AVG) to <typeparamref name="T"/>; SQL NULL becomes <c>default</c>.</summary>
        public static T ConvertScalar<T>(object? value)
        {
            if (value == null || value is DBNull)
                return default!;

            var target = TypeMap.UnwrapNullable(typeof(T));
            if (target.IsEnum)
                return (T)Enum.ToObject(target, Convert.ToInt64(value, CultureInfo.InvariantCulture));
            return (T)ConvertKeyValue(value, target);
        }

        public static T ReadScalar<T>(DbDataReader r, int ord)
        {
            if (r.IsDBNull(ord))
                return default!;

            var target = TypeMap.UnwrapNullable(typeof(T));
            object result;
            if (target == typeof(int)) result = ReadInt32(r, ord);
            else if (target == typeof(long)) result = ReadInt64(r, ord);
            else if (target == typeof(short)) result = ReadInt16(r, ord);
            else if (target == typeof(byte)) result = ReadByte(r, ord);
            else if (target == typeof(bool)) result = ReadBool(r, ord);
            else if (target == typeof(decimal)) result = ReadDecimal(r, ord);
            else if (target == typeof(double)) result = ReadDouble(r, ord);
            else if (target == typeof(float)) result = ReadFloat(r, ord);
            else if (target == typeof(string)) result = ReadString(r, ord);
            else if (target == typeof(Guid)) result = ReadGuid(r, ord);
            else if (target == typeof(DateTime)) result = ReadDateTime(r, ord);
            else if (target == typeof(DateTimeOffset)) result = ReadDateTimeOffset(r, ord);
#if NET8_0_OR_GREATER
            else if (target == typeof(DateOnly)) result = ReadDateOnly(r, ord);
#endif
            else if (target == typeof(byte[])) result = ReadBytes(r, ord);
            else if (target.IsEnum) result = Enum.ToObject(target, ReadInt64(r, ord));
            else result = Convert.ChangeType(r.GetValue(ord), target, CultureInfo.InvariantCulture);

            return (T)result;
        }
    }
}
