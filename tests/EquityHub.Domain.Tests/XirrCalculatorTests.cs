using EquityHub.Domain;
using Xunit;

namespace EquityHub.Domain.Tests;

public class XirrCalculatorTests
{
    private static readonly DateOnly Start = new(2024, 1, 1);
    private static DatedFlow Flow(int days, decimal amount) => new(Start.AddDays(days), amount);

    [Fact]
    public void MatchesExcelXirrForIrregularDatesAcrossALeapYear()
    {
        var rate = XirrCalculator.Calculate([
            new(new(2008, 1, 1), -10000m),
            new(new(2008, 3, 1), 2750m),
            new(new(2008, 10, 30), 4250m),
            new(new(2009, 2, 15), 3250m),
            new(new(2009, 4, 1), 2750m)
        ]);

        // ACT/365 root for Microsoft's example, independently bisected at 45-digit precision.
        Assert.Equal(0.373362533519m, decimal.Round(rate!.Value, 12));
    }

    [Fact]
    public void NetsSameDayFlowsBeforeSolvingInDateOrder()
    {
        var rate = XirrCalculator.Calculate([
            Flow(365, 125m), Flow(0, -150m), Flow(365, -15m), Flow(0, 50m),
            Flow(20, 200m), Flow(20, -200m)
        ]);

        Assert.Equal(0.10m, decimal.Round(rate!.Value, 12));
    }

    [Fact]
    public void HandlesContributionsAfterAWithdrawalWithOneSolution()
    {
        var rate = XirrCalculator.Calculate([
            Flow(0, -100m), Flow(365, 55m), Flow(730, -121m), Flow(1095, 199.65m)
        ]);

        Assert.Equal(0.10m, decimal.Round(rate!.Value, 12));
    }

    [Fact]
    public void AnnualizesLargeLossesWithoutClippingTheRate()
    {
        var rate = XirrCalculator.Calculate([Flow(0, -1000m), Flow(730, 0.00001m)]);

        Assert.Equal(-0.9999m, decimal.Round(rate!.Value, 12));
    }

    [Fact]
    public void AnnualizesGainsBeyondOneHundredPercent()
    {
        var rate = XirrCalculator.Calculate([Flow(0, -100m), Flow(73, 200m)]);

        Assert.Equal(31m, decimal.Round(rate!.Value, 12));
    }

    [Fact]
    public void DistinguishesBreakEvenFromAnUndefinedReturn()
    {
        Assert.Equal(0m, XirrCalculator.Calculate([Flow(0, -100m), Flow(365, 100m)]));
        Assert.Null(XirrCalculator.Calculate([]));
        Assert.Null(XirrCalculator.Calculate([Flow(0, -100m), Flow(0, 100m)]));
        Assert.Null(XirrCalculator.Calculate([Flow(0, -100m), Flow(365, -10m)]));
        Assert.Null(XirrCalculator.Calculate([Flow(0, -100m), Flow(365, 150m), Flow(730, -100m)]));
    }

    [Fact]
    public void RejectsBothTenAndTwentyPercentInsteadOfSelectingOne()
    {
        Assert.Null(XirrCalculator.Calculate([Flow(0, -100m), Flow(365, 230m), Flow(730, -132m)]));
    }

    [Fact]
    public void FindsASingleRepeatedRootWithoutASignCrossing()
    {
        var rate = XirrCalculator.Calculate([Flow(0, -100m), Flow(365, 220m), Flow(730, -121m)]);

        Assert.Equal(0.10m, decimal.Round(rate!.Value, 12));
    }

    [Fact]
    public void RejectsRootsOnOppositeSidesOfBreakEven()
    {
        Assert.Null(XirrCalculator.Calculate([Flow(0, -100m), Flow(365, 200m), Flow(730, -99m)]));
    }

    [Fact]
    public void RejectsBreakEvenWhenAnotherSolutionExists()
    {
        Assert.Null(XirrCalculator.Calculate([Flow(0, -100m), Flow(365, 220m), Flow(730, -120m)]));
    }

    [Fact]
    public void RejectsRatesOutsideDecimalRange()
    {
        Assert.Null(XirrCalculator.Calculate([Flow(0, -100m), Flow(1, 200m)]));
        Assert.Null(XirrCalculator.Calculate([Flow(0, -100m), Flow(1, 50m)]));
    }
}
