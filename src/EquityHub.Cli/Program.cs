using System.Globalization;
using EquityHub.Application;
using EquityHub.Domain;
using EquityHub.Infrastructure.Brokers.Xtb;
using EquityHub.Infrastructure.ExchangeRates;
using EquityHub.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

if (args is not ["history"] and not ["import", _, ..] and not ["analyze", ..] and not ["series", ..]) return Usage();
string? pricesPath = null;
bool stooq = false, yahoo = false, json = false;
long? accountId = null;
BrokerAccount? account = null;
DateTime? asOf = null;
string? portfolio = null;
var paths = new List<string>();
for (var i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--prices" when args[0] == "series" && !stooq && !yahoo && i + 1 < args.Length:
            pricesPath = args[++i];
            if (!File.Exists(pricesPath)) return Usage();
            break;
        case "--stooq" when args[0] == "series" && pricesPath is null && !yahoo: stooq = true; break;
        case "--yahoo" when args[0] == "series" && pricesPath is null && !stooq: yahoo = true; break;
        case "--json" when args[0] == "series": json = true; break;
        case "--account-id" when args[0] is "analyze" or "series" && i + 1 < args.Length:
            if (!long.TryParse(args[++i], out var id)) return Usage();
            accountId = id;
            break;
        case "--account" when args[0] == "import" && i + 3 < args.Length:
            var number = args[++i];
            if (!Enum.TryParse<Currency>(args[++i], out var currency) || !Enum.IsDefined(currency)) return Usage();
            var product = args[++i];
            if (product is not ("Standard" or "IKE" or "IKZE")) return Usage();
            account = new("XTB", number, currency, product);
            break;
        case "--portfolio" when i + 1 < args.Length: portfolio = args[++i]; break;
        case "--as-of" when args[0] == "import" && i + 1 < args.Length:
            if (!DateTime.TryParseExact(args[++i], "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return Usage();
            asOf = time;
            break;
        default:
            if (args[0] != "import" || !File.Exists(args[i])) return Usage();
            paths.Add(args[i]);
            break;
    }
}
if (args[0] == "import" && paths.Count == 0) return Usage();
var connection = new SqliteConnectionStringBuilder { DataSource = Environment.GetEnvironmentVariable("EQUITY_HUB_DB") ?? "equity-hub.db" };
using var db = new HubContext(new DbContextOptionsBuilder<HubContext>().UseSqlite(connection.ToString()).Options);
db.Database.Migrate();
if (args[0] is "analyze" or "series")
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    var rates = new NbpRateProvider(client, connection.DataSource + ".rates");
    try
    {
        if (args[0] == "series")
        {
            var prices = yahoo ? EquityHub.Infrastructure.MarketData.MarketPriceProvider.Yahoo(client, connection.DataSource + ".prices")
                : stooq || pricesPath is not null
                ? new EquityHub.Infrastructure.MarketData.MarketPriceProvider(client, connection.DataSource + ".prices", pricesPath,
                    stooq ? EquityHub.Infrastructure.MarketData.StooqKey.Read() : null)
                : null;
            var history = await new PortfolioHistoryService(db, rates, prices).BuildAsync(portfolio, accountId);
            SeriesOutput.Print(history, json);
            return 0;
        }
        var report = await new PortfolioAnalytics(db, rates).AnalyzeAsync(portfolio, accountId);
        static string Percent(decimal? fraction) => fraction?.ToString("P2") ?? "brak danych";
        var balance = report.Balance;
        var profit = report.Profit;
        Console.WriteLine($"Wycena na {report.AsOf:yyyy-MM-dd} (PLN) — od początku zaimportowanej historii");
        Console.WriteLine($"Wpłaty: {balance.ContributionsPln:N2}; wypłaty: {balance.WithdrawalsPln:N2}; wkład netto: {balance.NetContributionsPln:N2}");
        Console.WriteLine($"Gotówka: {balance.CashPln:N2}; pozycje: {profit.Value - balance.CashPln:N2}; wartość: {profit.Value:N2}");
        Console.WriteLine($"Wynik: {profit.Total:N2} ({Percent(profit.ReturnFraction)} wkładu); XIRR rocznie: {Percent(report.Xirr)}");
        Console.WriteLine($"{(report.UsesFifo ? "FIFO" : "Broker")} — zrealizowany: {profit.Realized:N2}; niezrealizowany: {profit.Unrealized:N2}; pozostałe: {profit.Other:N2}");
        foreach (var period in report.Dividends.Annual.Concat(report.Dividends.Monthly))
        {
            var label = period.Month is null ? $"{period.Year}" : $"{period.Year}-{period.Month:00}";
            Console.WriteLine($"Dywidendy {label}: brutto {period.Gross:N2}; podatek {period.Tax:N2}; netto {period.Net:N2}");
        }
        foreach (var warning in report.Warnings) Console.Error.WriteLine(warning);
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or HttpRequestException or TaskCanceledException)
    {
        Console.Error.WriteLine($"Analiza niedostępna: {ex.Message}");
        return 1;
    }
}
if (args[0] == "history")
{
    foreach (var batch in db.Batches.AsNoTracking().OrderByDescending(x => x.Id))
        Console.WriteLine($"{batch.ImportedAt:u} {batch.FileName}: {batch.Status}, nowe: {batch.Added}, duplikaty: {batch.Duplicates} {batch.Issues}");
    return 0;
}

IEnumerable<ImportFile> Files()
{
    foreach (var path in paths)
    {
        using var stream = File.OpenRead(path);
        yield return new ImportFile(Path.GetFileName(path), stream, account, asOf, portfolio);
    }
}
var results = new ImportService(db, new XtbReportParser()).Import(Files());
foreach (var result in results)
{
    Console.WriteLine($"{result.FileName}: {result.Status}, nowe: {result.Added}, duplikaty: {result.Duplicates}");
    foreach (var issue in result.Issues) Console.Error.WriteLine($"{issue.Source}:{issue.Row}: {issue.Message}");
}
return results.Any(r => r.Status == "Rejected") ? 1 : 0;

static int Usage()
{
    Console.Error.WriteLine("series [--portfolio NAZWA] [--account-id ID] [--prices PLIK.csv | --yahoo | --stooq] [--json]");
    Console.Error.WriteLine("analyze [--portfolio NAZWA] [--account-id ID]");
    Console.Error.WriteLine("history | import [--account NUMER PLN|EUR|USD Standard|IKE|IKZE] [--as-of yyyy-MM-ddTHH:mm:ss] [--portfolio NAZWA] PLIK...");
    return 2;
}
