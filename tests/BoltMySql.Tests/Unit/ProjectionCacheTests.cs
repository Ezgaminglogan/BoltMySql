using System.Data;
using System.Linq.Expressions;
using BoltMySql.Mapping;
using BoltMySql.Sql;
using Xunit;

namespace BoltMySql.Tests.Unit;

public class ProjectionCacheTests
{
    private static readonly EntityMap[] ClientMap = { EntityMap.For<Client>() };

    private static Expression<Func<Client, ClientRow>> Shape() =>
        x => new ClientRow { Name = x.FullName, Year = x.CreatedAtUtc.Year };

    [Fact]
    public void SameProjectionShape_ReusesCompiledMaterializer()
    {
        var first = WhereTranslator.BuildProjection<ClientRow>(Shape(), ClientMap, false);
        var second = WhereTranslator.BuildProjection<ClientRow>(Shape(), ClientMap, false);

        Assert.Equal(first.SelectSql, second.SelectSql);
        Assert.Same(first.Map, second.Map);
    }

    [Fact]
    public void ProjectionWithCapturedVariable_IsNotServedStaleValues()
    {
        var table = new DataTable();
        table.Columns.Add("FullName", typeof(string));
        table.Rows.Add("Juan");

        string Run(string suffix)
        {
            var (_, map) = WhereTranslator.BuildProjection<string>(
                (Expression<Func<Client, string>>)(x => x.FullName + suffix), ClientMap, false);
            using var reader = table.CreateDataReader();
            reader.Read();
            return map(reader);
        }

        Assert.Equal("Juan!", Run("!"));
        Assert.Equal("Juan?", Run("?"));
    }

    [Fact]
    public void DifferentLiteralConstants_GetDifferentMaterializers()
    {
        var a = WhereTranslator.BuildProjection<string>((Expression<Func<Client, string>>)(x => x.FullName + "a"), ClientMap, false);
        var b = WhereTranslator.BuildProjection<string>((Expression<Func<Client, string>>)(x => x.FullName + "b"), ClientMap, false);
        Assert.NotSame(a.Map, b.Map);
    }
}
