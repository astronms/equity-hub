using System.Text;
using ClosedXML.Excel;
using EquityHub.Application;
using EquityHub.Domain;
using EquityHub.Infrastructure.Brokers.Xtb;
using Xunit;

namespace EquityHub.Infrastructure.Tests;

public class XtbReportParserTests
{
    private static readonly BrokerAccount Account = new("XTB", "123", Currency.PLN);
    private readonly IBrokerReportParser parser = new XtbReportParser();
    private BrokerReport Csv(string text)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        return parser.Parse(stream, "report.csv", Account);
    }

    [Fact]
    public void ReadsAllSheetsWithMetadataAndNativeDates()
    {
        using var book = new XLWorkbook();
        using var stream = new MemoryStream();
        var date = new DateTime(2025, 1, 15, 13, 30, 0);
        void Sheet(string name, string header, params object[] values)
        {
            var sheet = book.AddWorksheet(name);
            sheet.Cell("A1").Value = "XTB";
            sheet.Cell("B5").InsertData(new[] { header.Split('|') });
            sheet.Cell("B6").InsertData(new[] { values });
        }
        Sheet("Cash Operations", "ID|Type|Time|Amount", 123, "Withholding tax", date, -1.25m);
        Sheet("Closed Positions", "Position|Symbol|Type|Volume|Open time|Open price|Close time|Close price|Commission",
            234, "ABC.US", "BUY", 0.125m, date, 100, date.AddDays(1), 120, -2);
        Sheet("Open Positions", "Position|Symbol|Type|Volume|Open time|Open price|Market price",
            345, "ETF.DE", "buy", 2, date, 50, 55);
        book.SaveAs(stream);
        stream.Position = 0;
        var result = parser.Parse(stream, "xtb.xlsx", Account);
        Assert.Empty(result.Issues);
        var tax = Assert.Single(result.CashOperations);
        Assert.Equal(CashKind.WithholdingTax, tax.Kind);
        Assert.Equal(new Money(-1.25m, Currency.PLN), tax.Value);
        var position = Assert.Single(result.ClosedPositions);
        Assert.Equal(date, position.Opening.Time);
        Assert.Equal(0.125m, position.Closing.Quantity);
        Assert.Equal(Side.Sell, position.Closing.Side);
        Assert.Equal(new Money(-2, Currency.PLN), position.Commission);
        Assert.Equal(55m, Assert.Single(result.OpenPositions).MarketPrice);
    }

    [Theory]
    [InlineData("My Trades", "EUR", "Standard", Currency.EUR)]
    [InlineData("IKE", null, "IKE", Currency.PLN)]
    [InlineData("IKZE", null, "IKZE", Currency.PLN)]
    public void ReadsAccountFromSummaryEvenWhenCashSheetComesFirst(
        string product, string? currency, string expectedProduct, Currency expectedCurrency)
    {
        using var book = new XLWorkbook();
        using var stream = new MemoryStream();
        var date = new DateTime(2025, 2, 1, 12, 30, 45, 123);
        var cash = book.AddWorksheet("Cash Operations");
        var open = book.AddWorksheet("Open Positions");
        cash.Cell("A1").Value = "Account number";
        cash.Cell("B1").Value = "00123";
        open.Cell("A1").Value = "Account number";
        open.Cell("B1").Value = expectedProduct == "Standard" ? "00123" : "99999";
        cash.Cell("A5").InsertData(new[] { "Type|Time|Amount|ID|Product|Position ID".Split('|') });
        cash.Cell("A6").InsertData(new[] { new object[] { "Stock purchase", date, -30m, 1, product, "0042" } });
        open.Cell("A3").Value = "Data as of report generated";
        open.Cell("B3").Value = date;
        open.Cell("A4").InsertData(new[] { "Product|Metric|Amount|Currency".Split('|') });
        open.Cell("A5").Value = product;
        open.Cell("B5").Value = "Open position value";
        open.Cell("C5").Value = 37.12m;
        if (currency is not null) open.Cell("D5").Value = currency;
        open.Cell("A9").InsertData(new[] { "Product|Instrument/Position|Ticker|Type|Volume|Open price|Open time (UTC)|Current price|Value".Split('|') });
        open.Cell("A10").InsertData(new[] { new object[] { product, "0042", "TEST.US", "BUY", 2, 15, date, 18, 37.12m } });
        book.SaveAs(stream);
        stream.Position = 0;

        var result = parser.Parse(stream, "report.xlsx");

        Assert.Empty(result.Issues);
        Assert.Equal(new BrokerAccount("XTB", "00123", expectedCurrency, expectedProduct), result.Account);
        Assert.Equal(date, result.AsOf);
        var operation = Assert.Single(result.CashOperations);
        Assert.Equal(new Money(-30m, expectedCurrency), operation.Value);
        var position = Assert.Single(result.OpenPositions);
        Assert.Equal("0042", operation.PositionId);
        Assert.Equal(position.Opening.PositionId, operation.PositionId);
        Assert.Equal(new Money(37.12m, expectedCurrency), position.MarketValue);
    }

    [Fact]
    public void ReadsRetirementProductFromOperationsWithoutSummary()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("""
            Account number;987
            ID;Type;Time;Amount;Product
            12;Dividend;2025-01-02;5;ike
            """));
        var result = parser.Parse(stream, "cash.csv");
        Assert.Equal(new BrokerAccount("XTB", "987", Currency.PLN, "IKE"), result.Account);
        Assert.Equal(new Money(5, Currency.PLN), Assert.Single(result.CashOperations).Value);
    }

    [Fact]
    public void RejectsMismatchedAccountNumbers()
    {
        Assert.Throws<InvalidDataException>(() => Csv("Account number;987\nID;Type;Time;Amount\n"));
    }

    [Theory]
    [InlineData("ID;Type;Time;Amount\n")]
    [InlineData("Account number;987\nID;Type;Time;Amount;Product\n1;Deposit;2025-01-01;5;My Trades\n")]
    public void RequiresExplicitAccountWhenNumberOrStandardCurrencyIsMissing(string text)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        Assert.Throws<InvalidDataException>(() => parser.Parse(stream, "cash.csv"));
    }

    [Fact]
    public void PreservesQuotedCommentAndUnknownOperations()
    {
        var result = Csv("ID;Type;Time;Amount;Currency;Comment\n001;Dividend;15.01.2025 13:30;1 234,56;USD;\"A; B\"\n002;Bonus;2025-01-16;1;EUR;");
        Assert.True(result.IsValid);
        var dividend = result.CashOperations[0];
        Assert.Equal("001", dividend.ExternalId);
        Assert.Equal("A; B", dividend.Comment);
        Assert.Equal(new Money(1234.56m, Currency.USD), dividend.Value);
        Assert.Equal(CashKind.Other, result.CashOperations[1].Kind);
        Assert.Equal(3, Assert.Single(result.Issues).Row);
    }

    [Theory]
    [InlineData("ID,Type,Time\n1,Deposit,2025-01-01", 1)]
    [InlineData("ID,Type,Time,Amount\n1,Deposit,bad,10", 2)]
    [InlineData("ID,Type,Time,Amount\n1,Deposit,2025-01-01,x", 2)]
    [InlineData("Position,Symbol,Type,Volume,Open time,Open price\n1,A,buy,-1,2025-01-01,10", 2)]
    [InlineData("Position,Symbol,Type,Volume,Open time,Open price,Close time,Close price\n1,A,buy,1,2025-01-02,10,2025-01-01,12", 2)]
    public void RejectsInvalidRows(string text, int row)
    {
        var result = Csv(text);
        Assert.False(result.IsValid);
        Assert.Equal(row, Assert.Single(result.Issues).Row);
        Assert.Empty(result.CashOperations);
        Assert.Empty(result.OpenPositions);
        Assert.Empty(result.ClosedPositions);
    }

    [Fact]
    public void GroupedExportCountsOnlyLotsAndPreservesUtc()
    {
        var result = Csv("""
            Product;Metric;Amount;Currency
            IKZE;Open position value;20;PLN
            Product;Instrument/Position;Ticker;Category;Type;Volume;Current price;Open price;Open time (UTC)
            IKZE;Fund;TEST.PL;ETF;;2;;9;
            IKZE;123;TEST.PL;;BUY;2;10;9;2026-01-01 10:00:00.123
            """);
        Assert.Empty(result.Issues);
        var trade = Assert.Single(result.OpenPositions).Opening;
        Assert.Equal("TEST.PL", trade.Symbol);
        Assert.Equal("123", trade.PositionId);
        Assert.Equal(DateTimeKind.Utc, trade.Time.Kind);
        Assert.Equal(123, trade.Time.Millisecond);
    }

    [Fact]
    public void RetirementTransfersAreNotExternalDeposits()
    {
        var result = Csv("Type,Ticker,Time,Amount,ID\nIKZE deposit,,2026-01-01,-100,1\nIKZE deposit,,2026-01-01,100,2\nTotal,,,0,");
        Assert.Empty(result.Issues);
        Assert.Equal(2, result.CashOperations.Count);
        Assert.All(result.CashOperations, op => Assert.Equal(CashKind.InternalTransfer, op.Kind));
        Assert.Equal(0m, result.CashOperations.Sum(op => op.Value.Amount));
    }

    [Fact]
    public void EmptySectionWithHeadersIsValid()
    {
        var result = Csv("Position,Symbol,Type,Volume,Open time,Open price\n");
        Assert.True(result.IsValid);
        Assert.Empty(result.OpenPositions);
    }
}
