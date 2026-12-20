using System.Text;
using EquityHub.Application;
using EquityHub.Domain;
using EquityHub.Infrastructure.Brokers.Xtb;
using EquityHub.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EquityHub.Infrastructure.Tests;

public sealed class PortfolioAnalyticsTests : IDisposable
{
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly HubContext db;
    private readonly PortfolioAnalytics analytics;
    private static readonly DateTime End = new(2026, 1, 1);
    private const string Cash = "ID,Type,Time,Amount,Position ID\n";
    private const string Open = "Position,Symbol,Type,Volume,Open time,Open price,Value,Gross Profit\n";

    public PortfolioAnalyticsTests()
    {
        connection.Open();
        db = new HubContext(new DbContextOptionsBuilder<HubContext>().UseSqlite(connection).Options);
        db.Database.Migrate();
        analytics = new PortfolioAnalytics(db, new Rates());
    }

    private sealed class Rates : IExchangeRateProvider
    {
        public Task<decimal> GetPlnRateAsync(Currency currency, DateOnly date, CancellationToken cancellationToken = default)
            => Task.FromResult(currency == Currency.USD ? date.Year == 2025 ? 4m : 5m : throw new InvalidDataException());
    }

    private void Import(string csv, string product = "Standard", Currency currency = Currency.PLN, DateTime? date = null)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var file = new ImportFile("report.csv", stream, new BrokerAccount("XTB", product, currency, product), date ?? End);
        var result = Assert.Single(new ImportService(db, new XtbReportParser()).Import([file]));
        Assert.Empty(result.Issues);
        Assert.Equal("Imported", result.Status);
    }

    [Fact]
    public async Task CalculatesPartialSaleFromActualSettlementsWithoutCountingDividendsAsDeposits()
    {
        Import(Cash + "1,Deposit,2025-01-01,1000,\n2,Stock purchase,2025-01-02,-150,P\n3,Stock purchase,2025-01-02,-50,P\n4,Stock sale,2025-02-01,130,P\n5,Dividend,2025-03-01,10,\n6,Withholding tax,2025-03-01,-2,\n7,Commission,2025-03-01,-1,");
        Import("Position,Symbol,Type,Volume,Open time,Open price,Close time,Close price\nP,ABC,buy,1,2025-01-02,25,2025-02-01,32");
        Import(Open + "P,ABC,buy,1,2025-01-02,25,140,40", date: End.AddDays(-1));
        Import(Open + "P,ABC,buy,1,2025-01-02,25,120,20");
        var report = await analytics.AnalyzeAsync();
        Assert.True(report.UsesFifo);
        Assert.Equal(937m, report.Balance.CashPln);
        Assert.Equal(1057m, report.Profit.Value);
        Assert.Equal(30m, report.Profit.Realized);
        Assert.Equal(20m, report.Profit.Unrealized);
        Assert.Equal(7m, report.Profit.Other);
        Assert.Equal(8m, Assert.Single(report.Dividends.Annual).Net);
        Assert.InRange(report.Xirr!.Value, 0.05699999m, 0.05700001m);
    }

    [Fact]
    public async Task SelectsOnlyExternalLegsForEachPortfolio()
    {
        Import(Cash + "1,Deposit,2025-01-01,100,\n2,IKZE deposit,2025-02-01,-90,");
        Import(Cash + "3,IKZE deposit,2025-02-01,90,", "IKZE");
        var all = await analytics.AnalyzeAsync();
        var retirement = await analytics.AnalyzeAsync("IKZE");
        var standard = await analytics.AnalyzeAsync(accountId: db.Accounts.Single(x => x.Product == "Standard").Id);
        Assert.Single(all.Balance.InvestorFlows);
        Assert.Equal(100m, all.Profit.Value);
        Assert.Equal(90m, retirement.Balance.NetContributionsPln);
        Assert.Equal(10m, standard.Balance.NetContributionsPln);
    }

    [Fact]
    public async Task RevaluesForeignCashAndSeparatesHistoricalIncomeFromExchangeGains()
    {
        Import(Cash + "1,Deposit,2025-01-01,100,\n2,Dividend,2025-06-01,10,", currency: Currency.USD);
        var report = await analytics.AnalyzeAsync();
        Assert.Equal(400m, report.Balance.NetContributionsPln);
        Assert.Equal(550m, report.Profit.Value);
        Assert.Equal(150m, report.Profit.Total);
        Assert.Equal(40m, Assert.Single(report.Dividends.Monthly).Gross);
    }

    [Fact]
    public async Task ReportsBrokerSplitWhenSettlementsCannotBeLinked()
    {
        Import(Cash + "1,Deposit,2025-01-01,100,\n2,Stock purchase,2025-01-02,-100,");
        Import(Open + "P,ABC,buy,1,2025-01-02,100,110,10");
        var report = await analytics.AnalyzeAsync();
        Assert.False(report.UsesFifo);
        Assert.NotEmpty(report.Warnings);
        Assert.Equal(10m, report.Profit.Unrealized);
    }

    [Fact]
    public async Task DoesNotMixDifferentReportingDates()
    {
        Import(Cash + "1,Deposit,2025-01-01,100,");
        Import(Cash + "2,Deposit,2025-01-01,100,", "IKE", date: End.AddDays(-1));
        await Assert.ThrowsAsync<InvalidDataException>(() => analytics.AnalyzeAsync());
    }

    public void Dispose()
    {
        db.Dispose();
        connection.Dispose();
    }
}
