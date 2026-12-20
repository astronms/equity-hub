using EquityHub.Domain;
using Xunit;

namespace EquityHub.Domain.Tests;

public class TwrCalculatorTests
{
    private static readonly DateOnly Start = new(2025, 1, 1);
    private static DailyValuation Day(int offset, decimal? value, decimal flow = 0m) =>
        new(Start.AddDays(offset), value, flow);

    [Fact]
    public void CompoundsReturnsChronologicallyAfterStartOfDayDepositsAndWithdrawals()
    {
        var points = TwrCalculator.Calculate([Day(2, 120m, -80m), Day(0, 110m, 100m), Day(1, 180m, 90m)]);

        Assert.Collection(points,
            point => Assert.Equal(new TwrPoint(Start, 0.1m), point),
            point => Assert.Equal(new TwrPoint(Start.AddDays(1), -0.01m), point),
            point => Assert.Equal(new TwrPoint(Start.AddDays(2), 0.188m), point));
    }

    [Fact]
    public void DistinguishesUnfundedDaysFromBreakEven()
    {
        Assert.Empty(TwrCalculator.Calculate([]));
        var points = TwrCalculator.Calculate([Day(0, 0m), Day(1, 0m), Day(2, 5m, 5m)]);

        Assert.Null(points[0].CumulativeReturn);
        Assert.Null(points[1].CumulativeReturn);
        Assert.Equal(0m, points[2].CumulativeReturn);
    }

    [Fact]
    public void PreservesPriorPerformanceThroughFullWithdrawalAndRestart()
    {
        var points = TwrCalculator.Calculate([
            Day(0, 120m, 100m), Day(1, 0m, -120m), Day(2, 0m), Day(3, 45m, 50m)
        ]);

        Assert.Equal(0.2m, points[1].CumulativeReturn);
        Assert.Equal(0.2m, points[2].CumulativeReturn);
        Assert.Equal(0.08m, points[3].CumulativeReturn);
    }

    [Fact]
    public void CountsACompleteLossRatherThanTreatingItAsAWithdrawal()
    {
        var points = TwrCalculator.Calculate([Day(0, 100m, 100m), Day(1, 0m), Day(2, 60m, 50m)]);

        Assert.Equal(-1m, points[1].CumulativeReturn);
        Assert.Equal(-1m, points[2].CumulativeReturn);
    }

    [Fact]
    public void BridgesMissingClosesWithinTheSameCashFlowPeriod()
    {
        var points = TwrCalculator.Calculate([
            Day(0, 11m, 10m), Day(1, null, 9m), Day(2, null), Day(5, 22m), Day(6, 20m)
        ]);

        Assert.Null(points[1].CumulativeReturn);
        Assert.Null(points[2].CumulativeReturn);
        Assert.Equal(0.21m, points[3].CumulativeReturn);
        Assert.Equal(0.1m, points[4].CumulativeReturn);
    }

    [Fact]
    public void DoesNotResumeCumulativeReturnAfterAFlowWithoutThePrecedingClose()
    {
        var points = TwrCalculator.Calculate([
            Day(0, 110m, 100m), Day(1, null), Day(2, 160m, 50m), Day(3, 170m), Day(4, 150m, -20m)
        ]);

        Assert.Equal(0.1m, points[0].CumulativeReturn);
        Assert.All(points.Skip(1), point => Assert.Null(point.CumulativeReturn));
    }

    [Fact]
    public void DoesNotUseAStaleCloseBeforeAFlowAfterACalendarGap()
    {
        var points = TwrCalculator.Calculate([Day(0, 100m, 100m), Day(2, 90m, -10m)]);

        Assert.Null(points[1].CumulativeReturn);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -101)]
    [InlineData(1, -100)]
    public void InvalidCapitalOrValuationBreaksTheChain(int value, int flow)
    {
        var points = TwrCalculator.Calculate([Day(0, 100m, 100m), Day(1, value, flow), Day(2, 105m, 100m)]);

        Assert.Null(points[1].CumulativeReturn);
        Assert.Null(points[2].CumulativeReturn);
    }

    [Fact]
    public void RejectsAmbiguousDailyCloses()
    {
        Assert.Throws<ArgumentException>(() => TwrCalculator.Calculate([Day(0, 10m, 10m), Day(0, 11m)]));
    }
}
