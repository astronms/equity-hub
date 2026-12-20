using EquityHub.Domain;
using Xunit;

namespace EquityHub.Domain.Tests;

public class AllocationCalculatorTests
{
    [Fact]
    public void GroupsByEachDimensionIncludingCashUsingTheSamePlnTotal()
    {
        var summary = AllocationCalculator.Calculate([
            new("AAA", Currency.USD, "Stock", 12.3456m),
            new("CASH", Currency.PLN, "Cash", 10m),
            new("BBB", Currency.EUR, "Stock", 20m),
            new("AAA", Currency.USD, "Stock", 17.6544m),
            new("CCC", Currency.USD, "ETF", 35m),
            new("CASH", Currency.EUR, "Cash", 5m)
        ]);

        Assert.Collection(summary.ByInstrument,
            row => Assert.Equal(new AllocationSlice("CCC", 35m, 0.35m), row),
            row => Assert.Equal(new AllocationSlice("AAA", 30m, 0.30m), row),
            row => Assert.Equal(new AllocationSlice("BBB", 20m, 0.20m), row),
            row => Assert.Equal(new AllocationSlice("CASH", 15m, 0.15m), row));
        Assert.Collection(summary.ByCurrency,
            row => Assert.Equal(new AllocationSlice("USD", 65m, 0.65m), row),
            row => Assert.Equal(new AllocationSlice("EUR", 25m, 0.25m), row),
            row => Assert.Equal(new AllocationSlice("PLN", 10m, 0.10m), row));
        Assert.Collection(summary.ByAssetClass,
            row => Assert.Equal(new AllocationSlice("Stock", 50m, 0.50m), row),
            row => Assert.Equal(new AllocationSlice("ETF", 35m, 0.35m), row),
            row => Assert.Equal(new AllocationSlice("Cash", 15m, 0.15m), row));
    }

    [Fact]
    public void KeepsSignedUnroundedWeightsAndOrdersEqualSlicesByLabel()
    {
        var summary = AllocationCalculator.Calculate([
            new("BBB", Currency.PLN, "Stock", 2m),
            new("AAA", Currency.PLN, "Stock", 2m),
            new("CASH", Currency.PLN, "Cash", -1m)
        ]);

        Assert.Collection(summary.ByInstrument,
            row => Assert.Equal(new AllocationSlice("AAA", 2m, 2m / 3m), row),
            row => Assert.Equal(new AllocationSlice("BBB", 2m, 2m / 3m), row),
            row => Assert.Equal(new AllocationSlice("CASH", -1m, -1m / 3m), row));
        Assert.Equal(new AllocationSlice("PLN", 3m, 1m), Assert.Single(summary.ByCurrency));
    }

    [Theory]
    [InlineData(-10)]
    [InlineData(-15)]
    public void ReportsAmountsWithoutWeightsForNonpositiveNetValue(int cash)
    {
        var summary = AllocationCalculator.Calculate([
            new("AAA", Currency.PLN, "Stock", 10m), new("CASH", Currency.PLN, "Cash", cash)
        ]);

        Assert.Equal(new AllocationSlice("PLN", 10m + cash, null), Assert.Single(summary.ByCurrency));
        Assert.All(summary.ByInstrument, row => Assert.Null(row.Weight));
        Assert.All(summary.ByAssetClass, row => Assert.Null(row.Weight));
    }

    [Fact]
    public void EmptyPortfolioHasNoSlices()
    {
        var summary = AllocationCalculator.Calculate([]);

        Assert.Empty(summary.ByInstrument);
        Assert.Empty(summary.ByCurrency);
        Assert.Empty(summary.ByAssetClass);
    }
}
