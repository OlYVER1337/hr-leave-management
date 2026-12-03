using AgentService.Api.Services;

namespace AgentService.Tests;

public sealed class VietnameseDateParserTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    [Theory]
    [InlineData("bắt đầu từ mai đến ngày 12/12", "2026-12-02", "2026-12-12")]
    [InlineData("ngày mai đến thứ 6 tuần này", "2026-12-02", "2026-12-04")]
    [InlineData("từ ngày mốt đến 12/12/2026", "2026-12-03", "2026-12-12")]
    [InlineData("từ 2026-12-1 đến 12/12", "2026-12-01", "2026-12-12")]
    public void ExtractDates_ResolvesVietnameseAndNumericDates(
        string input,
        string expectedStart,
        string expectedEnd)
    {
        var dates = VietnameseDateParser.ExtractDates(input, Today);

        Assert.Equal(2, dates.Count);
        Assert.Equal(DateOnly.Parse(expectedStart), dates[0].Date);
        Assert.Equal(DateOnly.Parse(expectedEnd), dates[1].Date);
    }

    [Theory]
    [InlineData("thứ 6 tuần này", "2026-12-04")]
    [InlineData("thứ 2 tuần sau", "2026-12-07")]
    [InlineData("ngày 12 tháng 12 năm 2026", "2026-12-12")]
    public void ExtractDates_ResolvesWeekdayAndVietnameseLongDate(string input, string expected)
    {
        var dates = VietnameseDateParser.ExtractDates(input, Today);

        var date = Assert.Single(dates);
        Assert.Equal(DateOnly.Parse(expected), date.Date);
    }

    [Theory]
    [InlineData("tuần tới thứ 6", "2026-12-11")]
    [InlineData("tuần này thứ 2", "2026-11-30")]
    [InlineData("thứ 6 tuần tới", "2026-12-11")]
    [InlineData("thứ sáu tuần toi", "2026-12-11")]
    [InlineData("hết tuần này", "2026-12-06")]
    [InlineData("cuối tuần này", "2026-12-06")]
    [InlineData("tomorrow", "2026-12-02")]
    [InlineData("mốt", "2026-12-03")]
    public void ExtractDates_ResolvesWeekAliasesAndRelativeEnglishDates(string input, string expected)
    {
        var date = Assert.Single(VietnameseDateParser.ExtractDates(input, Today));

        Assert.Equal(DateOnly.Parse(expected), date.Date);
    }

    [Fact]
    public void ExtractDates_IgnoresImpossibleCalendarDate()
    {
        var dates = VietnameseDateParser.ExtractDates("nghỉ từ 31/02 đến 05/03", Today);

        Assert.Single(dates);
        Assert.Equal(new DateOnly(2026, 3, 5), dates[0].Date);
    }
}
