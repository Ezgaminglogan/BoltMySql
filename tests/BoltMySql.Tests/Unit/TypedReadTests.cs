using System.Data;
using BoltMySql.Mapping;
using Xunit;

namespace BoltMySql.Tests.Unit;

public class TypedReadTests
{
    private static CountingReader ReaderOver(DataTable table)
    {
        var reader = new CountingReader(table.CreateDataReader());
        Assert.True(reader.Read());
        return reader;
    }

    [Fact]
    public void Reader_UsesTypedGetters_WhenColumnTypesMatch_NoBoxing()
    {
        var created = new DateTime(2026, 11, 29, 8, 30, 0);
        var t = new DataTable();
        t.Columns.Add("Id", typeof(long));
        t.Columns.Add("FullName", typeof(string));
        t.Columns.Add("Phone", typeof(string));
        t.Columns.Add("Balance", typeof(decimal));
        t.Columns.Add("CenterId", typeof(int));
        t.Columns.Add("IsActive", typeof(bool));
        t.Columns.Add("CreatedAtUtc", typeof(DateTime));
        t.Rows.Add(7L, "Juan", DBNull.Value, 12.5m, 3, true, created);

        var reader = ReaderOver(t);
        var c = CompiledMapper<Client>.Reader(reader, CompiledMapper<Client>.SelectOrdinals);

        Assert.Equal(0, reader.GetValueCalls);
        Assert.Equal((7L, "Juan", (string?)null, 12.5m, 3, true, created),
            (c.Id, c.FullName, c.Phone, c.Balance, c.CenterId, c.IsActive, c.CreatedAtUtc));
    }

    [Fact]
    public void Reader_EnumAndGuidAndNullable_UseTypedGetters()
    {
        var id = Guid.NewGuid();
        var g = new DataTable();
        g.Columns.Add("Id", typeof(Guid));
        g.Columns.Add("Title", typeof(string));
        g.Rows.Add(id, "A");
        var gr = ReaderOver(g);
        Assert.Equal(id, CompiledMapper<GuidItem>.Reader(gr, CompiledMapper<GuidItem>.SelectOrdinals).Id);
        Assert.Equal(0, gr.GetValueCalls);

        var l = new DataTable();
        l.Columns.Add("Id", typeof(long));
        l.Columns.Add("CenterId", typeof(int));
        l.Columns.Add("Status", typeof(int));          // MySQL INT for the enum
        l.Columns.Add("Principal", typeof(decimal));
        l.Columns.Add("StartDate", typeof(DateTime));
        l.Columns.Add("PaidOffAtUtc", typeof(DateTime));
        l.Rows.Add(1L, 2, 2, 100m, DateTime.Today, DateTime.Today);
        var lr = ReaderOver(l);
        var loan = CompiledMapper<Loan>.Reader(lr, CompiledMapper<Loan>.SelectOrdinals);
        Assert.Equal(LoanStatus.PaidOff, loan.Status);
        Assert.Equal(DateTime.Today, loan.PaidOffAtUtc);
        Assert.Equal(0, lr.GetValueCalls);
    }

    [Fact]
    public void Reader_FallsBackToConvert_WhenServerTypeDiffers()
    {
        // e.g. a RawQueryAsync with SUM()/CAST() returning DECIMAL/BIGINT into an int property
        var t = new DataTable();
        t.Columns.Add("Id", typeof(decimal));
        t.Columns.Add("CenterId", typeof(long));
        t.Columns.Add("IsActive", typeof(sbyte));
        t.Rows.Add(9m, 4L, (sbyte)1);

        var reader = ReaderOver(t);
        var c = CompiledMapper<Client>.Reader(reader, CompiledMapper<Client>.ResolveOrdinals(reader));

        Assert.Equal(9L, c.Id);
        Assert.Equal(4, c.CenterId);
        Assert.True(c.IsActive);
    }
    [Fact]
    public void RowMapper_ChecksColumnTypesOncePerResult_NotPerCell()
    {
        var t = new DataTable();
        t.Columns.Add("Id", typeof(long));
        t.Columns.Add("FullName", typeof(string));
        t.Columns.Add("Phone", typeof(string));
        t.Columns.Add("Balance", typeof(decimal));
        t.Columns.Add("CenterId", typeof(int));
        t.Columns.Add("IsActive", typeof(bool));
        t.Columns.Add("CreatedAtUtc", typeof(DateTime));
        for (var i = 1; i <= 50; i++)
            t.Rows.Add((long)i, "N" + i, DBNull.Value, 1m, i, true, DateTime.Today);

        var reader = new CountingReader(t.CreateDataReader());
        var map = CompiledMapper<Client>.RowMapper(CompiledMapper<Client>.SelectOrdinals);
        var rows = new List<Client>();
        while (reader.Read())
            rows.Add(map(reader));

        Assert.Equal(50, rows.Count);
        Assert.Equal((50L, "N50", 50), (rows[49].Id, rows[49].FullName, rows[49].CenterId));
        Assert.Equal(0, reader.GetValueCalls);
        Assert.True(reader.GetFieldTypeCalls <= t.Columns.Count, $"GetFieldType called {reader.GetFieldTypeCalls} times");
    }

    [Fact]
    public void RowMapper_FallsBackToConvert_WhenServerTypeDiffers()
    {
        var t = new DataTable();
        t.Columns.Add("Id", typeof(decimal));
        t.Columns.Add("CenterId", typeof(long));
        t.Columns.Add("IsActive", typeof(sbyte));
        t.Rows.Add(9m, 4L, (sbyte)1);

        var reader = new CountingReader(t.CreateDataReader());
        Assert.True(reader.Read());
        var c = CompiledMapper<Client>.RowMapper(CompiledMapper<Client>.ResolveOrdinals(reader))(reader);

        Assert.Equal((9L, 4, true), (c.Id, c.CenterId, c.IsActive));
    }
}
