using System;
using System.Text.RegularExpressions;

namespace BoltMySql.Sql
{
    internal static class SqlDialect
    {
        public const char LikeEscapeChar = '!';

        private static readonly Regex ValidIdentifierRegex =
            new Regex("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static string ValidateIdentifier(string identifier, string kind)
        {
            if (string.IsNullOrEmpty(identifier) || !ValidIdentifierRegex.IsMatch(identifier))
            {
                throw new ArgumentException(
                    $"Invalid SQL {kind} identifier '{identifier}'. Identifiers must match ^[A-Za-z_][A-Za-z0-9_]*$.",
                    nameof(identifier));
            }

            return identifier;
        }

        public static string QuoteIdentifier(string identifier, string kind = "identifier")
        {
            ValidateIdentifier(identifier, kind);
            return "`" + identifier + "`";
        }

        public static string ParamName(int index) => "@p" + index;

        /// <summary>
        /// Escapes LIKE wildcards (%, _), the escape character (!), and backslashes (\)
        /// for use with <c>LIKE @pN ESCAPE '!'</c>.
        /// </summary>
        public static string EscapeLike(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            return value
                .Replace("!", "!!")
                .Replace("\\", "!\\")
                .Replace("%", "!%")
                .Replace("_", "!_");
        }
    }
}
