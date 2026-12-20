using EquityHub.Domain;
using Xunit;

namespace EquityHub.Application.Tests;

public sealed class HistoricalSimulationTests
{
    private static readonly DateOnly Start = new(2025, 1, 6);

    private sealed class Prices(params MarketQuote[] quotes) : IMarketPriceProvider
    {
        public Task<IReadOnlyList<MarketQuote>> GetAsync(string symbol, DateOnly from, DateOnly to,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MarketQuote>>(quotes.Where(q => q.Symbol == symbol).ToArray());
    }

    private sealed class Rates(params (Currency Currency, DateOnly Date, decimal Rate)[] rates) : IExchangeRateProvider
    {
        public Task<decimal> GetPlnRateAsync(Currency currency, DateOnly date, CancellationToken cancellationToken = default) =>
            Task.FromResult(rates.Single(x => x.Currency == currency && x.Date == date).Rate);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(15)]
    [InlineData(20)]
    [InlineData(25)]
    [InlineData(30)]
    public async Task LongWindowsReserveAllDepositsUntilFirstListing(int years)
    {
        var end = new DateOnly(2026, 12, 20);
        var start = end.AddYears(-years);
        var first = end.AddMonths(-1);
        var prices = new Prices(new("A", first, 10, Currency.PLN), new("A", end, 12, Currency.PLN));
        var result = await new HistoricalSimulation(prices, new Rates()).RunAsync(
            [new("A", 1, 1)], start, end, 1000, 100, waitForQuotes: true);

        Assert.Equal(start, result.From);
        Assert.Equal(first, result.DeferredPurchases["A"]);
        Assert.Equal(years * 12, result.PaymentCount);
        var accumulated = 1000m + (years * 12 - 1) * 100;
        Assert.Equal(accumulated - 100, result.Series.Single(p => p.Date == first.AddDays(-1)).CashPln);
        Assert.Equal(accumulated, result.Series.Single(p => p.Date == first).MarketPln);
        Assert.Equal(accumulated * 0.2m, result.ProfitPln);
        Assert.Equal(0.2m, result.Series[^1].CumulativeTwr);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FullHistoryStartsWithFirstOrLastListingAccordingToCashPolicy(bool wait)
    {
        var next = Start.AddMonths(1);
        var end = next.AddDays(1);
        var prices = new Prices(new("A", Start, 10, Currency.PLN), new("A", next, 20, Currency.PLN),
            new("A", end, 20, Currency.PLN), new("B", next, 10, Currency.PLN), new("B", end, 10, Currency.PLN));
        var result = await new HistoricalSimulation(prices, new Rates()).RunAsync(
            [new("A", 1, 0.5m), new("B", 1, 0.5m)], null, end, 1000, 200, wait);
        Assert.Equal(wait ? Start : next, result.From);
        Assert.Equal(wait ? 1200m : 1000m, result.ContributedPln);
        Assert.Equal(wait ? 500m : 0m, result.ProfitPln);
    }

    [Fact]
    public async Task YoungerBenchmarkBuysWithSavedCashAndExecutesHolidayDepositOnlyOnce()
    {
        var listing = Start.AddMonths(1);
        var holiday = Start.AddMonths(2);
        var end = holiday.AddDays(2);
        var prices = new Prices(new("ETFBW20TR.PL", listing, 10, Currency.PLN),
            new("ETFBW20TR.PL", holiday.AddDays(1), 20, Currency.PLN), new("ETFBW20TR.PL", end, 30, Currency.PLN));
        var reference = await new HistoricalSimulation(prices, new Rates()).RunAsync(
            [new("Gotówka", 1, 1)], Start, end, 1000, 100, waitForQuotes: true);
        var comparison = await new StrategyComparison(prices, new Rates()).CompareAsync(
            reference, ModelStrategy.Presets.Where(s => s.Name == "Akcje polskie"));
        var result = comparison.Outcomes[1].Result;
        Assert.Equal(listing, result.DeferredPurchases["ETFBW20TR.PL"]);
        Assert.Equal(1, result.DelayedPayments);
        Assert.Equal(2, result.PaymentCount);
        Assert.Equal(100m, result.Series.Single(p => p.Date == holiday).CashPln);
        Assert.Equal(reference.Series.Select(p => (p.Date, p.ExternalFlowPln, p.NetContributionsPln)),
            result.Series.Select(p => (p.Date, p.ExternalFlowPln, p.NetContributionsPln)));
        Assert.Equal(3450m, result.EndPln);
    }

    [Fact]
    public async Task BenchmarksTradeOnOriginalPaymentDatesEvenAfterDelayedOpening()
    {
        var first = Start.AddDays(2);
        var due = Start.AddMonths(1);
        var end = due.AddDays(2);
        var prices = new Prices(new("A", first, 10, Currency.PLN), new("A", due, 10, Currency.PLN),
            new("A", end, 10, Currency.PLN), new("SPYY.DE", first, 10, Currency.EUR),
            new("SPYY.DE", due, 5, Currency.EUR), new("SPYY.DE", end, 10, Currency.EUR),
            new("EUNA.DE", first, 2, Currency.EUR), new("EUNA.DE", due, 2, Currency.EUR),
            new("EUNA.DE", end, 2, Currency.EUR));
        var rates = new Rates((Currency.EUR, first, 4), (Currency.EUR, due, 4), (Currency.EUR, end, 4));
        var reference = await new HistoricalSimulation(prices, rates).RunAsync([new("A", 1, 1)], Start, end, 1000, 1000);
        var result = await new StrategyComparison(prices, rates).CompareAsync(reference,
            ModelStrategy.Presets.Where(s => s.Name is "Akcje globalne" or "Globalny 60/40"));

        Assert.Empty(result.Warnings);
        var stocks = result.Outcomes.Single(o => o.Name == "Akcje globalne");
        Assert.Equal(3000m, stocks.Result.EndPln);
        Assert.Equal(1000m, stocks.DifferencePln);
        Assert.Equal(-0.5m, stocks.MaxDrawdown); // The deposit masks the drop in the raw balance.
        Assert.Null(stocks.AnnualGrowth);
        var mixed = result.Outcomes.Single(o => o.Name == "Globalny 60/40");
        Assert.Equal(2600m, mixed.Result.EndPln);
        Assert.Equal(-0.3m, mixed.MaxDrawdown);
        Assert.Equal(reference.Series.Select(p => (p.Date, p.ExternalFlowPln, p.NetContributionsPln)),
            mixed.Result.Series.Select(p => (p.Date, p.ExternalFlowPln, p.NetContributionsPln)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MissingRequiredCloseExcludesOnlyAffectedStrategy(int missing)
    {
        var dates = new[] { Start, Start.AddMonths(1), Start.AddMonths(1).AddDays(3) };
        var prices = new Prices(dates.Where((_, i) => i != missing)
            .Select(d => new MarketQuote("SPYY.DE", d, 10, Currency.PLN))
            .Concat(dates.Select(d => new MarketQuote("SXR8.DE", d, 100, Currency.PLN))).ToArray());
        var reference = await new HistoricalSimulation(prices, new Rates()).RunAsync(
            [new("Gotówka", 1, 1)], Start, dates[^1], 500, 300);
        var result = await new StrategyComparison(prices, new Rates()).CompareAsync(reference, ModelStrategy.Presets.Take(2));

        Assert.Contains("Akcje globalne", Assert.Single(result.Warnings));
        Assert.Equal(new[] { "Twój portfel", "S&P 500" }, result.Outcomes.Select(o => o.Name));
        Assert.Equal(800m, result.Outcomes[1].Result.EndPln);
    }

    [Fact]
    public async Task AnnualGrowthUsesTimeWeightedIndexNotAccountGrowth()
    {
        var dates = Enumerable.Range(0, 25).Select(n => Start.AddMonths(n)).ToArray();
        var prices = new Prices(dates.Select(d =>
            new MarketQuote("SPYY.DE", d, d == dates[^1] ? 121 : 100, Currency.PLN)).ToArray());
        var reference = await new HistoricalSimulation(prices, new Rates()).RunAsync(
            [new("Gotówka", 1, 1)], Start, dates[^1], 1000, 500);
        var result = await new StrategyComparison(prices, new Rates()).CompareAsync(reference, ModelStrategy.Presets.Take(1));

        Assert.Equal(0m, result.Outcomes[0].AnnualGrowth);
        Assert.Equal(0.10m, result.Outcomes[1].AnnualGrowth!.Value, 12);
        Assert.Equal(0m, result.Outcomes[1].MaxDrawdown);
        Assert.Equal(24, result.Outcomes[1].Result.PaymentCount);
    }

    [Fact]
    public async Task TwoYearsOfPurchasesDoNotCountDepositsAsProfit()
    {
        var quotes = Enumerable.Range(0, 25).Select(month =>
            new MarketQuote("A", Start.AddMonths(month), month == 24 ? 20 : 10, Currency.PLN)).ToArray();
        var result = await new HistoricalSimulation(new Prices(quotes), new Rates()).RunAsync(
            [new("A", 1, 1)], Start, Start.AddYears(2), 1000, 500);

        Assert.Equal(24, result.PaymentCount);
        Assert.Equal(13000m, result.ContributedPln);
        Assert.Equal(25500m, result.EndPln);
        Assert.Equal(12500m, result.ProfitPln);
        Assert.Equal(12500m / 13000m, result.ReturnFraction);
        Assert.Equal(1m, result.Series[^1].CumulativeTwr);
    }

    [Fact]
    public async Task UsesEachPurchasesFxAndDoesNotDriftAfterShortMonthOrHoliday()
    {
        var jan = new DateOnly(2024, 1, 31);
        var feb = jan.AddMonths(1);
        var mar = jan.AddMonths(2);
        var apr = mar.AddDays(2);
        var end = apr.AddDays(1);
        var prices = new Prices(new("A", jan, 20, Currency.USD), new("A", feb, 10, Currency.USD),
            new("A", mar.AddDays(-2), 10, Currency.USD), new("A", apr, 20, Currency.USD),
            new("A", end, 10, Currency.USD));
        var rates = new Rates((Currency.USD, jan, 5), (Currency.USD, feb, 4), (Currency.USD, mar.AddDays(-2), 4),
            (Currency.USD, apr, 5), (Currency.USD, end, 5));
        var result = await new HistoricalSimulation(prices, rates).RunAsync(
            [new("A", 80, 0.8m), new("Gotówka", 20, 0.2m)], jan, end, 500, 250);

        Assert.Equal(new[] { jan, feb, apr }, result.Series.Where(p => p.ExternalFlowPln > 0).Select(p => p.Date));
        Assert.Equal(750m, result.Series.Single(p => p.Date == mar).NetContributionsPln);
        Assert.Equal(200m, result.Series[^1].CashPln);
        Assert.Equal(550m, result.Series[^1].MarketPln); // (4 + 5 + 2) units at 50 PLN
        Assert.Equal(-250m, result.ProfitPln);
    }

    [Fact]
    public async Task ReservesCashUntilNewFundTradesAndInvestsItWithThatMonthsPayment()
    {
        var second = Start.AddMonths(1);
        var third = Start.AddMonths(2);
        var last = third.AddDays(1);
        var prices = new Prices(new("A", Start, 10, Currency.PLN), new("A", second, 20, Currency.PLN),
            new("A", third, 20, Currency.PLN), new("A", last, 20, Currency.PLN),
            new("B", third, 10, Currency.PLN), new("B", last, 20, Currency.PLN));
        var result = await new HistoricalSimulation(prices, new Rates()).RunAsync(
            [new("A", 50, 0.5m), new("B", 50, 0.5m)], Start, last, 1000, 100, waitForQuotes: true);

        Assert.Equal(third, result.DeferredPurchases["B"]);
        Assert.Equal(550m, result.Series.Single(p => p.Date == second).CashPln);
        var purchase = result.Series.Single(p => p.Date == third);
        Assert.Equal(0m, purchase.CashPln);
        Assert.Equal(100m, purchase.ExternalFlowPln);
        Assert.Equal(1700m, purchase.ValuePln);
        Assert.Equal(2300m, result.EndPln);
        Assert.Equal(1100m, result.ProfitPln);
    }

    [Fact]
    public async Task ExcludesPaymentDueAfterLastClose()
    {
        var end = Start.AddMonths(1);
        var prices = new Prices(new("A", Start, 100, Currency.PLN), new("A", end.AddDays(-1), 110, Currency.PLN));
        var result = await new HistoricalSimulation(prices, new Rates()).RunAsync([new("A", 1, 1)], Start, end, 100, 50);
        Assert.Equal(0, result.PaymentCount);
        Assert.Equal(10m, result.ProfitPln);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("0.001")]
    public async Task RejectsInvalidMonthlyAmount(string amount)
    {
        var simulation = new HistoricalSimulation(new Prices(), new Rates());
        await Assert.ThrowsAsync<InvalidDataException>(() => simulation.RunAsync(
            [new("Gotówka", 1, 1)], Start, Start.AddMonths(1), 100, decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task BuysOnFirstCommonCloseAndHoldsUnitsAcrossPriceAndCurrencyChanges()
    {
        var entry = Start.AddDays(1);
        var middle = Start.AddDays(3);
        var exit = Start.AddDays(4);
        var prices = new Prices(
            new("A.PL", Start, 5, Currency.PLN), new("A.PL", entry, 30, Currency.PLN),
            new("A.PL", middle, 60, Currency.PLN), new("A.PL", exit, 15, Currency.PLN),
            new("B.US", entry, 25, Currency.USD), new("B.US", Start.AddDays(2), 80, Currency.USD),
            new("B.US", middle, 20, Currency.USD), new("B.US", exit, 50, Currency.USD),
            new("B.US", exit.AddDays(3), 100, Currency.USD));
        var rates = new Rates((Currency.USD, entry, 4), (Currency.USD, middle, 5), (Currency.USD, exit, 3));
        var weights = AllocationCalculator.Calculate([
            new("A.PL", Currency.PLN, "Akcje", 600), new("B.US", Currency.USD, "Akcje", 300),
            new("Gotówka", Currency.EUR, "Gotówka", 100)]).ByInstrument;

        var result = await new HistoricalSimulation(prices, rates).RunAsync(weights, Start, exit.AddDays(3), 1000m);

        Assert.Equal(entry, result.From);
        Assert.Equal(exit, result.To);
        Assert.Equal(-0.15m, result.ReturnFraction);
        Assert.Equal(new HistoryPoint[]
        {
            new(entry, 100, 900, 1000, 1000, 0),
            new(Start.AddDays(2), 100, null, 0, 1000, null),
            new(middle, 100, 1500, 0, 1000, 0.6m),
            new(exit, 100, 750, 0, 1000, -0.15m)
        }, result.Series);
    }

    [Fact]
    public async Task UsesOnlyRequestedDatesWithoutFillingMissingClosesOrRoundingUnits()
    {
        var end = Start.AddDays(2);
        var prices = new Prices(new("A", Start.AddDays(-1), 1, Currency.PLN), new("A", Start, 3, Currency.PLN),
            new("A", end, 6, Currency.PLN), new("A", end.AddDays(1), 7, Currency.PLN));
        var result = await new HistoricalSimulation(prices, new Rates()).RunAsync([new("A", 10, 1)], Start, end, 10m);

        Assert.Equal(new decimal?[] { 10, null, 20 }, result.Series.Select(x => x.ValuePln));
        Assert.Equal(1m, result.ReturnFraction);
    }

    [Fact]
    public async Task KeepsCashOnlyPortfolioFlatAndIgnoresZeroValueInstruments()
    {
        var simulation = new HistoricalSimulation(new Prices(), new Rates());
        var result = await simulation.RunAsync([new("Gotówka", 125, 1), new("A", 0, 0)], Start, Start.AddDays(2), 125m);

        Assert.Equal(0m, result.ReturnFraction);
        Assert.Equal(new decimal?[] { 125, 125, 125 }, result.Series.Select(x => x.ValuePln));
    }

    [Fact]
    public async Task CannotInferReturnFromOnlyOneCommonClose()
    {
        var prices = new Prices(new("A", Start, 10, Currency.PLN), new("A", Start.AddDays(1), 11, Currency.PLN),
            new("B", Start.AddDays(1), 20, Currency.PLN), new("B", Start.AddDays(2), 22, Currency.PLN));
        var simulation = new HistoricalSimulation(prices, new Rates());
        await Assert.ThrowsAsync<InvalidDataException>(() => simulation.RunAsync(
            [new("A", 50, 0.5m), new("B", 50, 0.5m)], Start, Start.AddDays(2), 100m));
    }

    [Fact]
    public async Task IdentifiesUnquotedInstrumentRatherThanRedistributingItsWeight()
    {
        var simulation = new HistoricalSimulation(new Prices(), new Rates());
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => simulation.RunAsync(
            [new("Gotówka", 50, 0.5m), new("ABC.US", 50, 0.5m)], Start, Start.AddDays(2), 100m));
        Assert.Contains("ABC.US", error.Message);
    }

    [Fact]
    public async Task RejectsNonpositiveStartingCapital()
    {
        var simulation = new HistoricalSimulation(new Prices(), new Rates());
        await Assert.ThrowsAsync<InvalidDataException>(() => simulation.RunAsync(
            [new("Gotówka", 100, 1)], Start, Start.AddDays(2), 0m));
    }

    [Fact]
    public async Task RejectsMissingExchangeValueInsteadOfTreatingForeignCloseAsPln()
    {
        var end = Start.AddDays(1);
        var prices = new Prices(new("A", Start, 5, Currency.EUR), new("A", end, 6, Currency.EUR));
        var rates = new Rates((Currency.EUR, Start, 4), (Currency.EUR, end, 0));
        var simulation = new HistoricalSimulation(prices, rates);
        await Assert.ThrowsAsync<InvalidDataException>(() => simulation.RunAsync([new("A", 100, 1)], Start, end, 100m));
    }

    [Fact]
    public async Task InvestsChosenCapitalAtPortfolioWeightsUntilLatestCommonSession()
    {
        var today = Start.AddYears(5);
        var prices = new Prices(new("A", Start, 100, Currency.PLN), new("A", today.AddDays(-2), 150, Currency.PLN),
            new("B", Start, 50, Currency.PLN), new("B", today.AddDays(-2), 40, Currency.PLN));
        var result = await new HistoricalSimulation(prices, new Rates()).RunAsync(
            [new("A", 600, 0.6m), new("B", 300, 0.3m), new("Gotówka", 100, 0.1m)], Start, today, 10000);
        Assert.Equal(today.AddDays(-2), result.To);
        Assert.Equal(10000m, result.StartPln);
        Assert.Equal(12400m, result.EndPln);
        Assert.Equal(2400m, result.ProfitPln);
        Assert.Equal(0.24m, result.ReturnFraction);
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(30, 0)]
    public async Task DoesNotPresentTruncatedHistoryAsTheRequestedPeriod(int lateStart, int staleEnd)
    {
        var end = Start.AddYears(1);
        var prices = new Prices(new("A", Start.AddDays(lateStart), 10, Currency.PLN),
            new("A", end.AddDays(-staleEnd), 20, Currency.PLN));
        await Assert.ThrowsAsync<InvalidDataException>(() => new HistoricalSimulation(prices, new Rates())
            .RunAsync([new("A", 10, 1m)], Start, end, 1000m));
    }
}
