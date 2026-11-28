using System.Data;
using BoltMySql.Mapping;
using BoltMySql.Sql;
using Xunit;

namespace BoltMySql.Tests.Unit;

public class RelationshipTests
{
    private static DataTable Table(params (string Name, Type Type)[] cols)
    {
        var t = new DataTable();
        foreach (var (name, type) in cols)
            t.Columns.Add(name, type);
        return t;
    }

    private static DataTable Customers(params (long Id, string Name)[] rows)
    {
        var t = Table(("Id", typeof(long)), ("Name", typeof(string)));
        foreach (var r in rows) t.Rows.Add(r.Id, r.Name);
        return t;
    }

    private static DataTable Orders(params (long Id, long CustomerId, decimal Amount)[] rows)
    {
        var t = Table(("Id", typeof(long)), ("CustomerId", typeof(long)), ("Amount", typeof(decimal)));
        foreach (var r in rows) t.Rows.Add(r.Id, r.CustomerId, r.Amount);
        return t;
    }

    // ---------- mapping ----------

    [Fact]
    public void NavigationProperties_AreNotColumns()
    {
        Assert.Equal(new[] { "Id", "Name" }, EntityMap.For<Customer>().Columns.Select(c => c.ColumnName));
        Assert.Equal(new[] { "Id", "CustomerId", "Amount" }, EntityMap.For<Order>().Columns.Select(c => c.ColumnName));
    }

    // ---------- schema ----------

    [Fact]
    public void ForeignKeyConstraint_IsAddedWhenMissing()
    {
        var sql = SchemaBuilder.BuildAddMissingForeignKeysSql(EntityMap.For<Order>(), Array.Empty<string>());
        Assert.Equal(
            new[] { "ALTER TABLE `orders` ADD CONSTRAINT `FK_orders_CustomerId` FOREIGN KEY (`CustomerId`) REFERENCES `customers` (`Id`);" },
            sql);
    }

    [Fact]
    public void ForeignKeyConstraint_IsNotReAddedWhenPresent()
    {
        Assert.Empty(SchemaBuilder.BuildAddMissingForeignKeysSql(EntityMap.For<Order>(), new[] { "fk_orders_customerid" }));
    }

    [Fact]
    public void ConventionOnlyForeignKey_GetsNoConstraint()
    {
        Assert.Empty(SchemaBuilder.BuildAddMissingForeignKeysSql(EntityMap.For<Invoice>(), Array.Empty<string>()));
    }

    [Fact]
    public void ForeignKey_WithDifferentTypeThanPrincipalKey_IsRejected()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            SchemaBuilder.BuildAddMissingForeignKeysSql(EntityMap.For<BadFkOrder>(), Array.Empty<string>()));
        Assert.Contains("BIGINT", ex.Message);
    }

    // ---------- Include: one-to-many ----------

    [Fact]
    public async Task Include_Collection_LoadsChildrenWithOneInQuery()
    {
        var s = new SqlCaptureSession();
        s.Results.Enqueue(Customers((1, "A"), (2, "B"), (3, "C")));
        s.Results.Enqueue(Orders((10, 1, 5m), (11, 1, 6m), (12, 2, 7m)));

        var customers = await s.From<Customer>().Include(c => c.Orders).ToListAsync();

        Assert.Equal(2, s.Executed.Count);
        Assert.Equal("SELECT `Id`, `CustomerId`, `Amount` FROM `orders` WHERE `CustomerId` IN (@p0, @p1, @p2)", s.Executed[1].Sql);
        Assert.Equal(new object?[] { 1L, 2L, 3L }, s.Executed[1].Parameters.Select(p => p.Value).ToArray());
        Assert.Equal(new[] { 10L, 11L }, customers[0].Orders.Select(o => o.Id));
        Assert.Single(customers[1].Orders);
        Assert.NotNull(customers[2].Orders);
        Assert.Empty(customers[2].Orders);
    }

    [Fact]
    public async Task Include_Collection_ByNamingConvention()
    {
        var s = new SqlCaptureSession();
        s.Results.Enqueue(Customers((1, "A")));
        s.Results.Enqueue(Table(("Id", typeof(long)), ("CustomerId", typeof(long)), ("Total", typeof(decimal))));

        await s.From<Customer>().Include(c => c.Invoices).ToListAsync();

        Assert.Equal("SELECT `Id`, `CustomerId`, `Total` FROM `invoices` WHERE `CustomerId` IN (@p0)", s.Executed[1].Sql);
    }

    // ---------- Include: many-to-one ----------

    [Fact]
    public async Task Include_Reference_LoadsDistinctParents()
    {
        var s = new SqlCaptureSession();
        s.Results.Enqueue(Orders((10, 1, 5m), (11, 1, 6m), (12, 2, 7m)));
        s.Results.Enqueue(Customers((1, "A"), (2, "B")));

        var orders = await s.From<Order>().Include(o => o.Customer).ToListAsync();

        Assert.Equal("SELECT `Id`, `Name` FROM `customers` WHERE `Id` IN (@p0, @p1)", s.Executed[1].Sql);
        Assert.Equal("A", orders[0].Customer!.Name);
        Assert.Same(orders[0].Customer, orders[1].Customer);
        Assert.Equal("B", orders[2].Customer!.Name);
    }

    // ---------- edge cases ----------

    [Fact]
    public async Task Include_WithNoParentRows_RunsNoExtraQuery()
    {
        var s = new SqlCaptureSession();
        var result = await s.From<Customer>().Include(c => c.Orders).ToListAsync();
        Assert.Empty(result);
        Assert.Single(s.Executed);
    }

    [Fact]
    public async Task Include_AppliesToFirstOrDefaultAndPages()
    {
        var s = new SqlCaptureSession { NextScalar = 1L };
        s.Results.Enqueue(Customers((1, "A")));
        s.Results.Enqueue(Orders((10, 1, 5m)));

        var page = await s.From<Customer>().Include(c => c.Orders).Page(1, 10).ToPageAsync();
        Assert.Single(page.Items[0].Orders);
    }

    [Fact]
    public void Include_OnColumn_FailsClosed()
    {
        var s = new SqlCaptureSession();
        Assert.Throws<NotSupportedException>(() => s.From<Customer>().Include(c => c.Name));
    }

    [Fact]
    public void Include_WithoutAnyForeignKey_ExplainsTheFix()
    {
        var s = new SqlCaptureSession();
        var ex = Assert.Throws<InvalidOperationException>(() => s.From<Lonely>().Include(l => l.Clients));
        Assert.Contains("ForeignKey", ex.Message);
    }
}
