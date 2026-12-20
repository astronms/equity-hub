using EquityHub.Domain;
using Xunit;

namespace EquityHub.Domain.Tests;

public class DividendAggregatorTests
{
    [Fact]
    public void ReportsChronologicalMonthsAndYearsWithoutRoundingOrEstimatingMissingTax()
    {
        var summary = DividendAggregator.Calculate([
            new(1, new(2026, 1, 8), "AAA", CashKind.Dividend, 6.1234m),
            new(1, new(2025, 12, 3), "AAA", CashKind.WithholdingTax, -1.005m),
            new(1, new(2025, 1, 2), "BBB", CashKind.Dividend, 20m),
            new(1, new(2025, 12, 2), "AAA", CashKind.Dividend, 10.01m)
        ]);

        Assert.Collection(summary.Monthly,
            row => Assert.Equal(new DividendPeriod(2025, 1, 20m, 0m), row),
            row => Assert.Equal(new DividendPeriod(2025, 12, 10.01m, 1.005m), row),
            row => Assert.Equal(new DividendPeriod(2026, 1, 6.1234m, 0m), row));
        Assert.Collection(summary.Annual,
            row => Assert.Equal(new DividendPeriod(2025, null, 30.01m, 1.005m), row),
            row => Assert.Equal(new DividendPeriod(2026, null, 6.1234m, 0m), row));
        Assert.Equal(29.005m, summary.Annual[0].Net);
    }

    [Fact]
    public void AppliesDividendReversalsAndTaxRefundsInTheirPostingMonths()
    {
        var summary = DividendAggregator.Calculate([
            new(1, new(2025, 1, 2), "AAA", CashKind.Dividend, 100m),
            new(1, new(2025, 1, 2), "AAA", CashKind.WithholdingTax, -15m),
            new(1, new(2025, 1, 3), "AAA", CashKind.Dividend, -20m),
            new(1, new(2025, 2, 1), "AAA", CashKind.WithholdingTax, 3m)
        ]);

        Assert.Collection(summary.Monthly,
            row => Assert.Equal(new DividendPeriod(2025, 1, 80m, 15m), row),
            row => Assert.Equal(new DividendPeriod(2025, 2, 0m, -3m), row));
        Assert.Equal(3m, summary.Monthly[1].Net);
        Assert.Equal(68m, Assert.Single(summary.Annual).Net);
    }

    [Fact]
    public void KeepsAccountsAndSymbolsSeparateWithoutAssigningUnidentifiedTax()
    {
        var date = new DateOnly(2025, 4, 10);
        var summary = DividendAggregator.Calculate([
            new(1, date, "AAA", CashKind.Dividend, 10m),
            new(2, date, "AAA", CashKind.Dividend, 20m),
            new(1, date, "BBB", CashKind.Dividend, 40m),
            new(1, date, null, CashKind.WithholdingTax, -4m),
            new(2, date, "AAA", CashKind.WithholdingTax, -3m)
        ]);

        Assert.Collection(summary.Breakdown,
            row => Assert.Equal(new DividendBreakdown(2025, 4, 1, null, 0m, 4m), row),
            row => Assert.Equal(new DividendBreakdown(2025, 4, 1, "AAA", 10m, 0m), row),
            row => Assert.Equal(new DividendBreakdown(2025, 4, 1, "BBB", 40m, 0m), row),
            row => Assert.Equal(new DividendBreakdown(2025, 4, 2, "AAA", 20m, 3m), row));
        Assert.Equal(17m, summary.Breakdown[3].Net);
        Assert.Equal(63m, Assert.Single(summary.Monthly).Net);
    }

    [Fact]
    public void ExcludesOtherCashFlowsWithoutCreatingEmptyPeriods()
    {
        var date = new DateOnly(2025, 4, 10);
        var summary = DividendAggregator.Calculate([
            new(1, date, null, CashKind.Interest, 10m),
            new(1, date, null, CashKind.InterestTax, -1.9m),
            new(1, date, "AAA", CashKind.Commission, -3m)
        ]);

        Assert.Empty(summary.Monthly);
        Assert.Empty(summary.Annual);
        Assert.Empty(summary.Breakdown);
    }
}
