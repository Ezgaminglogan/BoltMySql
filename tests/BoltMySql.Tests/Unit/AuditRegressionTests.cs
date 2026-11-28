using System.Data;
using BoltMySql.Mapping;
using BoltMySql.Sql;
using Xunit;

namespace BoltMySql.Tests.Unit;

public class AuditRegressionTests
{
    [Fact]
    public void LongBackedEnum_IsBoundAsLongWithoutOverflow()
    {
        Assert.Equal(5_000_000_000L, TypeMap.ToDbValue(BigFlag.Huge));
    }

    [Fact]
    public void LongBackedEnum_MapsToBigint()
    {
        var col = EntityMap.For<BigEnumItem>().ByPropertyName[nameof(BigEnumItem.Flag)];
        Assert.Equal("BIGINT", col.MySqlType);
    }

    [Fact]
    public void LongBackedEnum_ReadsBackFromReader()
    {
        var table = new DataTable();
        table.Columns.Add("Id", typeof(long));
        table.Columns.Add("Flag", typeof(long));
        table.Rows.Add(1L, 5_000_000_000L);

        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        var item = CompiledMapper<BigEnumItem>.Reader(reader, CompiledMapper<BigEnumItem>.ResolveOrdinals(reader));

        Assert.Equal(BigFlag.Huge, item.Flag);
    }

    [Fact]
    public void NotEqual_OnNullableColumn_IncludesNullRowsLikeCSharp()
    {
        var frag = WhereTranslator.Translate<Client>(x => x.Phone != "0917");
        Assert.Equal("(`Phone` <> @p0 OR `Phone` IS NULL)", frag.Sql);
    }

    [Fact]
    public void NotEqual_OnNotNullColumn_StaysSimple()
    {
        var frag = WhereTranslator.Translate<Client>(x => x.CenterId != 5);
        Assert.Equal("`CenterId` <> @p0", frag.Sql);
    }

    [Fact]
    public void Identifier_LongerThan64Chars_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => SqlDialect.ValidateIdentifier(new string('a', 65), "table"));
        Assert.Equal(new string('a', 64), SqlDialect.ValidateIdentifier(new string('a', 64), "table"));
    }

    [Fact]
    public void TooLongDefaultIndexName_FailsAtMapTime()
    {
        Assert.Throws<ArgumentException>(() =>
            EntityMap.For<EntityWithAVeryLongClassNameThatPushesTheDefaultIndexNamePastLimit>());
    }

    [Fact]
    public void Paging_WithoutOrderBy_DefaultsToKeyOrderForStablePages()
    {
        var frag = SqlBuilder.BuildSelect<Client>(null, null, false, 2, 10);
        Assert.Contains("ORDER BY `Id` ASC LIMIT", frag.Sql);
    }

    [Fact]
    public void Patch_RejectsKeyColumn()
    {
        var builder = new PatchBuilder<GuidItem>();
        Assert.Throws<InvalidOperationException>(() => builder.Set(x => x.Id, Guid.NewGuid()));
    }
}
