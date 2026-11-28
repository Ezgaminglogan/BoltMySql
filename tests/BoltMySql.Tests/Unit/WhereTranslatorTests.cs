using BoltMySql.Sql;
using Xunit;

namespace BoltMySql.Tests.Unit;

public class WhereTranslatorTests
{
    [Fact]
    public void TranslatesAllComparisonOperatorsAndReversedOperands()
    {
        var eq = WhereTranslator.Translate<Client>(x => x.CenterId == 5);
        Assert.Equal("`CenterId` = @p0", eq.Sql);
        Assert.Equal(5, eq.Parameters[0].Value);

        var ne = WhereTranslator.Translate<Client>(x => x.CenterId != 5);
        Assert.Equal("`CenterId` <> @p0", ne.Sql);

        var lt = WhereTranslator.Translate<Client>(x => x.Balance < 100m);
        Assert.Equal("`Balance` < @p0", lt.Sql);

        var lte = WhereTranslator.Translate<Client>(x => x.Balance <= 100m);
        Assert.Equal("`Balance` <= @p0", lte.Sql);

        var gt = WhereTranslator.Translate<Client>(x => x.Balance > 100m);
        Assert.Equal("`Balance` > @p0", gt.Sql);

        var gte = WhereTranslator.Translate<Client>(x => x.Balance >= 100m);
        Assert.Equal("`Balance` >= @p0", gte.Sql);

        var reversed = WhereTranslator.Translate<Client>(x => 50m < x.Balance);
        Assert.Equal("`Balance` > @p0", reversed.Sql);
        Assert.Equal(50m, reversed.Parameters[0].Value);
    }

    [Fact]
    public void TranslatesNullComparisonsIncludingCapturedNullVariables()
    {
        var isNull = WhereTranslator.Translate<Client>(x => x.Phone == null);
        Assert.Equal("`Phone` IS NULL", isNull.Sql);
        Assert.Empty(isNull.Parameters);

        var isNotNull = WhereTranslator.Translate<Client>(x => x.Phone != null);
        Assert.Equal("`Phone` IS NOT NULL", isNotNull.Sql);
        Assert.Empty(isNotNull.Parameters);

        string? capturedNull = null;
        var captured = WhereTranslator.Translate<Client>(x => x.Phone == capturedNull);
        Assert.Equal("`Phone` IS NULL", captured.Sql);
        Assert.Empty(captured.Parameters);

        var hasValue = WhereTranslator.Translate<Loan>(x => x.PaidOffAtUtc.HasValue);
        Assert.Equal("`PaidOffAtUtc` IS NOT NULL", hasValue.Sql);

        var notHasValue = WhereTranslator.Translate<Loan>(x => !x.PaidOffAtUtc.HasValue);
        Assert.Equal("`PaidOffAtUtc` IS NULL", notHasValue.Sql);
    }

    [Fact]
    public void TranslatesBooleanLogicAndNestedParentheses()
    {
        var centerId = 7;
        var frag = WhereTranslator.Translate<Client>(x =>
            (x.CenterId == centerId && x.IsActive) || (!x.IsActive && x.Balance > 0m));

        Assert.Equal("((`CenterId` = @p0 AND `IsActive` = 1) OR (`IsActive` = 0 AND `Balance` > @p1))", frag.Sql);
        Assert.Equal(2, frag.Parameters.Count);
        Assert.Equal(7, frag.Parameters[0].Value);
        Assert.Equal(0m, frag.Parameters[1].Value);
    }

    [Fact]
    public void TranslatesEnumsAsUnderlyingIntegers()
    {
        var status = LoanStatus.Active;
        var frag = WhereTranslator.Translate<Loan>(x => x.Status == status);

        Assert.Equal("`Status` = @p0", frag.Sql);
        Assert.Single(frag.Parameters);
        Assert.Equal(1, frag.Parameters[0].Value);
    }

    [Fact]
    public void TranslatesStringStartsWithEndsWithContainsWithEscaping()
    {
        var starts = WhereTranslator.Translate<Client>(x => x.FullName.StartsWith("Juan"));
        Assert.Equal("`FullName` LIKE @p0 ESCAPE '!'", starts.Sql);
        Assert.Equal("Juan%", starts.Parameters[0].Value);

        var ends = WhereTranslator.Translate<Client>(x => x.FullName.EndsWith("Cruz"));
        Assert.Equal("`FullName` LIKE @p0 ESCAPE '!'", ends.Sql);
        Assert.Equal("%Cruz", ends.Parameters[0].Value);

        var contains = WhereTranslator.Translate<Client>(x => x.FullName.Contains("100%_test"));
        Assert.Equal("`FullName` LIKE @p0 ESCAPE '!'", contains.Sql);
        Assert.Equal("%100!%!_test%", contains.Parameters[0].Value);
    }

    [Fact]
    public void TranslatesInClausesForArraysListsHashSetsAndEmptyCollections()
    {
        long[] arrayIds = { 1, 2, 3 };
        var fromArray = WhereTranslator.Translate<Client>(x => arrayIds.Contains(x.Id));
        Assert.Equal("`Id` IN (@p0, @p1, @p2)", fromArray.Sql);
        Assert.Equal(3, fromArray.Parameters.Count);

        var listIds = new List<int> { 10, 20 };
        var fromList = WhereTranslator.Translate<Client>(x => listIds.Contains(x.CenterId));
        Assert.Equal("`CenterId` IN (@p0, @p1)", fromList.Sql);

        var setIds = new HashSet<int> { 99 };
        var fromSet = WhereTranslator.Translate<Client>(x => setIds.Contains(x.CenterId));
        Assert.Equal("`CenterId` IN (@p0)", fromSet.Sql);

        var empty = Array.Empty<long>();
        var fromEmpty = WhereTranslator.Translate<Client>(x => empty.Contains(x.Id));
        Assert.Equal("1 = 0", fromEmpty.Sql);
        Assert.Empty(fromEmpty.Parameters);
    }

    [Fact]
    public void FailsClosedWithNotSupportedExceptionOnUnsupportedExpressions()
    {
        Assert.Throws<NotSupportedException>(() =>
            WhereTranslator.Translate<Client>(x => x.FullName.ToLower() == "juan"));

        Assert.Throws<NotSupportedException>(() =>
            WhereTranslator.Translate<Client>(x => x.Balance + 10m > 100m));

        Assert.Throws<NotSupportedException>(() =>
            WhereTranslator.Translate<Client>(x => x.TransientNote == "ignored"));

        Assert.Throws<NotSupportedException>(() =>
            WhereTranslator.Translate<Client>(x => x.FullName.Contains("a", StringComparison.OrdinalIgnoreCase)));

        Assert.Throws<NotSupportedException>(() =>
            WhereTranslator.Translate<Client>(x => x.CreatedAtUtc.DayOfWeek == DayOfWeek.Monday));
    }
}
