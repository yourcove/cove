using Cove.Core.Enums;
using Cove.Core.Helpers;

namespace Cove.Tests;

public sealed class PartialDateTests
{
    [Theory]
    [InlineData("1986", 1986, 1, 1, DatePrecision.Year)]
    [InlineData("1986-02", 1986, 2, 1, DatePrecision.Month)]
    [InlineData("1986-02-14", 1986, 2, 14, DatePrecision.Day)]
    public void TryParse_ValidPartialDate_NormalizesAndPreservesPrecision(
        string input, int year, int month, int day, DatePrecision precision)
    {
        var parsed = PartialDate.TryParse(input, out var result);

        Assert.True(parsed);
        Assert.Equal(new DateOnly(year, month, day), result.Value);
        Assert.Equal(precision, result.Precision);
        Assert.Equal(input, result.ToString());
    }

    [Theory]
    [InlineData("1986-13")]
    [InlineData("1986-02-30")]
    [InlineData("1986-2")]
    [InlineData("0000")]
    [InlineData("0000-03")]
    [InlineData("not-a-date")]
    public void TryParse_InvalidPartialDate_ReturnsFalse(string input)
        => Assert.False(PartialDate.TryParse(input, out _));

    [Theory]
    [InlineData("2015", "2015")]
    [InlineData("2015-3", "2015-03")]
    [InlineData("2015/03", "2015-03")]
    [InlineData("March 2015", "2015-03")]
    [InlineData("2015/03/02", "2015-03-02")]
    [InlineData("2 March 2015", "2015-03-02")]
    public void TryParseAnySpelling_KeepsThePrecisionOfTheInput(string input, string expected)
    {
        Assert.True(PartialDate.TryParseAnySpelling(input, out var result));
        Assert.Equal(expected, result.ToString());
    }

    [Theory]
    [InlineData("0000-03")]
    [InlineData("not-a-date")]
    public void TryParseAnySpelling_RejectsInvalidInput(string input)
        => Assert.False(PartialDate.TryParseAnySpelling(input, out _));
}
