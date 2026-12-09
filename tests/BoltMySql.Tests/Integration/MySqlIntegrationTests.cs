using MySqlConnector;
using Xunit;

namespace BoltMySql.Tests.Integration;

public sealed class MySqlFactAttribute : FactAttribute
{
    public MySqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOLTMYSQL_TEST_DB")))
        {
            Skip = "Set BOLTMYSQL_TEST_DB environment variable to run live MariaDB/MySQL integration tests.";
        }
    }
}

public sealed class IsolatedMySqlFixture : IAsyncLifetime
{
    private string? _serverConnectionString;
    private string? _databaseName;

    public BoltDb? Db { get; private set; }

    public async Task InitializeAsync()
    {
        var baseCs = Environment.GetEnvironmentVariable("BOLTMYSQL_TEST_DB");
        if (string.IsNullOrWhiteSpace(baseCs))
            return;

        var csb = new MySqlConnectionStringBuilder(baseCs) { Database = string.Empty };
        _serverConnectionString = csb.ConnectionString;
        _databaseName = $"boltmysql_test_{Guid.NewGuid():N}";

        await using (var conn = new MySqlConnection(_serverConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;";
            await cmd.ExecuteNonQueryAsync();
        }

        csb.Database = _databaseName;
        Db = new BoltDb(csb.ConnectionString);
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_serverConnectionString) || string.IsNullOrWhiteSpace(_databaseName))
            return;

        await using var conn = new MySqlConnection(_serverConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"DROP DATABASE IF EXISTS `{_databaseName}`;";
        await cmd.ExecuteNonQueryAsync();
    }
}

public class MySqlIntegrationTests : IClassFixture<IsolatedMySqlFixture>
{
    private readonly IsolatedMySqlFixture _fixture;

    public MySqlIntegrationTests(IsolatedMySqlFixture fixture) => _fixture = fixture;

    [MySqlFact]
    public async Task EnsureTable_IsIdempotentAndAdditiveWithoutDataLoss()
    {
        var db = _fixture.Db!;
        await db.EnsureTableAsync<MigrationV1>();
        await db.EnsureTableAsync<MigrationV1>(); // idempotent

        var id = await db.InsertAsync(new MigrationV1 { Name = "Existing Row" });
        Assert.True(id > 0);

        await db.EnsureTableAsync<MigrationV2>();
        var upgraded = await db.FindAsync<MigrationV2>(id);

        Assert.NotNull(upgraded);
        Assert.Equal("Existing Row", upgraded!.Name);
        Assert.Null(upgraded.Code);
        Assert.Equal(0, upgraded.Score);
    }

    [MySqlFact]
    public async Task FluentQueries_Upsert_Join_Select_Aggregates_DateParts()
    {
        var db = _fixture.Db!;
        await db.EnsureTableAsync<Client>();
        await db.EnsureTableAsync<Loan>();
        const int center = 9001;

        var client = new Client { FullName = "Upsert Me", Phone = "09-9001", CenterId = center, Balance = 10m };
        var id = await db.UpsertAsync(client);
        Assert.True(id > 0);
        Assert.Equal(id, client.Id);

        client.Balance = 25m;
        Assert.Equal(id, await db.UpsertAsync(client)); // updates the same row, returns its id
        Assert.Equal(25m, (await db.FindAsync<Client>(id))!.Balance);
        Assert.Equal(id, await db.UpsertAsync(client)); // no column changes: the id must still come back

        await db.InsertManyAsync(new[]
        {
            new Loan { CenterId = center, Status = LoanStatus.Active, Principal = 100m, StartDate = new DateTime(2026, 3, 1) },
            new Loan { CenterId = center, Status = LoanStatus.Active, Principal = 300m, StartDate = new DateTime(2025, 7, 1) }
        });

        var loans = db.From<Loan>().Where(x => x.CenterId == center);
        Assert.Equal(300m, await loans.MaxAsync(x => x.Principal));
        Assert.Equal(200m, await loans.AvgAsync(x => x.Principal));
        Assert.Equal(1, await db.From<Loan>().Where(x => x.CenterId == center && x.StartDate.Year == 2026).CountAsync());

        var rows = await db.From<Loan>()
            .Where(l => l.CenterId == center)
            .Join<Client>((l, c) => l.CenterId == c.CenterId)
            .OrderByDesc((l, c) => l.Principal)
            .Select((l, c) => new { l.Principal, c.FullName, Year = l.StartDate.Year })
            .ToListAsync();

        Assert.Equal(2, rows.Count);
        Assert.Equal(300m, rows[0].Principal);
        Assert.Equal("Upsert Me", rows[0].FullName);
        Assert.Equal(2025, rows[0].Year);
    }

    [MySqlFact]
    public async Task ForeignKeys_AreEnforced_AndIncludeLoadsBothDirections()
    {
        var db = _fixture.Db!;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.EnsureTableAsync<Order>()); // customers missing
        await db.EnsureTableAsync<Customer>();
        await db.EnsureTableAsync<Order>();
        await db.EnsureTableAsync<Order>(); // idempotent: constraint not re-added

        var ana = new Customer { Name = "Ana" };
        var ben = new Customer { Name = "Ben" };
        await db.InsertAsync(ana);
        await db.InsertAsync(ben);
        await db.InsertManyAsync(new[]
        {
            new Order { CustomerId = ana.Id, Amount = 5m },
            new Order { CustomerId = ana.Id, Amount = 6m }
        });

        // RESTRICT: an order for a customer that doesn't exist is rejected by the server
        await Assert.ThrowsAsync<MySqlException>(() => db.InsertAsync(new Order { CustomerId = 999_999, Amount = 1m }));

        var customers = await db.From<Customer>().Include(c => c.Orders).OrderBy(c => c.Name).ToListAsync();
        Assert.Equal(2, customers[0].Orders.Count);
        Assert.Empty(customers[1].Orders);

        var orders = await db.From<Order>().Include(o => o.Customer).ToListAsync();
        Assert.All(orders, o => Assert.Equal("Ana", o.Customer!.Name));
    }

    [MySqlFact]
    public async Task FullCrud_Paging_Aggregates_Patch_AndDeleteWhere()
    {
        var db = _fixture.Db!;
        await db.EnsureTableAsync<Client>();

        var insertedId = await db.InsertAsync(new Client
        {
            FullName = "Juan Dela Cruz",
            Phone = "09170000001",
            Balance = 1500.50m,
            CenterId = 7,
            IsActive = true
        });
        Assert.True(insertedId > 0);

        var found = await db.FindAsync<Client>(insertedId);
        Assert.NotNull(found);
        Assert.Equal("Juan Dela Cruz", found!.FullName);

        var batchCount = await db.InsertManyAsync(new[]
        {
            new Client { FullName = "Maria Santos", Phone = "09170000002", Balance = 500m, CenterId = 7, IsActive = true },
            new Client { FullName = "100%_Literal", Phone = "09170000003", Balance = 250m, CenterId = 7, IsActive = false }
        });
        Assert.Equal(2, batchCount);

        // Verify LIKE wildcard escaping against real MySQL/MariaDB
        var literalMatches = await db.GetAsync<Client>(x => x.FullName.Contains("100%_"));
        Assert.Single(literalMatches);
        Assert.Equal("100%_Literal", literalMatches[0].FullName);

        // Aggregates & Paging
        Assert.Equal(3, await db.CountAsync<Client>(x => x.CenterId == 7));
        Assert.True(await db.ExistsAsync<Client>(x => x.Phone == "09170000002"));
        Assert.Equal(2250.50m, await db.SumAsync<Client>(x => x.Balance, x => x.CenterId == 7));

        var page1 = await db.From<Client>()
            .Where(x => x.CenterId == 7)
            .OrderBy(x => x.FullName)
            .Page(1, 2)
            .ToPageAsync();
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(2, page1.Items.Count);

        // Patch & Update
        var patched = await db.PatchAsync<Client>(
            x => x.Id == insertedId,
            s => s.Set(x => x.Balance, 2000m));
        Assert.Equal(1, patched);
        Assert.Equal(2000m, (await db.FindAsync<Client>(insertedId))!.Balance);

        // DeleteWhere (MariaDB 10.4 safe)
        var deleted = await db.DeleteWhereAsync<Client>(x => x.CenterId == 7 && !x.IsActive);
        Assert.Equal(1, deleted);
        Assert.Equal(2, await db.CountAsync<Client>(x => x.CenterId == 7));
    }

    [MySqlFact]
    public async Task TransactionAsync_CommitsOnSuccessAndRollsBackOnError()
    {
        var db = _fixture.Db!;
        await db.EnsureTableAsync<GuidItem>();

        var committedId = await db.TransactionAsync(async tx =>
        {
            var item = new GuidItem { Title = "Committed" };
            await tx.InsertAsync(item);
            return item.Id;
        });
        Assert.NotNull(await db.FindAsync<GuidItem>(committedId));

        Guid rolledBackId = Guid.Empty;
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await db.TransactionAsync(async tx =>
            {
                var item = new GuidItem { Title = "RolledBack" };
                await tx.InsertAsync(item);
                rolledBackId = item.Id;
                throw new InvalidOperationException("Force rollback");
            });
        });

        Assert.NotEqual(Guid.Empty, rolledBackId);
        Assert.Null(await db.FindAsync<GuidItem>(rolledBackId));
    }

    [MySqlFact]
    public async Task ParallelConcurrency_20TasksReadAndWriteWithoutErrors()
    {
        var db = _fixture.Db!;
        await db.EnsureTableAsync<Loan>();

        var tasks = Enumerable.Range(1, 20).Select(async i =>
        {
            var loan = new Loan
            {
                CenterId = 100 + (i % 4),
                Status = LoanStatus.Active,
                Principal = 1000m * i,
                StartDate = DateTime.UtcNow
            };
            var id = await db.InsertAsync(loan);
            var loaded = await db.FindAsync<Loan>(id);
            Assert.NotNull(loaded);
            Assert.Equal(1000m * i, loaded!.Principal);
        });

        await Task.WhenAll(tasks);
        Assert.True(await db.CountAsync<Loan>(x => x.Status == LoanStatus.Active) >= 20);
    }
}
