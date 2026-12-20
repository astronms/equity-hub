using EquityHub.Domain;
using Xunit;

namespace EquityHub.Domain.Tests;

public sealed class ProfitLossCalculatorTests
{
    [Fact]
    public void SeparatesTradingResultsFromOtherIncomeWithoutCountingThemTwice()
    {
        var result = ProfitLossCalculator.Calculate(netContributions: 1000m, cash: 145.25m,
            marketValue: 980m, realized: 120m, unrealized: -30m);

        Assert.Equal(1125.25m, result.Value);
        Assert.Equal(125.25m, result.Total);
        Assert.Equal(120m, result.Realized);
        Assert.Equal(-30m, result.Unrealized);
        Assert.Equal(35.25m, result.Other);
        Assert.Equal(0.12525m, result.ReturnFraction);
    }

    [Fact]
    public void CostsCanTurnATradingGainIntoANegativeReturn()
    {
        var result = ProfitLossCalculator.Calculate(200m, 0m, 190m, 5m, 0m);

        Assert.Equal(-15m, result.Other);
        Assert.Equal(-0.05m, result.ReturnFraction);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-50)]
    public void NoPositiveCapitalBasePreservesProfitButLeavesReturnUndefined(int contributions)
    {
        var result = ProfitLossCalculator.Calculate(contributions, 25m, 0m, 0m, 0m);

        Assert.Equal(25m - contributions, result.Total);
        Assert.Null(result.ReturnFraction);
    }
}
