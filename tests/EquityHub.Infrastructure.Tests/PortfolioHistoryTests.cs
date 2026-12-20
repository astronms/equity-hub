using System.Text;
using EquityHub.Application;
using EquityHub.Domain;
using EquityHub.Infrastructure.Brokers.Xtb;
using EquityHub.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EquityHub.Infrastructure.Tests;

public sealed class PortfolioHistoryTests : IDisposable
{
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly HubContext db;
    private static readonly DateTime End = new(2025, 1, 8);
    private const string Cash = "ID,Type,Time,Amount,Position ID\n";
    private const string Open = "Position,Symbol,Type,Volume,Open time,Open price,Value,Category\n";

    public PortfolioHistoryTests()
    {
        connection.Open();
        db = new HubContext(new DbContextOptionsBuilder<HubContext>().UseSqlite(connection).Options);
        db.Database.Migrate();
    }

    private sealed class Rates : IExchangeRateProvider
    {
        public Task<decimal> GetPlnRateAsync(Currency currency, DateOnly date, CancellationToken cancellationToken = default)
            => Task.FromResult(currency == Currency.EUR ? 4m : throw new InvalidDataException());
    }

    private sealed class Quotes : IMarketPriceProvider
    {
        public Task<IReadOnlyList<MarketQuote>> GetAsync(string symbol, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<MarketQuote>>([
                new(symbol, new(2025, 1, 6), 27.5m, Currency.EUR),
                new(symbol, new(2025, 1, 7), 30m, Currency.EUR),
                new(symbol, new(2025, 1, 8), 40m, Currency.EUR)]);
    }

    private void Import(string csv, DateTime? asOf = null, string product = "Standard")
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var file = new ImportFile("report.csv", stream, new BrokerAccount("XTB", product, Currency.PLN, product), asOf ?? End);
        var result = Assert.Single(new ImportService(db, new XtbReportParser()).Import([file]));
        Assert.Empty(result.Issues);
        Assert.Equal("Imported", result.Status);
    }

    [Fact]
    public async Task RebuildsDailyHistoryUsingBrokerMarksBeforeQuotesAndLinksReturnsAcrossDeposit()
    {
        Import(Cash + "1,Deposit,2025-01-06,100,\n2,Stock purchase,2025-01-06,-100,A\n3,Deposit,2025-01-07,90,");
        Import(Open + "A,FUND.DE,buy,1,2025-01-06,25,130,ETF");
        var service = new PortfolioHistoryService(db, new Rates(), new Quotes());
        await service.BuildAsync();
        var history = await service.BuildAsync();
        Assert.Equal(new decimal?[] { 110, 210, 220 }, history.Series.Select(p => p.ValuePln));
        Assert.Equal(0.21m, history.Series[^1].CumulativeTwr);
        Assert.Equal(30m, history.Series[^1].ProfitPln);
        Assert.Equal(130m, history.Allocation!.ByCurrency.Single(x => x.Label == "EUR").ValuePln);
        Assert.Equal(130m, history.Allocation.ByAssetClass.Single(x => x.Label == "ETF").ValuePln);
        Assert.Equal(3, db.PortfolioSnapshots.Count());
        Assert.Equal(0.21m, db.PortfolioSnapshots.Single(x => x.Date == new DateOnly(2025, 1, 8)).CumulativeTwr);
        var offline = await new PortfolioHistoryService(db, new Rates(), null).BuildAsync();
        Assert.Equal(history.Series, offline.Series);
        Import(Cash + "4,Dividend,2025-01-07,1,A");
        Assert.Empty(db.PortfolioSnapshots);
    }

    [Fact]
    public async Task MissingBoundaryPriceIsNotFilledFromFutureOrReplacedWithZero()
    {
        Import(Cash + "1,Deposit,2025-01-06,100,\n2,Stock purchase,2025-01-06,-100,A\n3,Deposit,2025-01-07,90,");
        Import(Open + "A,FUND.DE,buy,1,2025-01-06,25,130,ETF");
        var report = await new PortfolioHistoryService(db, new Rates(), null).BuildAsync();
        Assert.Null(report.Series[0].ValuePln);
        Assert.Null(report.Series[1].MarketPln);
        Assert.Equal(220m, report.Series[^1].ValuePln);
        Assert.Null(report.Series[^1].CumulativeTwr);
        Assert.NotEmpty(report.Warnings);
    }

    [Fact]
    public async Task UsesEachHistoricalSnapshotOnlyOnceAndReducesQuantityOnPartialClose()
    {
        Import(Cash + "1,Deposit,2025-01-06,200,\n2,Stock purchase,2025-01-06,-200,A\n3,Stock sale,2025-01-07,125,A");
        Import(Open + "A,FUND.DE,buy,2,2025-01-06,25,210,ETF", End.AddDays(-2));
        Import("Position,Symbol,Type,Volume,Open time,Open price,Close time,Close price\nA,FUND.DE,buy,1,2025-01-06,25,2025-01-07,31");
        Import(Open + "A,FUND.DE,buy,1,2025-01-06,25,130,ETF");
        var history = await new PortfolioHistoryService(db, new Rates(), new Quotes()).BuildAsync();
        Assert.Equal(new decimal?[] { 210, 245, 255 }, history.Series.Select(x => x.ValuePln));
        Assert.Equal(0.275m, history.Series[^1].CumulativeTwr);
    }

    [Fact]
    public async Task InternalTransfersChangeOnlySelectedPortfolioContributions()
    {
        Import(Cash + "1,Deposit,2025-01-06,200,\n2,IKZE deposit,2025-01-07,-120,");
        Import(Cash + "3,IKZE deposit,2025-01-07,120,", product: "IKZE");
        var service = new PortfolioHistoryService(db, new Rates(), null);
        var total = await service.BuildAsync();
        var ikze = await service.BuildAsync("IKZE");
        Assert.Equal(0m, total.Series[1].ExternalFlowPln);
        Assert.Equal(200m, total.Series[^1].ValuePln);
        Assert.Equal(120m, ikze.Series[0].ExternalFlowPln);
        Assert.Equal(2, db.PortfolioSnapshots.Select(x => x.Scope).Distinct().Count());
    }

    public void Dispose()
    {
        db.Dispose();
        connection.Dispose();
    }
}
