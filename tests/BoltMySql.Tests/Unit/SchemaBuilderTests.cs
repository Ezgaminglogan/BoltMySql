using BoltMySql.Mapping;
using BoltMySql.Sql;
using Xunit;

namespace BoltMySql.Tests.Unit;

public class SchemaBuilderTests
{
    [Fact]
    public void BuildCreateTableSql_EmitsAllMappedClrTypesAndUtf8Mb4()
    {
        var sql = SchemaBuilder.BuildCreateTableSql(EntityMap.For<AllTypesEntity>());

        Assert.Contains("CREATE TABLE IF NOT EXISTS `all_types`", sql);
        Assert.Contains("`Id` BIGINT NOT NULL AUTO_INCREMENT", sql);
        Assert.Contains("`IntCol` INT NOT NULL", sql);
        Assert.Contains("`NullableIntCol` INT NULL", sql);
        Assert.Contains("`ShortCol` SMALLINT NOT NULL", sql);
        Assert.Contains("`ByteCol` TINYINT UNSIGNED NOT NULL", sql);
        Assert.Contains("`BoolCol` TINYINT(1) NOT NULL", sql);
        Assert.Contains("`DefaultDecimalCol` DECIMAL(18,2) NOT NULL", sql);
        Assert.Contains("`CustomDecimalCol` DECIMAL(10,4) NOT NULL", sql);
        Assert.Contains("`DoubleCol` DOUBLE NOT NULL", sql);
        Assert.Contains("`FloatCol` FLOAT NOT NULL", sql);
        Assert.Contains("`DefaultStringCol` VARCHAR(255) NULL", sql);
        Assert.Contains("`RequiredShortString` VARCHAR(50) NOT NULL", sql);
        Assert.Contains("`Notes` TEXT NULL", sql);
        Assert.Contains("`LongPayload` LONGTEXT NULL", sql);
        Assert.Contains("`ExternalId` CHAR(36) NOT NULL", sql);
        Assert.Contains("`CreatedAt` DATETIME(6) NOT NULL", sql);
        Assert.Contains("`RecordedAt` DATETIME(6) NOT NULL", sql);
        Assert.Contains("`BirthDate` DATE NOT NULL", sql);
        Assert.Contains("`Status` INT NOT NULL", sql);
        Assert.Contains("`RawBlob` LONGBLOB NULL", sql);
        Assert.Contains("PRIMARY KEY (`Id`)", sql);
        Assert.Contains("ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;", sql);
    }

    [Fact]
    public void BuildAddMissingColumnsAndIndexes_IsStrictlyAdditiveAndNeverDrops()
    {
        var mapV2 = EntityMap.For<MigrationV2>();
        var existingCols = new[] { "Id", "Name", "LegacyColumnNotInModel" };

        var addCols = SchemaBuilder.BuildAddMissingColumnsSql(mapV2, existingCols);
        Assert.Equal(2, addCols.Count);
        Assert.Contains(addCols, s => s == "ALTER TABLE `migration_demo` ADD COLUMN `Code` VARCHAR(40) NULL;");
        Assert.Contains(addCols, s => s == "ALTER TABLE `migration_demo` ADD COLUMN `Score` INT NOT NULL DEFAULT 0;");
        Assert.DoesNotContain(addCols, s => s.Contains("DROP", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(addCols, s => s.Contains("LegacyColumnNotInModel", StringComparison.OrdinalIgnoreCase));

        var addIndexes = SchemaBuilder.BuildCreateMissingIndexesSql(mapV2, new[] { "PRIMARY" });
        Assert.Single(addIndexes);
        Assert.Equal("CREATE INDEX `IX_migration_demo_Code` ON `migration_demo` (`Code`);", addIndexes[0]);
    }
}
