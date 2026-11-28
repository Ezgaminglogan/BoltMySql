using System;
using System.Reflection;

namespace BoltMySql.Mapping
{
    internal static class TypeMap
    {
        public static Type UnwrapNullable(Type type) => Nullable.GetUnderlyingType(type) ?? type;

        public static bool IsScalarType(Type type)
        {
            var u = UnwrapNullable(type);
            if (u.IsEnum || u.IsPrimitive)
                return true;

            if (u == typeof(string) ||
                u == typeof(decimal) ||
                u == typeof(Guid) ||
                u == typeof(DateTime) ||
                u == typeof(DateTimeOffset) ||
                u == typeof(byte[]))
                return true;

#if NET8_0_OR_GREATER
            if (u == typeof(DateOnly))
                return true;
#endif

            return false;
        }

        /// <summary>
        /// True for navigation properties: another entity (<c>Customer</c>) or a collection of them
        /// (<c>List&lt;Order&gt;</c>, <c>ICollection&lt;Order&gt;</c>, <c>IEnumerable&lt;Order&gt;</c>, ...). These are never columns.
        /// </summary>
        public static bool IsNavigation(Type type, out Type target, out bool isCollection)
        {
            target = type;
            isCollection = false;
            if (type == typeof(string) || type == typeof(byte[]) || type.IsArray || !type.IsClass && !type.IsInterface)
                return false;

            if (type.IsGenericType && type.GetGenericArguments().Length == 1)
            {
                var def = type.GetGenericTypeDefinition();
                var arg = type.GetGenericArguments()[0];
                if ((def == typeof(System.Collections.Generic.List<>) ||
                     def == typeof(System.Collections.Generic.ICollection<>) ||
                     def == typeof(System.Collections.Generic.IList<>) ||
                     def == typeof(System.Collections.Generic.IEnumerable<>) ||
                     def == typeof(System.Collections.Generic.IReadOnlyList<>) ||
                     def == typeof(System.Collections.Generic.IReadOnlyCollection<>)) &&
                    arg.IsClass && arg != typeof(string))
                {
                    target = arg;
                    isCollection = true;
                    return true;
                }
            }

            return type.IsClass && !type.IsGenericType;
        }

        public static bool IsAutoIncrementSupported(Type type)
        {
            var u = UnwrapNullable(type);
            return u == typeof(int) || u == typeof(long) || u == typeof(short);
        }

        public static string GetMySqlColumnType(PropertyInfo property, Type underlyingType)
        {
            if (underlyingType == typeof(int))
                return "INT";
            if (underlyingType == typeof(long))
                return "BIGINT";
            if (underlyingType == typeof(short))
                return "SMALLINT";
            if (underlyingType == typeof(byte))
                return "TINYINT UNSIGNED";
            if (underlyingType == typeof(bool))
                return "TINYINT(1)";
            if (underlyingType == typeof(decimal))
            {
                var precision = property.GetCustomAttribute<PrecisionAttribute>();
                return precision != null
                    ? $"DECIMAL({precision.Precision},{precision.Scale})"
                    : "DECIMAL(18,2)";
            }
            if (underlyingType == typeof(double))
                return "DOUBLE";
            if (underlyingType == typeof(float))
                return "FLOAT";
            if (underlyingType == typeof(string))
            {
                var textAttr = property.GetCustomAttribute<TextAttribute>();
                if (textAttr != null)
                    return textAttr.Long ? "LONGTEXT" : "TEXT";

                var maxLen = property.GetCustomAttribute<MaxLengthAttribute>();
                return maxLen != null ? $"VARCHAR({maxLen.Length})" : "VARCHAR(255)";
            }
            if (underlyingType == typeof(Guid))
                return "CHAR(36)";
            if (underlyingType == typeof(DateTime))
                return "DATETIME(6)";
            if (underlyingType == typeof(DateTimeOffset))
                return "DATETIME(6)";
#if NET8_0_OR_GREATER
            if (underlyingType == typeof(DateOnly))
                return "DATE";
#endif
            if (underlyingType.IsEnum)
            {
                // shortcut: ulong enums above long.MaxValue don't fit signed BIGINT; add BIGINT UNSIGNED if anyone needs it
                var e = Enum.GetUnderlyingType(underlyingType);
                return e == typeof(long) || e == typeof(ulong) || e == typeof(uint) ? "BIGINT" : "INT";
            }
            if (underlyingType == typeof(byte[]))
                return "LONGBLOB";

            throw new NotSupportedException(
                $"CLR type '{property.PropertyType.FullName}' on property '{property.DeclaringType?.Name}.{property.Name}' is not supported by BoltMySql.");
        }

        public static object ToDbValue(object? value)
        {
            if (value == null || value is DBNull)
                return DBNull.Value;

            if (value is Guid g)
                return g.ToString("D");

            if (value is DateTimeOffset dto)
                return dto.UtcDateTime;

#if NET8_0_OR_GREATER
            if (value is DateOnly d)
                return d.ToDateTime(TimeOnly.MinValue);
#endif

            var type = value.GetType();
            if (type.IsEnum)
                return Convert.ChangeType(value, Enum.GetUnderlyingType(type), System.Globalization.CultureInfo.InvariantCulture);

            return value;
        }
    }
}
