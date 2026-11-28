using BoltMySql;

namespace BoltMySql.Tests;

public enum LoanStatus
{
    Pending = 0,
    Active = 1,
    PaidOff = 2
}

[Table("clients")]
public class Client
{
    [Key, AutoIncrement]
    public long Id { get; set; }

    [Required, MaxLength(120), Index]
    public string FullName { get; set; } = "";

    [MaxLength(20), UniqueIndex]
    public string? Phone { get; set; }

    [Precision(18, 2)]
    public decimal Balance { get; set; }

    public int CenterId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    [Ignore]
    public string DisplayLabel => $"{FullName} ({Phone})";

    [Ignore]
    public string? TransientNote { get; set; }
}

[Table("loans")]
public class Loan
{
    [Key, AutoIncrement]
    public long Id { get; set; }

    public int CenterId { get; set; }
    public LoanStatus Status { get; set; }
    public decimal Principal { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? PaidOffAtUtc { get; set; }
}

[Table("guid_items")]
public class GuidItem
{
    [Key]
    public Guid Id { get; set; }

    [Required, MaxLength(80)]
    public string Title { get; set; } = "";
}

[Table("all_types")]
public class AllTypesEntity
{
    [Key, AutoIncrement]
    public long Id { get; set; }

    public int IntCol { get; set; }
    public int? NullableIntCol { get; set; }
    public short ShortCol { get; set; }
    public byte ByteCol { get; set; }
    public bool BoolCol { get; set; }
    public decimal DefaultDecimalCol { get; set; }

    [Precision(10, 4)]
    public decimal CustomDecimalCol { get; set; }

    public double DoubleCol { get; set; }
    public float FloatCol { get; set; }
    public string? DefaultStringCol { get; set; }

    [Required, MaxLength(50)]
    public string RequiredShortString { get; set; } = "";

    [Text]
    public string? Notes { get; set; }

    [Text(Long = true)]
    public string? LongPayload { get; set; }

    public Guid ExternalId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public DateOnly BirthDate { get; set; }
    public LoanStatus Status { get; set; }
    public byte[]? RawBlob { get; set; }
}

// Additive migration simulation models sharing the same table name
[Table("migration_demo")]
public class MigrationV1
{
    [Key, AutoIncrement]
    public long Id { get; set; }

    [Required, MaxLength(100)]
    public string Name { get; set; } = "";
}

[Table("migration_demo")]
public class MigrationV2
{
    [Key, AutoIncrement]
    public long Id { get; set; }

    [Required, MaxLength(100)]
    public string Name { get; set; } = "";

    [MaxLength(40), Index]
    public string? Code { get; set; }

    public int Score { get; set; }
}

[Table("clients; DROP TABLE users;--")]
public class MaliciousTableEntity
{
    [Key]
    public int Id { get; set; }
}

public class MaliciousColumnEntity
{
    [Key]
    public int Id { get; set; }

    [Column("name` OR 1=1--")]
    public string? Name { get; set; }
}

public class MaliciousIndexEntity
{
    [Key]
    public int Id { get; set; }

    [Index("ix_bad; DROP TABLE x")]
    public string? Name { get; set; }
}

public class DuplicateKeyEntity
{
    [Key]
    public int Id1 { get; set; }

    [Key]
    public int Id2 { get; set; }
}

public class InvalidAutoIncrementEntity
{
    [Key, AutoIncrement]
    public Guid Id { get; set; }
}
