using System.Text;
using EquityHub.Application;
using EquityHub.Domain;
using EquityHub.Infrastructure.Brokers.Xtb;
using EquityHub.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EquityHub.Infrastructure.Tests;

public sealed class ImportServiceTests : IDisposable
{
    private static readonly BrokerAccount Standard = new("XTB", "10001", Currency.PLN);
    private static readonly BrokerAccount Retirement = new("XTB", "10002", Currency.PLN, "IKZE");
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly DbContextOptions<HubContext> options;

    public ImportServiceTests()
    {
        connection.Open();
        options = new DbContextOptionsBuilder<HubContext>().UseSqlite(connection).Options;
        using var db = new HubContext(options);
        db.Database.Migrate();
    }

    public void Dispose() => connection.Dispose();

    private static ImportFile Csv(string name, BrokerAccount account, string text) =>
        new(name, new MemoryStream(Encoding.UTF8.GetBytes(text)), account, new DateTime(2026, 2, 1), "Shared");

    private IReadOnlyList<ImportResult> Import(params ImportFile[] files)
    {
        using var db = new HubContext(options);
        try
        {
            return new ImportService(db, new XtbReportParser()).Import(files);
        }
        finally
        {
            foreach (var file in files) file.Content.Dispose();
        }
    }

    [Fact]
    public void ReplayingMultipleFilesPreservesExactAmountsAndRecordsEveryAttempt()
    {
        IReadOnlyList<ImportResult> ImportReports() => Import(
            Csv("cash.csv", Standard, """
                ID,Type,Time,Amount,Position ID
                1,Stock purchase,2026-01-05,-123456789.123456789,301
                """),
            Csv("open.csv", Standard, """
                Position,Symbol,Type,Volume,Open time,Open price,Market value
                301,TEST.PL,buy,0.123456789123456789,2026-01-05,15,2.3456789123456789
                """),
            Csv("closed.csv", Standard, """
                Position,Symbol,Type,Volume,Open time,Open price,Close time,Close price,Commission
                302,TEST.PL,buy,2,2026-01-03,10,2026-01-04,12,-0.123456789123456789
                """));

        var first = ImportReports();
        Assert.Equal(3, first.Count);
        Assert.All(first, result => Assert.Equal(("Imported", 1), (result.Status, result.Added)));
        var replay = ImportReports();
        Assert.Equal(3, replay.Count);
        Assert.All(replay, result => Assert.Equal(("Duplicate", 0), (result.Status, result.Added)));

        using var db = new HubContext(options);
        var cash = Assert.Single(db.CashOperations);
        Assert.Equal(-123456789.123456789m, cash.Amount);
        Assert.Equal("301", cash.PositionId);
        var open = Assert.Single(db.OpenPositions);
        Assert.Equal(0.123456789123456789m, open.Quantity);
        Assert.Equal(2.3456789123456789m, open.MarketValue);
        Assert.Equal(-0.123456789123456789m, Assert.Single(db.ClosedPositions).Commission);
        Assert.Equal(3, db.Batches.Count(b => b.Status == "Imported"));
        Assert.Equal(3, db.Batches.Count(b => b.Status == "Duplicate"));
    }

    [Fact]
    public void OverlappingOperationIdsAndIdenticalFilesAreDeduplicatedOnlyWithinOneAccount()
    {
        const string first = "ID,Type,Time,Amount\n1,Deposit,2026-01-01,100";
        var results = Import(
            Csv("first.csv", Standard, first),
            Csv("extended.csv", Standard, first + "\n2,Dividend,2026-01-02,5"),
            Csv("first.csv", Retirement, first));

        Assert.Equal((1, 1), (results[1].Added, results[1].Duplicates));
        Assert.Equal((1, 0), (results[2].Added, results[2].Duplicates));
        using var db = new HubContext(options);
        var portfolio = Assert.Single(db.Portfolios);
        Assert.Equal("Shared", portfolio.Name);
        var accounts = db.Accounts.ToDictionary(a => a.Number);
        Assert.Equal(2, accounts.Count);
        Assert.All(accounts.Values, account => Assert.Equal(portfolio.Id, account.PortfolioId));
        Assert.Equal("IKZE", accounts[Retirement.Number].Product);
        var standardId = accounts[Standard.Number].Id;
        var retirementId = accounts[Retirement.Number].Id;
        Assert.Equal(new[] { "1", "2" }, db.CashOperations.Where(c => c.AccountId == standardId)
            .OrderBy(c => c.ExternalId).Select(c => c.ExternalId).ToArray());
        Assert.Equal("1", db.CashOperations.Single(c => c.AccountId == retirementId).ExternalId);
    }

    [Fact]
    public void InvalidRowRejectsItsWholeFileWithoutRollingBackOrSkippingOtherFiles()
    {
        var results = Import(
            Csv("before.csv", Standard, "ID,Type,Time,Amount\n1,Deposit,2026-01-01,100"),
            Csv("invalid.csv", Standard, """
                ID,Type,Time,Amount
                2,Deposit,2026-01-02,50
                3,Deposit,2026-01-03,invalid
                """),
            Csv("after.csv", Standard, "ID,Type,Time,Amount\n4,Deposit,2026-01-04,25"));

        Assert.Equal(new[] { "Imported", "Rejected", "Imported" }, results.Select(r => r.Status));
        Assert.Equal(0, results[1].Added);
        Assert.Equal(3, Assert.Single(results[1].Issues).Row);
        using var db = new HubContext(options);
        Assert.Equal(new[] { "1", "4" }, db.CashOperations.OrderBy(c => c.ExternalId).Select(c => c.ExternalId).ToArray());
        Assert.Equal("Rejected", db.Batches.Single(b => b.FileName == "invalid.csv").Status);
    }

    [Fact]
    public void KeepsSuccessiveValuationsButRejectsConflictingValuesForOneSnapshot()
    {
        const string data = "Position,Symbol,Type,Volume,Open time,Open price,Value\n1,ABC,buy,2,2026-01-01,10,25";
        var results = Import(Csv("first.csv", Standard, data),
            Csv("next.csv", Standard, data) with { AsOf = new DateTime(2026, 2, 2) },
            Csv("conflict.csv", Standard, data.Replace(",25", ",26")));
        Assert.Equal(new[] { "Imported", "Imported", "Rejected" }, results.Select(x => x.Status));
        using var db = new HubContext(options);
        Assert.Equal(2, db.OpenPositions.Select(x => x.AsOf).Distinct().Count());
        Assert.All(db.OpenPositions, x => Assert.Equal(25m, x.MarketValue));
    }

    [Fact]
    public void ConflictingIdRollsBackEarlierRowsOfThatFile()
    {
        const string header = "ID,Type,Time,Amount\n";
        var results = Import(Csv("first.csv", Standard, header + "1,Deposit,2026-01-01,100"),
            Csv("conflict.csv", Standard, header + "2,Deposit,2026-01-02,50\n1,Deposit,2026-01-01,101"));
        Assert.Equal("Rejected", results[1].Status);
        using var db = new HubContext(options);
        Assert.Equal(100m, Assert.Single(db.CashOperations).Amount);
    }

    [Fact]
    public void DoesNotGuessBetweenMultiplePossibleTransferLegs()
    {
        const string header = "ID,Type,Time,Amount\n";
        Import(Csv("debit.csv", Standard, header + "1,IKZE deposit,2026-01-01,-100"),
            Csv("credit.csv", Retirement, header + "2,IKZE deposit,2026-01-01,100"),
            Csv("extra.csv", Retirement, header + "3,IKZE deposit,2026-01-01,100"));
        using var db = new HubContext(options);
        Assert.Equal(3, db.CashOperations.Count());
        Assert.Empty(db.Transfers);
    }

    [Fact]
    public void PairsOppositeIkzeDepositsAcrossSeparateImportsOnlyOnce()
    {
        const string debit = "ID,Type,Time,Amount\n10,IKZE deposit,2026-01-10 12:30:45,-125.50";
        const string credit = "ID,Type,Time,Amount\n20,IKZE deposit,2026-01-10 12:30:45,125.50";
        Import(Csv("incoming.csv", Retirement, credit));
        using var db = new HubContext(options);
        Assert.Empty(db.Transfers);

        Import(Csv("outgoing.csv", Standard, debit));
        Import(Csv("incoming.csv", Retirement, credit));
        var transfer = Assert.Single(db.Transfers);
        var outgoing = db.CashOperations.Single(c => c.Id == transfer.OutgoingId);
        var incoming = db.CashOperations.Single(c => c.Id == transfer.IncomingId);
        Assert.Equal("10", outgoing.ExternalId);
        Assert.Equal("20", incoming.ExternalId);
        Assert.NotEqual(outgoing.AccountId, incoming.AccountId);
        Assert.Equal(0m, outgoing.Amount + incoming.Amount);
    }
}
