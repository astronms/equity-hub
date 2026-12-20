using EquityHub.Domain;
using Xunit;

namespace EquityHub.Domain.Tests;

public sealed class FifoCalculatorTests
{
    private static readonly DateTime Start = new(2026, 1, 2);

    [Fact]
    public void SaleConsumesOldestSharesFirstAndProratesTheSecondLotsCost()
    {
        var result = FifoCalculator.Calculate([
            new Fill(1, "ABC", Start.AddDays(2), Side.Sell, 1.75m, 310m, 3m),
            new Fill(1, "ABC", Start.AddDays(1), Side.Buy, 2m, 300m, 4m),
            new Fill(1, "ABC", Start, Side.Buy, 1.25m, 125m, 1m)
        ]);

        // Net proceeds 307 less the first lot (126) and a quarter of the second (76).
        Assert.Equal(105m, result.RealizedPln);
        Assert.Equal(new FifoLot(1, "ABC", Start.AddDays(1), 1.5m, 228m), Assert.Single(result.RemainingLots));
    }

    [Fact]
    public void RepeatedSalesKeepTheIndivisibleFeeRemainderUntilTheLastShareIsSold()
    {
        Fill[] fills = [
            new(1, "ABC", Start, Side.Buy, 3m, 30m, 0.01m),
            new(1, "ABC", Start, Side.Sell, 1m, 12m, 0.02m),
            new(1, "ABC", Start, Side.Sell, 1m, 13m, 0.03m),
            new(1, "ABC", Start, Side.Sell, 1m, 14m, 0.04m)
        ];

        var partial = FifoCalculator.Calculate(fills.Take(3));
        Assert.Equal(1m, Assert.Single(partial.RemainingLots).Quantity);
        Assert.Equal(30.01m, 24.95m - partial.RealizedPln + partial.RemainingCostPln);

        var closed = FifoCalculator.Calculate(fills);
        Assert.Empty(closed.RemainingLots);
        Assert.Equal(8.90m, closed.RealizedPln);
    }

    [Fact]
    public void SameSymbolInAnotherAccountAndOtherSymbolsKeepTheirOwnCost()
    {
        var result = FifoCalculator.Calculate([
            new Fill(2, "ABC", Start, Side.Buy, 1m, 50m),
            new Fill(1, "XYZ", Start, Side.Buy, 1m, 60m, 1m),
            new Fill(1, "ABC", Start, Side.Buy, 1m, 80m),
            new Fill(1, "ABC", Start.AddDays(1), Side.Sell, 1m, 75m)
        ]);

        Assert.Equal(-5m, result.RealizedPln);
        Assert.Equal(111m, result.RemainingCostPln);
        Assert.Contains(new FifoLot(2, "ABC", Start, 1m, 50m), result.RemainingLots);
        Assert.Contains(new FifoLot(1, "XYZ", Start, 1m, 61m), result.RemainingLots);
    }

    [Fact]
    public void LaterPurchaseCannotCoverAnEarlierOversale()
    {
        Assert.Throws<InvalidOperationException>(() => FifoCalculator.Calculate([
            new Fill(1, "ABC", Start.AddDays(2), Side.Buy, 1m, 10m),
            new Fill(1, "ABC", Start, Side.Buy, 0.99m, 9.9m),
            new Fill(1, "ABC", Start.AddDays(1), Side.Sell, 1m, 12m)
        ]));
    }

    [Fact]
    public void RejectsSignedAmountsInsteadOfReversingTheTradeOrFee()
    {
        var buy = new Fill(1, "ABC", Start, Side.Buy, 1m, 10m);
        Assert.Throws<ArgumentOutOfRangeException>(() => FifoCalculator.Calculate([buy with { Quantity = 0m }]));
        Assert.Throws<ArgumentOutOfRangeException>(() => FifoCalculator.Calculate([buy with { TotalPln = -10m }]));
        Assert.Throws<ArgumentOutOfRangeException>(() => FifoCalculator.Calculate([buy with { FeePln = -1m }]));
    }
}
