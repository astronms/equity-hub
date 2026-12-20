using EquityHub.Domain;
using Xunit;

namespace EquityHub.Domain.Tests;

public sealed class PortfolioReconstructorTests
{
    private static readonly DateTime Friday = new(2026, 1, 2, 15, 30, 0);
    private static readonly DateOnly Start = DateOnly.FromDateTime(Friday);

    [Fact]
    public void ReplaysSplitLotsByAccountAndSymbolWithoutChangingEarlierSnapshots()
    {
        var days = PortfolioReconstructor.Replay([
            new(2, "p", "XYZ", 8m, Friday.AddDays(3), null),
            new(1, "p", "XYZ", 0.125m, Friday, null),
            new(1, "p", "XYZ", 0.25m, Friday, Friday.AddDays(4)),
            new(1, "p", "XYZ", 1.5m, Friday, Friday.AddDays(3)),
            new(1, "q", "XYZ", 2m, Friday.AddDays(3), null),
            new(1, "r", "ABC", 5m, Friday, Friday.AddDays(4)),
            new(1, "s", "INTRADAY", 4m, Friday, Friday.AddHours(1))
        ], [], Start.AddDays(4)).ToArray();

        Assert.Equal(Enumerable.Range(0, 5).Select(Start.AddDays), days.Select(day => day.Date));
        Assert.All(days.Take(3), day => Assert.Equal(new Holding[]
        {
            new(1, "ABC", 5m), new(1, "XYZ", 1.875m)
        }, day.Holdings));
        Assert.Equal(new Holding[]
        {
            new(1, "ABC", 5m), new(1, "XYZ", 2.375m), new(2, "XYZ", 8m)
        }, days[3].Holdings);
        Assert.Equal(new Holding[] { new(1, "XYZ", 2.125m), new(2, "XYZ", 8m) }, days[4].Holdings);
    }

    [Fact]
    public void AggregatesSignedCashAcrossAccountsButOnlyExternalFlowsForEachDay()
    {
        var days = PortfolioReconstructor.Replay([
            new(1, "a", "ABC", 1m, Friday.AddDays(3), null)
        ], [
            new(2, Friday.AddDays(3), new(-4.75m, Currency.USD), true),
            new(1, Friday, new(200m, Currency.PLN), true),
            new(1, Friday, new(-75.25m, Currency.PLN), false),
            new(1, Friday, new(21.3m, Currency.USD), true),
            new(2, Friday, new(-20m, Currency.PLN), true),
            new(2, Friday.AddDays(3), new(0.25m, Currency.USD), false),
            new(2, Friday.AddDays(3), new(0.5m, Currency.EUR), false)
        ], Start.AddDays(4)).ToArray();

        Assert.Equal(Start, days[0].Date);
        Assert.Empty(days[0].Holdings);
        Assert.Equal(180m, days[0].ExternalFlows[Currency.PLN]);
        Assert.Equal(21.3m, days[0].ExternalFlows[Currency.USD]);
        Assert.Equal(104.75m, days[0].Cash[Currency.PLN]);
        Assert.Equal(21.3m, days[2].Cash[Currency.USD]);
        Assert.Empty(days[1].ExternalFlows);
        Assert.Empty(days[2].ExternalFlows);
        Assert.Equal(new KeyValuePair<Currency, decimal>(Currency.USD, -4.75m), Assert.Single(days[3].ExternalFlows));
        Assert.Equal(16.8m, days[4].Cash[Currency.USD]);
        Assert.Equal(104.75m, days[4].Cash[Currency.PLN]);
        Assert.Equal(0.5m, days[4].Cash[Currency.EUR]);
        Assert.Empty(days[4].ExternalFlows);
    }

    [Fact]
    public void IncludesLastTickButIgnoresLaterOpensClosesAndCash()
    {
        var tomorrow = Friday.Date.AddDays(1);
        var day = Assert.Single(PortfolioReconstructor.Replay([
            new(1, "a", "ABC", 0.75m, tomorrow.AddTicks(-1), tomorrow),
            new(1, "b", "XYZ", 1m, tomorrow, null)
        ], [
            new(1, tomorrow.AddTicks(-1), new(-5m, Currency.EUR), false),
            new(1, tomorrow, new(50m, Currency.EUR), true)
        ], Start));

        Assert.Equal(new Holding(1, "ABC", 0.75m), Assert.Single(day.Holdings));
        Assert.Equal(-5m, day.Cash[Currency.EUR]);
        Assert.Empty(day.ExternalFlows);
    }

    [Fact]
    public void NoEventsBeforeCutoffProducesNoDays()
    {
        Assert.Empty(PortfolioReconstructor.Replay([], [], Start));
        Assert.Empty(PortfolioReconstructor.Replay([
            new(1, "a", "ABC", 1m, Friday, null)
        ], [
            new(1, Friday, new(1m, Currency.USD), true)
        ], Start.AddDays(-1)));
    }

    [Fact]
    public void IntradayRoundTripStillStartsHistoryAndLeavesNoHolding()
    {
        var days = PortfolioReconstructor.Replay([
            new(1, "a", "ABC", 1m, Friday, Friday.AddMinutes(1))
        ], [], Start.AddDays(1)).ToArray();
        Assert.Equal(new[] { Start, Start.AddDays(1) }, days.Select(day => day.Date));
        Assert.All(days, day => Assert.Empty(day.Holdings));
    }

    [Fact]
    public void RejectsInvalidLotsAndLedgerEntries()
    {
        var lot = new HistoricalLot(1, "a", "ABC", 1m, Friday, null);
        Assert.Throws<ArgumentException>(() => PortfolioReconstructor.Replay([
            lot with { ClosedAt = Friday.AddMinutes(-1) }
        ], [], Start).ToArray());
        Assert.Throws<ArgumentException>(() => PortfolioReconstructor.Replay([
            lot with { Symbol = " " }
        ], [], Start).ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => PortfolioReconstructor.Replay([
            lot with { Quantity = 0m }
        ], [], Start).ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => PortfolioReconstructor.Replay([], [
            new(1, Friday, new(1m, (Currency)99), true)
        ], Start).ToArray());
    }
}
