using EquityHub.Domain;
using Xunit;

namespace EquityHub.Domain.Tests;

public class RebalanceCalculatorTests
{
    [Fact]
    public void SplitsLimitedBudgetInProportionToPositiveDeficitsAtTheFinalValue()
    {
        var plan = RebalanceCalculator.Calculate([
            new("AAA", 80, 50), new("BBB", 10, 30), new("CCC", 10, 20)
        ], availableCash: 5, deposit: 15);

        Assert.Equal(55m, plan.MinimumDeposit);
        Assert.Equal(0m, plan.UnallocatedCash);
        Assert.Collection(plan.Lines,
            line => Assert.Equal(new RebalanceLine("AAA", 80, 50, 0, 80, 8000m / 120), line),
            line => Assert.Equal(new RebalanceLine("BBB", 10, 30, 13, 23, 2300m / 120), line),
            line => Assert.Equal(new RebalanceLine("CCC", 10, 20, 7, 17, 1700m / 120), line));
    }

    [Fact]
    public void MinimumDepositReachesTargetsWithoutSellingTheMostOverweightPosition()
    {
        TargetPosition[] targets = [new("AAA", 60, 40), new("BBB", 40, 35), new("CCC", 0, 25)];
        var minimum = RebalanceCalculator.Calculate(targets, availableCash: 20, deposit: 0).MinimumDeposit;
        Assert.Equal(30m, minimum);

        var plan = RebalanceCalculator.Calculate(targets, availableCash: 20, deposit: minimum!.Value);
        Assert.Collection(plan.Lines,
            line => Assert.Equal(new RebalanceLine("AAA", 60, 40, 0, 60, 40), line),
            line => Assert.Equal(new RebalanceLine("BBB", 40, 35, 12.5m, 52.5m, 35), line),
            line => Assert.Equal(new RebalanceLine("CCC", 0, 25, 37.5m, 37.5m, 25), line));
    }

    [Fact]
    public void RoundsMinimumUpToTheNextGroszAfterAccountingForAvailableCash()
    {
        var plan = RebalanceCalculator.Calculate([new("AAA", 1, 30), new("BBB", 0, 70)], 0.50m, 10);

        Assert.Equal(1.84m, plan.MinimumDeposit);
        Assert.Equal(2.45m, plan.Lines[0].PurchasePln);
        Assert.Equal(8.05m, plan.Lines[1].PurchasePln);
    }

    [Fact]
    public void HeldZeroTargetMakesExactRebalancingImpossibleButReceivesNoPurchases()
    {
        var plan = RebalanceCalculator.Calculate([new("AAA", 25, 0), new("BBB", 50, 100)], 20, 5);

        Assert.Null(plan.MinimumDeposit);
        Assert.Collection(plan.Lines,
            line => Assert.Equal(new RebalanceLine("AAA", 25, 0, 0, 25, 25), line),
            line => Assert.Equal(new RebalanceLine("BBB", 50, 100, 25, 75, 75), line));
    }

    [Fact]
    public void GivesSpareGroszeToLargestRemaindersBreakingTiesBySymbol()
    {
        var plan = RebalanceCalculator.Calculate([
            new("BBB", 0, 30), new("AAA", 0, 30), new("CCC", 0, 40), new("DDD", 0, 0)
        ], 0.02m, 0);

        Assert.Equal(0m, plan.MinimumDeposit);
        Assert.Equal(0m, plan.UnallocatedCash);
        Assert.Collection(plan.Lines,
            line => Assert.Equal(new RebalanceLine("BBB", 0, 30, 0, 0, 0), line),
            line => Assert.Equal(new RebalanceLine("AAA", 0, 30, 0.01m, 0.01m, 50), line),
            line => Assert.Equal(new RebalanceLine("CCC", 0, 40, 0.01m, 0.01m, 50), line),
            line => Assert.Equal(new RebalanceLine("DDD", 0, 0, 0, 0, 0), line));
    }

    [Fact]
    public void KeepsSubGroszCashInPortfolioValueWithoutOverspending()
    {
        var plan = RebalanceCalculator.Calculate([new("AAA", 0, 100)], 1.008m, 0.01m);

        Assert.Equal(0.008m, plan.UnallocatedCash);
        Assert.Equal(new RebalanceLine("AAA", 0, 100, 1.01m, 1.01m, 101m / 1.018m), Assert.Single(plan.Lines));
    }

    [Fact]
    public void EmptyPortfolioWithTargetsButNoBudgetHasZeroWeights()
    {
        var plan = RebalanceCalculator.Calculate([new("AAA", 0, 100)], 0, 0);

        Assert.Equal(0m, plan.MinimumDeposit);
        Assert.Equal(new RebalanceLine("AAA", 0, 100, 0, 0, 0), Assert.Single(plan.Lines));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    public void RejectsNegativeCashOrDeposit(int cash, int deposit)
    {
        Assert.Throws<ArgumentException>(() => RebalanceCalculator.Calculate([new("AAA", 1, 100)], cash, deposit));
    }

    [Theory]
    [InlineData("BBB", -1, 50, 50)]
    [InlineData("BBB", 1, -1, 101)]
    [InlineData("BBB", 1, 49, 50)]
    [InlineData("BBB", 1, 51, 50)]
    [InlineData("AAA", 1, 50, 50)]
    [InlineData(" ", 1, 50, 50)]
    public void RejectsInvalidHoldingsAndTargets(string symbol, int current, int firstTarget, int secondTarget)
    {
        Assert.Throws<ArgumentException>(() => RebalanceCalculator.Calculate([
            new("AAA", 0, firstTarget), new(symbol, current, secondTarget)
        ], 0, 0));
    }
}
