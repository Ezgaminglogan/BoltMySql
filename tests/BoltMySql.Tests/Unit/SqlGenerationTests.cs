using System.Linq.Expressions;
using BoltMySql.Sql;
using Xunit;

namespace BoltMySql.Tests.Unit;

public class SqlGenerationTests
{
    [Fact]
    public void BuildInsert_OmitsAutoIncrementKey_IdComesFromOkPacket()
    {
        var client = new Client { FullName = "Juan", Phone = "0917", Balance = 500m, CenterId = 2 };
        var frag = SqlBuilder.BuildInsert(client, out var hasAutoInc);

        Assert.True(hasAutoInc);
        Assert.StartsWith("INSERT INTO `clients` (", frag.Sql);
        Assert.DoesNotContain("`Id`", frag.Sql);
        Assert.EndsWith(")", frag.Sql); // id is read from the OK packet (LastInsertedId), no extra SELECT
        Assert.Equal(6, frag.Parameters.Count);
    }

    [Fact]
    public void BuildInsert_AutoGeneratesGuidKeyWhenEmpty()
    {
        var item = new GuidItem { Id = Guid.Empty, Title = "Test" };
        var frag = SqlBuilder.BuildInsert(item, out var hasAutoInc);

        Assert.False(hasAutoInc);
        Assert.NotEqual(Guid.Empty, item.Id);
        Assert.Contains("`Id`", frag.Sql);
        Assert.DoesNotContain("LAST_INSERT_ID", frag.Sql);
        Assert.Equal(item.Id.ToString("D"), frag.Parameters[0].Value);
    }

    [Fact]
    public void BuildInsertBatch_GeneratesMultiRowParameterizedValues()
    {
        var rows = new[]
        {
            new MigrationV1 { Name = "A" },
            new MigrationV1 { Name = "B" },
            new MigrationV1 { Name = "C" }
        };

        var frag = SqlBuilder.BuildInsertBatch(rows);

        Assert.Equal("INSERT INTO `migration_demo` (`Name`) VALUES (@p0), (@p1), (@p2)", frag.Sql);
        Assert.Equal(3, frag.Parameters.Count);
        Assert.Equal("A", frag.Parameters[0].Value);
        Assert.Equal("B", frag.Parameters[1].Value);
        Assert.Equal("C", frag.Parameters[2].Value);
    }

    [Fact]
    public void BuildSelect_WithOrderByAndPaging_ParameterizesLimitAndOffset()
    {
        var frag = SqlBuilder.BuildSelect<Loan>(
            where: x => x.CenterId == 3 && x.Status == LoanStatus.Active,
            orderBy: x => x.StartDate,
            descending: true,
            page: 2,
            pageSize: 25);

        Assert.Equal(
            "SELECT `Id`, `CenterId`, `Status`, `Principal`, `StartDate`, `PaidOffAtUtc` FROM `loans` " +
            "WHERE (`CenterId` = @p0 AND `Status` = @p1) ORDER BY `StartDate` DESC LIMIT @p2 OFFSET @p3",
            frag.Sql);
        Assert.Equal(4, frag.Parameters.Count);
        Assert.Equal(3, frag.Parameters[0].Value);
        Assert.Equal(1, frag.Parameters[1].Value);
        Assert.Equal(25, frag.Parameters[2].Value);
        Assert.Equal(25L, frag.Parameters[3].Value);
    }

    [Fact]
    public void BuildPatch_SupportsMultiColumnUpdatesAndDeduplicatesSameColumn()
    {
        var paidAt = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var patch = new PatchBuilder<Loan>()
            .Set(x => x.Status, LoanStatus.Pending)
            .Set(x => x.Status, LoanStatus.PaidOff)
            .Set(x => x.PaidOffAtUtc, paidAt);

        var frag = SqlBuilder.BuildPatch<Loan>(
            where: x => x.Id == 10 && x.Status == LoanStatus.Active,
            patch: patch);

        Assert.Equal(
            "UPDATE `loans` SET `Status` = @p0, `PaidOffAtUtc` = @p1 WHERE (`Id` = @p2 AND `Status` = @p3)",
            frag.Sql);
        Assert.Equal(4, frag.Parameters.Count);
        Assert.Equal((int)LoanStatus.PaidOff, frag.Parameters[0].Value);
        Assert.Equal(paidAt, frag.Parameters[1].Value);
        Assert.Equal(10L, frag.Parameters[2].Value);
        Assert.Equal((int)LoanStatus.Active, frag.Parameters[3].Value);
    }

    [Fact]
    public void BuildDelete_NeverEmitsTableAliasForMariaDbCompatibility()
    {
        var byId = SqlBuilder.BuildDeleteById<Client>(5L);
        Assert.Equal("DELETE FROM `clients` WHERE `Id` = @p0", byId.Sql);
        Assert.DoesNotContain(" AS ", byId.Sql, StringComparison.OrdinalIgnoreCase);

        var byWhere = SqlBuilder.BuildDeleteWhere<Client>(x => !x.IsActive);
        Assert.Equal("DELETE FROM `clients` WHERE `IsActive` = 0", byWhere.Sql);
        Assert.DoesNotContain(" AS ", byWhere.Sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildSum_UsesCoalesceZero()
    {
        var frag = SqlBuilder.BuildSum<Client>(x => x.Balance, x => x.IsActive);
        Assert.Equal("SELECT COALESCE(SUM(`Balance`), 0) FROM `clients` WHERE `IsActive` = 1", frag.Sql);
    }

    [Fact]
    public async Task BoltQuery_CombinesMultipleWhereClausesAndDelegatesToSession()
    {
        var fake = new RecordingSession();
        await fake.From<Loan>()
            .Where(x => x.CenterId == 7)
            .Where(x => x.Status == LoanStatus.Active)
            .OrderByDesc(x => x.StartDate)
            .Page(2, 10)
            .ToListAsync();

        Assert.NotNull(fake.LastWhere);
        var translated = WhereTranslator.Translate((Expression<Func<Loan, bool>>)fake.LastWhere!);
        Assert.Equal("(`CenterId` = @p0 AND `Status` = @p1)", translated.Sql);
        Assert.True(fake.LastDescending);
        Assert.Equal(2, fake.LastPage);
        Assert.Equal(10, fake.LastPageSize);
    }

    [Fact]
    public void ExtractRawParameters_HandlesAnonymousObjectsAndDictionaries()
    {
        var fromAnon = BoltSession.ExtractRawParameters(new { CenterId = 4, Status = LoanStatus.Active });
        Assert.Equal(2, fromAnon.Count);
        Assert.Contains(fromAnon, p => p.Name == "@CenterId" && (int)p.Value! == 4);
        Assert.Contains(fromAnon, p => p.Name == "@Status" && (int)p.Value! == 1);

        var fromDict = BoltSession.ExtractRawParameters(new Dictionary<string, object?>
        {
            ["id"] = 99L,
            ["@name"] = "Juan"
        });
        Assert.Contains(fromDict, p => p.Name == "@id" && (long)p.Value! == 99L);
        Assert.Contains(fromDict, p => p.Name == "@name" && (string)p.Value! == "Juan");
    }

    private sealed class RecordingSession : IBoltSession
    {
        public LambdaExpression? LastWhere { get; private set; }
        public bool LastDescending { get; private set; }
        public int? LastPage { get; private set; }
        public int? LastPageSize { get; private set; }

        public Task<List<T>> GetAsync<T>(
            Expression<Func<T, bool>>? where = null,
            Expression<Func<T, object>>? orderBy = null,
            bool descending = false,
            int? page = null,
            int? pageSize = null,
            CancellationToken ct = default)
        {
            LastWhere = where;
            LastDescending = descending;
            LastPage = page;
            LastPageSize = pageSize;
            return Task.FromResult(new List<T>());
        }

        public Task EnsureTableAsync<T>(CancellationToken ct = default) => Task.CompletedTask;
        public Task<long> InsertAsync<T>(T entity, CancellationToken ct = default) => Task.FromResult(0L);
        public Task<long> UpsertAsync<T>(T entity, CancellationToken ct = default) => Task.FromResult(0L);
        public Task<int> InsertManyAsync<T>(IEnumerable<T> entities, CancellationToken ct = default) => Task.FromResult(0);
        public Task<T?> FindAsync<T>(object id, CancellationToken ct = default) => Task.FromResult<T?>(default);
        public Task<T?> FirstOrDefaultAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default) => Task.FromResult<T?>(default);
        public Task<PagedResult<T>> GetPageAsync<T>(int page, int pageSize, Expression<Func<T, bool>>? where = null, Expression<Func<T, object>>? orderBy = null, bool descending = false, CancellationToken ct = default) =>
            Task.FromResult(new PagedResult<T>(Array.Empty<T>(), 0, page, pageSize));
        public Task<long> CountAsync<T>(Expression<Func<T, bool>>? where = null, CancellationToken ct = default) => Task.FromResult(0L);
        public Task<bool> ExistsAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default) => Task.FromResult(false);
        public Task<decimal> SumAsync<T>(Expression<Func<T, decimal>> selector, Expression<Func<T, bool>>? where = null, CancellationToken ct = default) => Task.FromResult(0m);
        public Task<int> UpdateAsync<T>(T entity, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> PatchAsync<T>(Expression<Func<T, bool>> where, Action<PatchBuilder<T>> set, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> DeleteAsync<T>(object id, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> DeleteWhereAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default) => Task.FromResult(0);
        public Task<List<T>> RawQueryAsync<T>(string sql, object? parameters = null, CancellationToken ct = default) => Task.FromResult(new List<T>());
        public Task<int> RawExecuteAsync(string sql, object? parameters = null, CancellationToken ct = default) => Task.FromResult(0);
    }
}
