using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MySqlConnector;

namespace BoltMySql.Benchmarks;

/// <summary>
/// Same queries, same data, same server for raw MySqlConnector (baseline), Dapper, EF Core + Pomelo, and BoltMySql.
/// Every contender opens a pooled connection per call, so all of them pay the same network round trip.
/// </summary>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class QueryBenchmarks
{
    private const int Centers = 10;
    private const int ClientsPerCenter = 100;
    private const int OrdersPerClient = 2;

    private string _serverCs = "";
    private string _cs = "";
    private string _database = "";
    private BoltDb _bolt = null!;
    private PooledDbContextFactory<BenchDb> _ef = null!;
    private long _id;
    private int _center;

    [GlobalSetup]
    public void Setup() => SetupAsync().GetAwaiter().GetResult();

    private async Task SetupAsync()
    {
        var baseCs = Environment.GetEnvironmentVariable("BOLTMYSQL_BENCH_DB")
                     ?? Environment.GetEnvironmentVariable("BOLTMYSQL_TEST_DB")
                     ?? throw new InvalidOperationException(
                         "Set BOLTMYSQL_BENCH_DB to an isolated MySQL/MariaDB server (a boltmysql_bench_* database is created and dropped).");

        _serverCs = new MySqlConnectionStringBuilder(baseCs) { Database = "" }.ConnectionString;
        _database = $"boltmysql_bench_{Guid.NewGuid():N}";
        await ExecAsync(_serverCs, $"CREATE DATABASE `{_database}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
        _cs = new MySqlConnectionStringBuilder(baseCs) { Database = _database }.ConnectionString;

        _bolt = new BoltDb(_cs);
        await _bolt.EnsureTableAsync<BenchClient>();
        await _bolt.EnsureTableAsync<BenchOrder>();

        var clients = Enumerable.Range(0, Centers * ClientsPerCenter)
            .Select(i => new BenchClient { Name = $"Client {i}", CenterId = i % Centers, Balance = i, IsActive = i % 3 != 0, CreatedAt = DateTime.UtcNow })
            .ToList();
        await _bolt.InsertManyAsync(clients);

        var ids = await _bolt.From<BenchClient>().Select(x => x.Id).ToListAsync();
        await _bolt.InsertManyAsync(ids.SelectMany(id => Enumerable.Range(0, OrdersPerClient).Select(n => new BenchOrder { ClientId = id, Amount = n + 1 })));

        _id = ids[ids.Count / 2];
        _center = 4;

        var options = new DbContextOptionsBuilder<BenchDb>().UseMySql(_cs, ServerVersion.AutoDetect(_cs)).Options;
        _ef = new PooledDbContextFactory<BenchDb>(options);
    }

    [GlobalCleanup]
    public void Cleanup() => ExecAsync(_serverCs, $"DROP DATABASE IF EXISTS `{_database}`").GetAwaiter().GetResult();

    private static async Task ExecAsync(string cs, string sql)
    {
        await using var conn = new MySqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = new MySqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static BenchClient ReadClient(MySqlDataReader r) => new()
    {
        Id = r.GetInt64(0), Name = r.GetString(1), CenterId = r.GetInt32(2),
        Balance = r.GetDecimal(3), IsActive = r.GetBoolean(4), CreatedAt = r.GetDateTime(5)
    };

    private const string ClientCols = "Id, Name, CenterId, Balance, IsActive, CreatedAt";
    private const string JoinSql =
        "SELECT c.Id AS ClientId, c.Name, o.Amount FROM bench_clients c INNER JOIN bench_orders o ON o.ClientId = c.Id WHERE c.CenterId = @center";

    // ---------------- Find one row by primary key ----------------

    [Benchmark(Baseline = true), BenchmarkCategory("FindById")]
    public async Task<BenchClient?> Raw_FindById()
    {
        await using var conn = new MySqlConnection(_cs);
        await conn.OpenAsync();
        await using var cmd = new MySqlCommand($"SELECT {ClientCols} FROM bench_clients WHERE Id = @id LIMIT 1", conn);
        cmd.Parameters.AddWithValue("@id", _id);
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync() ? ReadClient(r) : null;
    }

    [Benchmark, BenchmarkCategory("FindById")]
    public async Task<BenchClient?> Dapper_FindById()
    {
        await using var conn = new MySqlConnection(_cs);
        return await conn.QueryFirstOrDefaultAsync<BenchClient>($"SELECT {ClientCols} FROM bench_clients WHERE Id = @id LIMIT 1", new { id = _id });
    }

    [Benchmark, BenchmarkCategory("FindById")]
    public async Task<BenchClient?> EfCore_FindById()
    {
        await using var ctx = _ef.CreateDbContext();
        return await ctx.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == _id);
    }

    [Benchmark, BenchmarkCategory("FindById")]
    public Task<BenchClient?> Bolt_FindById() => _bolt.FindAsync<BenchClient>(_id);

    // ---------------- Filtered list (100 rows) ----------------

    [Benchmark(Baseline = true), BenchmarkCategory("List100")]
    public async Task<List<BenchClient>> Raw_List100()
    {
        await using var conn = new MySqlConnection(_cs);
        await conn.OpenAsync();
        await using var cmd = new MySqlCommand($"SELECT {ClientCols} FROM bench_clients WHERE CenterId = @c", conn);
        cmd.Parameters.AddWithValue("@c", _center);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<BenchClient>();
        while (await r.ReadAsync())
            list.Add(ReadClient(r));
        return list;
    }

    [Benchmark, BenchmarkCategory("List100")]
    public async Task<List<BenchClient>> Dapper_List100()
    {
        await using var conn = new MySqlConnection(_cs);
        return (await conn.QueryAsync<BenchClient>($"SELECT {ClientCols} FROM bench_clients WHERE CenterId = @c", new { c = _center })).AsList();
    }

    [Benchmark, BenchmarkCategory("List100")]
    public async Task<List<BenchClient>> EfCore_List100()
    {
        await using var ctx = _ef.CreateDbContext();
        return await ctx.Clients.AsNoTracking().Where(c => c.CenterId == _center).ToListAsync();
    }

    [Benchmark, BenchmarkCategory("List100")]
    public Task<List<BenchClient>> Bolt_List100() => _bolt.GetAsync<BenchClient>(x => x.CenterId == _center);

    // ---------------- Join projected into a DTO (200 rows) ----------------

    [Benchmark(Baseline = true), BenchmarkCategory("Join200")]
    public async Task<List<ClientOrderRow>> Raw_Join200()
    {
        await using var conn = new MySqlConnection(_cs);
        await conn.OpenAsync();
        await using var cmd = new MySqlCommand(JoinSql, conn);
        cmd.Parameters.AddWithValue("@center", _center);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<ClientOrderRow>();
        while (await r.ReadAsync())
            list.Add(new ClientOrderRow { ClientId = r.GetInt64(0), Name = r.GetString(1), Amount = r.GetDecimal(2) });
        return list;
    }

    [Benchmark, BenchmarkCategory("Join200")]
    public async Task<List<ClientOrderRow>> Dapper_Join200()
    {
        await using var conn = new MySqlConnection(_cs);
        return (await conn.QueryAsync<ClientOrderRow>(JoinSql, new { center = _center })).AsList();
    }

    [Benchmark, BenchmarkCategory("Join200")]
    public async Task<List<ClientOrderRow>> EfCore_Join200()
    {
        await using var ctx = _ef.CreateDbContext();
        return await (from c in ctx.Clients.AsNoTracking()
                      where c.CenterId == _center
                      join o in ctx.Orders on c.Id equals o.ClientId
                      select new ClientOrderRow { ClientId = c.Id, Name = c.Name, Amount = o.Amount }).ToListAsync();
    }

    [Benchmark, BenchmarkCategory("Join200")]
    public Task<List<ClientOrderRow>> Bolt_Join200() =>
        _bolt.From<BenchClient>()
            .Where(c => c.CenterId == _center)
            .Join<BenchOrder>((c, o) => o.ClientId == c.Id)
            .Select((c, o) => new ClientOrderRow { ClientId = c.Id, Name = c.Name, Amount = o.Amount })
            .ToListAsync();

    // ---------------- Insert one row ----------------

    [Benchmark(Baseline = true), BenchmarkCategory("Insert")]
    public async Task<long> Raw_Insert()
    {
        await using var conn = new MySqlConnection(_cs);
        await conn.OpenAsync();
        await using var cmd = new MySqlCommand(
            "INSERT INTO bench_clients (Name, CenterId, Balance, IsActive, CreatedAt) VALUES (@n, @c, @b, @a, @t); SELECT LAST_INSERT_ID();", conn);
        cmd.Parameters.AddWithValue("@n", "Raw");
        cmd.Parameters.AddWithValue("@c", 99);
        cmd.Parameters.AddWithValue("@b", 1m);
        cmd.Parameters.AddWithValue("@a", true);
        cmd.Parameters.AddWithValue("@t", DateTime.UtcNow);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    [Benchmark, BenchmarkCategory("Insert")]
    public async Task<long> Dapper_Insert()
    {
        await using var conn = new MySqlConnection(_cs);
        return await conn.ExecuteScalarAsync<long>(
            "INSERT INTO bench_clients (Name, CenterId, Balance, IsActive, CreatedAt) VALUES (@Name, @CenterId, @Balance, @IsActive, @CreatedAt); SELECT LAST_INSERT_ID();",
            new BenchClient { Name = "Dapper", CenterId = 99, Balance = 1m, IsActive = true, CreatedAt = DateTime.UtcNow });
    }

    [Benchmark, BenchmarkCategory("Insert")]
    public async Task<long> EfCore_Insert()
    {
        await using var ctx = _ef.CreateDbContext();
        var c = new BenchClient { Name = "Ef", CenterId = 99, Balance = 1m, IsActive = true, CreatedAt = DateTime.UtcNow };
        ctx.Clients.Add(c);
        await ctx.SaveChangesAsync();
        return c.Id;
    }

    [Benchmark, BenchmarkCategory("Insert")]
    public Task<long> Bolt_Insert() =>
        _bolt.InsertAsync(new BenchClient { Name = "Bolt", CenterId = 99, Balance = 1m, IsActive = true, CreatedAt = DateTime.UtcNow });
}
