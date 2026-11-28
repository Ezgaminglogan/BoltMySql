using System.Data;
using BoltMySql.Sql;
using Xunit;

namespace BoltMySql.Tests.Unit;

public class FluentQueryTests
{
    private const string LoanCols = "`Id`, `CenterId`, `Status`, `Principal`, `StartDate`, `PaidOffAtUtc`";

    // ---------- single-table parity ----------

    [Fact]
    public async Task ToListAsync_ProducesSameSqlAsLegacyBuilder()
    {
        var s = new SqlCaptureSession();
        await s.From<Client>().Where(x => x.CenterId == 1).OrderByDesc(x => x.FullName).Page(2, 10).ToListAsync();

        var legacy = SqlBuilder.BuildSelect<Client>(x => x.CenterId == 1, x => x.FullName, true, 2, 10);
        Assert.Equal(legacy.Sql, s.LastSql);
    }

    [Fact]
    public async Task ExistsAndFirstOrDefault_UseLimitOne()
    {
        var s = new SqlCaptureSession { NextScalar = 1L };
        Assert.True(await s.From<Client>().Where(x => x.IsActive).ExistsAsync());
        Assert.Equal("SELECT 1 FROM `clients` WHERE `IsActive` = 1 LIMIT 1", s.LastSql);

        await s.From<Loan>().OrderBy(x => x.StartDate).FirstOrDefaultAsync();
        Assert.Equal($"SELECT {LoanCols} FROM `loans` ORDER BY `StartDate` ASC LIMIT 1", s.LastSql);
    }

    // ---------- aggregates ----------

    [Fact]
    public async Task MaxAsync_TranslatesAndConvertsResult()
    {
        var s = new SqlCaptureSession { NextScalar = 42 };
        var max = await s.From<Client>().Where(x => x.IsActive).MaxAsync(x => x.CenterId);

        Assert.Equal(42, max);
        Assert.Equal("SELECT MAX(`CenterId`) FROM `clients` WHERE `IsActive` = 1", s.LastSql);
    }

    [Fact]
    public async Task MinAsync_OverNoRows_ReturnsDefault()
    {
        var s = new SqlCaptureSession { NextScalar = DBNull.Value };
        Assert.Equal(0, await s.From<Client>().MinAsync(x => x.CenterId));
        Assert.Equal("SELECT MIN(`CenterId`) FROM `clients`", s.LastSql);
    }

    [Fact]
    public async Task AvgAsync_ReturnsDecimal()
    {
        var s = new SqlCaptureSession { NextScalar = 12.5m };
        Assert.Equal(12.5m, await s.From<Client>().AvgAsync(x => x.Balance));
        Assert.Equal("SELECT AVG(`Balance`) FROM `clients`", s.LastSql);
    }

    [Fact]
    public async Task SumAsync_OnIntColumn_ConvertsDecimalScalar()
    {
        var s = new SqlCaptureSession { NextScalar = 7m };
        Assert.Equal(7, await s.From<Client>().SumAsync(x => x.CenterId));
        Assert.Equal("SELECT COALESCE(SUM(`CenterId`), 0) FROM `clients`", s.LastSql);
    }

    // ---------- ordering ----------

    [Fact]
    public async Task ThenBy_AddsSecondaryOrderingAndKeepsParameterOrder()
    {
        var s = new SqlCaptureSession();
        await s.From<Loan>()
            .Where(x => x.CenterId == 7)
            .OrderBy(x => x.CenterId)
            .ThenByDesc(x => x.StartDate)
            .Page(2, 10)
            .ToListAsync();

        Assert.Equal(
            $"SELECT {LoanCols} FROM `loans` WHERE `CenterId` = @p0 ORDER BY `CenterId` ASC, `StartDate` DESC LIMIT @p1 OFFSET @p2",
            s.LastSql);
        Assert.Equal(new object?[] { 7, 10, 10L }, s.LastParams.Select(p => p.Value).ToArray());
    }

    [Fact]
    public async Task ThenBy_WithoutOrderBy_ActsAsOrderBy()
    {
        var s = new SqlCaptureSession();
        await s.From<Loan>().ThenBy(x => x.Principal).ToListAsync();
        Assert.Equal($"SELECT {LoanCols} FROM `loans` ORDER BY `Principal` ASC", s.LastSql);
    }

    // ---------- date parts ----------

    [Fact]
    public void DateParts_TranslateToMySqlFunctions()
    {
        var frag = WhereTranslator.Translate<Client>(x => x.CreatedAtUtc.Year == 2026 && x.CreatedAtUtc.Month >= 6);
        Assert.Equal("(YEAR(`CreatedAtUtc`) = @p0 AND MONTH(`CreatedAtUtc`) >= @p1)", frag.Sql);

        var nullable = WhereTranslator.Translate<Loan>(x => x.PaidOffAtUtc!.Value.Day == 1);
        Assert.Equal("DAY(`PaidOffAtUtc`) = @p0", nullable.Sql);
    }

    // ---------- projection ----------

    [Fact]
    public async Task Select_ReadsOnlyProjectedColumns()
    {
        var s = new SqlCaptureSession();
        await s.From<Client>()
            .Where(x => x.CenterId == 3)
            .Select(x => new ClientRow { Name = x.FullName, Year = x.CreatedAtUtc.Year })
            .ToListAsync();

        Assert.Equal("SELECT `FullName`, YEAR(`CreatedAtUtc`) FROM `clients` WHERE `CenterId` = @p0", s.LastSql);
    }

    [Fact]
    public async Task Select_MaterializesAnonymousTypeWithComputedMembers()
    {
        var table = new DataTable();
        table.Columns.Add("a", typeof(string));
        table.Columns.Add("b", typeof(int));
        table.Rows.Add("Juan", 2026);
        var s = new SqlCaptureSession { Rows = table };

        var rows = await s.From<Client>()
            .Select(x => new { x.FullName, Label = x.FullName + "!", Y = x.CreatedAtUtc.Year })
            .ToListAsync();

        Assert.Equal("SELECT `FullName`, YEAR(`CreatedAtUtc`) FROM `clients`", s.LastSql);
        Assert.Equal("Juan", rows[0].FullName);
        Assert.Equal("Juan!", rows[0].Label);
        Assert.Equal(2026, rows[0].Y);
    }

    [Fact]
    public void Select_WholeEntity_FailsClosed()
    {
        var s = new SqlCaptureSession();
        Assert.Throws<NotSupportedException>(() => s.From<Client>().Select(x => x));
    }

    // ---------- join ----------

    [Fact]
    public async Task Join_QualifiesColumnsAndCarriesFilters()
    {
        var s = new SqlCaptureSession();
        await s.From<Loan>()
            .Where(l => l.Status == LoanStatus.Active)
            .Join<Client>((l, c) => l.CenterId == c.CenterId)
            .Where((l, c) => c.IsActive)
            .OrderBy((l, c) => c.FullName)
            .Page(1, 20)
            .Select((l, c) => new { l.Id, c.FullName })
            .ToListAsync();

        Assert.Equal(
            "SELECT `loans`.`Id`, `clients`.`FullName` FROM `loans` INNER JOIN `clients` ON `loans`.`CenterId` = `clients`.`CenterId` " +
            "WHERE `loans`.`Status` = @p0 AND `clients`.`IsActive` = 1 ORDER BY `clients`.`FullName` ASC LIMIT @p1 OFFSET @p2",
            s.LastSql);
    }

    [Fact]
    public async Task Join_BindsAttackStringsAsParameters()
    {
        var s = new SqlCaptureSession { NextScalar = 0L };
        var attack = "' OR 1=1 --";
        await s.From<Loan>()
            .Join<Client>((l, c) => l.CenterId == c.CenterId)
            .Where((l, c) => c.FullName.Contains(attack))
            .CountAsync();

        Assert.Equal(
            "SELECT COUNT(*) FROM `loans` INNER JOIN `clients` ON `loans`.`CenterId` = `clients`.`CenterId` " +
            "WHERE `clients`.`FullName` LIKE @p0 ESCAPE '!'",
            s.LastSql);
        Assert.Equal("%' OR 1=1 --%", s.LastParams[0].Value);
    }

    [Fact]
    public void Join_SameTable_FailsClosed()
    {
        var s = new SqlCaptureSession();
        Assert.Throws<NotSupportedException>(() => s.From<Client>().Join<Client>((a, b) => a.Id == b.Id));
    }

    // ---------- upsert ----------

    [Fact]
    public void BuildUpsert_GuidKey_UpdatesNonKeyColumns()
    {
        var item = new GuidItem { Id = Guid.NewGuid(), Title = "A" };
        var frag = SqlBuilder.BuildUpsert(item, out var autoInc);

        Assert.False(autoInc);
        Assert.Equal(
            "INSERT INTO `guid_items` (`Id`, `Title`) VALUES (@p0, @p1) ON DUPLICATE KEY UPDATE `Title` = VALUES(`Title`)",
            frag.Sql);
    }

    [Fact]
    public void BuildUpsert_AutoIncrementKey_ReturnsExistingOrNewId()
    {
        var existing = SqlBuilder.BuildUpsert(new MigrationV1 { Id = 5, Name = "A" }, out var autoInc);
        Assert.True(autoInc);
        Assert.Equal(
            "INSERT INTO `migration_demo` (`Id`, `Name`) VALUES (@p0, @p1) ON DUPLICATE KEY UPDATE `Id` = LAST_INSERT_ID(`Id`), `Name` = VALUES(`Name`); SELECT LAST_INSERT_ID();",
            existing.Sql);

        var fresh = SqlBuilder.BuildUpsert(new MigrationV1 { Name = "B" }, out _);
        Assert.Equal(
            "INSERT INTO `migration_demo` (`Name`) VALUES (@p0) ON DUPLICATE KEY UPDATE `Id` = LAST_INSERT_ID(`Id`), `Name` = VALUES(`Name`); SELECT LAST_INSERT_ID();",
            fresh.Sql);
    }

    [Fact]
    public void BuildUpsert_WithoutKey_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => SqlBuilder.BuildUpsert(new NoKeyEntity { Name = "x" }, out _));
    }
}
