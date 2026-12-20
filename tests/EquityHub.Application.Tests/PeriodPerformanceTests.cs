using EquityHub.Application;
using Xunit;

namespace EquityHub.Application.Tests;

public sealed class PeriodPerformanceTests
{
    private static readonly DateOnly Start = new(2025, 1, 2);
    private static HistoryPoint Day(int offset, decimal? value, decimal flow = 0) =>
        new(Start.AddDays(offset), 0, value, flow, 999, 99);

    [Fact]
    public void StartsAtPreviousCloseAndCountsBothBoundaryFlowsOnce()
    {
        var result = PeriodPerformance.Calculate([Day(0, 100, 80), Day(1, 165, 50), Day(2, 154, -25), Day(3, 500)],
            Start.AddDays(1), Start.AddDays(2));
        Assert.Equal(100m, result.OpeningPln);
        Assert.Equal(154m, result.ClosingPln);
        Assert.Equal(25m, result.NetFlowPln);
        Assert.Equal(29m, result.ProfitPln);
        Assert.Equal(0.21m, result.Twr);
        Assert.Equal(125m, result.Series[^1].NetContributionsPln);
    }

    [Fact]
    public void MissingOpeningDoesNotCreateAnArtificialGain()
    {
        var result = PeriodPerformance.Calculate([Day(0, null), Day(1, 55, 10)], Start.AddDays(1), Start.AddDays(1));
        Assert.Null(result.ProfitPln);
        Assert.Null(result.Xirr);
        Assert.Null(result.Twr);
    }

    [Fact]
    public void MissingFlowBoundaryOnlyInvalidatesTwr()
    {
        var result = PeriodPerformance.Calculate([Day(0, null, 100), Day(1, 200, 100)], Start, Start.AddDays(1));
        Assert.Equal(0m, result.ProfitPln);
        Assert.Equal(0m, result.Xirr);
        Assert.Null(result.Twr);
    }
}
