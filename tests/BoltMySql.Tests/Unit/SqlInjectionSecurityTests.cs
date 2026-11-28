using BoltMySql.Mapping;
using BoltMySql.Sql;
using Xunit;

namespace BoltMySql.Tests.Unit;

public class SqlInjectionSecurityTests
{
    [Theory]
    [InlineData("' OR 1=1 --")]
    [InlineData("; DROP TABLE clients; --")]
    [InlineData("` UNION SELECT password FROM users --")]
    [InlineData("admin'/**/OR/**/'1'='1")]
    public void WhereEquality_NeverInterpolatesMaliciousInputIntoSql(string payload)
    {
        var frag = WhereTranslator.Translate<Client>(x => x.FullName == payload);

        Assert.Equal("`FullName` = @p0", frag.Sql);
        Assert.DoesNotContain("DROP", frag.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UNION", frag.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OR 1=1", frag.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.Single(frag.Parameters);
        Assert.Equal("@p0", frag.Parameters[0].Name);
        Assert.Equal(payload, frag.Parameters[0].Value);
    }

    [Fact]
    public void LikeWildcardsAndEscapeCharacters_AreNeutralizedInParameters()
    {
        var attack = @"100%_test!\' OR 1=1--";
        var frag = WhereTranslator.Translate<Client>(x => x.FullName.Contains(attack));

        Assert.Equal("`FullName` LIKE @p0 ESCAPE '!'", frag.Sql);
        Assert.Single(frag.Parameters);
        Assert.Equal(@"%100!%!_test!!!\' OR 1=1--%", frag.Parameters[0].Value);
    }

    [Fact]
    public void PatchAndDeleteWhere_BindAllPayloadsAsParameters()
    {
        var payload = "'; DROP TABLE clients; --";
        var patch = new PatchBuilder<Client>().Set(x => x.FullName, payload);
        var patchFrag = SqlBuilder.BuildPatch<Client>(x => x.Phone == payload, patch);

        Assert.Equal("UPDATE `clients` SET `FullName` = @p0 WHERE `Phone` = @p1", patchFrag.Sql);
        Assert.Equal(2, patchFrag.Parameters.Count);
        Assert.Equal(payload, patchFrag.Parameters[0].Value);
        Assert.Equal(payload, patchFrag.Parameters[1].Value);

        var deleteFrag = SqlBuilder.BuildDeleteWhere<Client>(x => x.FullName == payload);
        Assert.Equal("DELETE FROM `clients` WHERE `FullName` = @p0", deleteFrag.Sql);
        Assert.Equal(payload, deleteFrag.Parameters[0].Value);
    }

    [Fact]
    public void InvalidTableColumnAndIndexIdentifiers_AreRejectedAtMapTime()
    {
        Assert.Throws<ArgumentException>(() => EntityMap.For<MaliciousTableEntity>());
        Assert.Throws<ArgumentException>(() => EntityMap.For<MaliciousColumnEntity>());
        Assert.Throws<ArgumentException>(() => EntityMap.For<MaliciousIndexEntity>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("1starts_with_digit")]
    [InlineData("has space")]
    [InlineData("has-hyphen")]
    [InlineData("table;DROP")]
    [InlineData("col`name")]
    public void SqlDialect_RejectsUnsafeIdentifiers(string badIdentifier)
    {
        Assert.Throws<ArgumentException>(() => SqlDialect.ValidateIdentifier(badIdentifier, "table"));
    }
}
