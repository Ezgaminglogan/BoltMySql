using Microsoft.EntityFrameworkCore;

namespace BoltMySql.Benchmarks;

// One POCO set shared by every contender: BoltMySql reads its own attributes, Dapper maps by column name,
// EF Core is configured in BenchDb below. Raw ADO.NET maps by hand.

[Table("bench_clients")]
public class BenchClient
{
    [Key, AutoIncrement] public long Id { get; set; }
    [Required, MaxLength(80)] public string Name { get; set; } = "";
    [Index] public int CenterId { get; set; }
    [Precision(18, 2)] public decimal Balance { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
}

[Table("bench_orders")]
public class BenchOrder
{
    [Key, AutoIncrement] public long Id { get; set; }
    [ForeignKey(typeof(BenchClient))] public long ClientId { get; set; }
    [Precision(18, 2)] public decimal Amount { get; set; }
}

public class ClientOrderRow
{
    public long ClientId { get; set; }
    public string Name { get; set; } = "";
    public decimal Amount { get; set; }
}

public sealed class BenchDb : DbContext
{
    public BenchDb(DbContextOptions<BenchDb> options) : base(options) { }

    public DbSet<BenchClient> Clients => Set<BenchClient>();
    public DbSet<BenchOrder> Orders => Set<BenchOrder>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<BenchClient>().ToTable("bench_clients").Property(x => x.Balance).HasPrecision(18, 2);
        b.Entity<BenchOrder>().ToTable("bench_orders").Property(x => x.Amount).HasPrecision(18, 2);
    }
}
