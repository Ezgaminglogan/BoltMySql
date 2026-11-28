using System;

namespace BoltMySql
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
    public sealed class TableAttribute : Attribute
    {
        public string Name { get; }

        public TableAttribute(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Table name cannot be null or empty.", nameof(name));
            Name = name;
        }
    }

    [AttributeUsage(AttributeTargets.Property, Inherited = true)]
    public sealed class ColumnAttribute : Attribute
    {
        public string Name { get; }

        public ColumnAttribute(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Column name cannot be null or empty.", nameof(name));
            Name = name;
        }
    }

    [AttributeUsage(AttributeTargets.Property, Inherited = true)]
    public sealed class KeyAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Property, Inherited = true)]
    public sealed class AutoIncrementAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Property, Inherited = true)]
    public sealed class RequiredAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Property, Inherited = true)]
    public sealed class MaxLengthAttribute : Attribute
    {
        public int Length { get; }

        public MaxLengthAttribute(int length)
        {
            if (length <= 0)
                throw new ArgumentOutOfRangeException(nameof(length), "MaxLength must be greater than zero.");
            Length = length;
        }
    }

    [AttributeUsage(AttributeTargets.Property, Inherited = true)]
    public sealed class TextAttribute : Attribute
    {
        public bool Long { get; set; }
    }

    [AttributeUsage(AttributeTargets.Property, Inherited = true)]
    public sealed class PrecisionAttribute : Attribute
    {
        public int Precision { get; }
        public int Scale { get; }

        public PrecisionAttribute(int precision, int scale)
        {
            if (precision <= 0 || precision > 65)
                throw new ArgumentOutOfRangeException(nameof(precision), "Precision must be between 1 and 65.");
            if (scale < 0 || scale > precision || scale > 30)
                throw new ArgumentOutOfRangeException(nameof(scale), "Scale must be between 0 and min(precision, 30).");
            Precision = precision;
            Scale = scale;
        }
    }

    [AttributeUsage(AttributeTargets.Property, Inherited = true)]
    public sealed class IndexAttribute : Attribute
    {
        public string? Name { get; }

        public IndexAttribute(string? name = null)
        {
            Name = name;
        }
    }

    [AttributeUsage(AttributeTargets.Property, Inherited = true)]
    public sealed class UniqueIndexAttribute : Attribute
    {
        public string? Name { get; }

        public UniqueIndexAttribute(string? name = null)
        {
            Name = name;
        }
    }

    /// <summary>
    /// Marks a column as a foreign key to <see cref="Principal"/>'s [Key].
    /// <c>EnsureTableAsync</c> adds the constraint (never cascades, never drops) and <c>Include</c> uses it to load related rows.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, Inherited = true)]
    public sealed class ForeignKeyAttribute : Attribute
    {
        public Type Principal { get; }

        public ForeignKeyAttribute(Type principal)
        {
            Principal = principal ?? throw new ArgumentNullException(nameof(principal));
        }
    }

    [AttributeUsage(AttributeTargets.Property, Inherited = true)]
    public sealed class IgnoreAttribute : Attribute
    {
    }
}
