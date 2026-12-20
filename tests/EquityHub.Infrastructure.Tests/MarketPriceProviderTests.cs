using System.Net;
using EquityHub.Application;
using EquityHub.Domain;
using EquityHub.Infrastructure.MarketData;
using Xunit;

namespace EquityHub.Infrastructure.Tests;

public sealed class MarketPriceProviderTests : IDisposable
{
    private static readonly DateOnly Friday = new(2024, 1, 5);
    private static readonly DateOnly Monday = new(2024, 1, 8);
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();

    public void Dispose() => directory.Delete(recursive: true);

    [Theory]
    [InlineData("XYZ.PL", "xyz", Currency.PLN)]
    [InlineData("ETF1.DE", "etf1.de", Currency.EUR)]
    public async Task MapsExchangeAndReusesSparseDailyClosesAcrossRuns(string symbol, string ticker, Currency currency)
    {
        using var client = new HttpClient(new Handler(request =>
        {
            var uri = request.RequestUri!;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://stooq.com/q/d/l/", uri.GetLeftPart(UriPartial.Path));
            var query = uri.Query[1..].Split('&').Where(p => !p.StartsWith("apikey=", StringComparison.Ordinal)).ToArray();
            Assert.Contains($"s={ticker}", query);
            Assert.Contains("i=d", query);
            Assert.Contains("d1=20240105", query);
            Assert.Contains("d2=20240108", query);
            return Csv("""
                Date,Open,High,Low,Close,Volume
                2024-01-08,40,44,39,42.123456789012345678,200
                2024-01-05,39,41,38,40.5,100
                """);
        }));
        var provider = new MarketPriceProvider(client, directory.FullName);
        var friday = new MarketQuote(symbol, Friday, 40.5m, currency);
        var monday = new MarketQuote(symbol, Monday, 42.123456789012345678m, currency);
        Assert.Equal([friday, monday], await provider.GetAsync(symbol, Friday, Monday));

        using var offline = OfflineClient();
        var reopened = new MarketPriceProvider(offline, directory.FullName);
        Assert.Equal(monday, Assert.Single(await reopened.GetAsync(symbol, Monday, Monday)));
        Assert.Empty(await reopened.GetAsync(symbol, Friday.AddDays(1), Monday.AddDays(-1)));
    }

    [Fact]
    public async Task DoesNotReusePricesAcrossSymbolsOrAssumeUnsupportedExchanges()
    {
        using var client = new HttpClient(new Handler(request => request.RequestUri!.Query.Contains("s=xyz&")
            ? Csv("Date,Open,High,Low,Close,Volume\n2024-01-05,1,1,1,1,100")
            : new HttpResponseMessage(HttpStatusCode.NotFound)));
        var provider = new MarketPriceProvider(client, directory.FullName);
        Assert.Equal(Currency.PLN, Assert.Single(await provider.GetAsync("XYZ.PL", Friday, Friday)).Currency);
        Assert.Empty(await provider.GetAsync("XYZ.DE", Friday, Friday));
        using var offline = OfflineClient();
        var reopened = new MarketPriceProvider(offline, directory.FullName);
        Assert.Empty(await reopened.GetAsync("XYZ.US", Friday, Friday));
        Assert.Empty(await reopened.GetAsync("../XYZ.PL", Friday, Friday));
    }

    [Theory]
    [InlineData("No data")]
    [InlineData("Date,Open,High,Low,Close,Volume")]
    [InlineData("Date,Open,High,Low,Close,Volume\n2024-01-08,40,44,39,42,200")]
    public async Task DoesNotSubstituteFutureOrMissingQuotes(string body)
    {
        using var client = new HttpClient(new Handler(_ => Csv(body)));
        var provider = new MarketPriceProvider(client, directory.FullName);
        Assert.Empty(await provider.GetAsync("XYZ.PL", Friday, Friday));
    }

    [Theory]
    [InlineData("Get your apikey:\n1. Open a browser")]
    [InlineData("<html>Service unavailable</html>")]
    [InlineData("Date,Open,High,Low,Volume\n2024-01-05,1,1,1,100")]
    [InlineData("Date,Open,High,Low,Close,Volume\n2024-01-05,1,1,1,0,100")]
    [InlineData("Date,Open,High,Low,Close,Volume\n2024-01-05,1,1,1,1,100\n2024-01-05,2,2,2,2,100")]
    public async Task RejectsMalformedStooqDataWithoutCachingIt(string body)
    {
        using var client = new HttpClient(new Handler(_ => Csv(body)));
        var provider = new MarketPriceProvider(client, directory.FullName);
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.GetAsync("XYZ.PL", Friday, Friday));
        using var retry = new HttpClient(new Handler(_ => Csv("Date,Open,High,Low,Close,Volume\n2024-01-05,1,1,1,1,100")));
        var reopened = new MarketPriceProvider(retry, directory.FullName);
        Assert.Equal(1m, Assert.Single(await reopened.GetAsync("XYZ.PL", Friday, Friday)).Close);
    }

    [Fact]
    public async Task KeepsRequestSecretsOutOfNetworkErrors()
    {
        using var client = new HttpClient(new Handler(_ => throw new HttpRequestException("url?apikey=sensitive")));
        var provider = new MarketPriceProvider(client, directory.FullName);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetAsync("XYZ.PL", Friday, Friday));
        Assert.DoesNotContain("sensitive", error.ToString());
    }

    [Fact]
    public async Task UsesOnlySuppliedCsvEvenWhenStooqCacheContainsPrices()
    {
        using var client = new HttpClient(new Handler(_ => Csv("Date,Open,High,Low,Close,Volume\n2024-01-05,1,1,1,1,100")));
        var online = new MarketPriceProvider(client, directory.FullName);
        await online.GetAsync("XYZ.PL", Friday, Friday);
        var path = Path.Combine(directory.FullName, "prices.csv");
        await File.WriteAllTextAsync(path, """
            Date,Symbol,Close,Currency
            2024-01-08,ABC.US,50.123456789012345678,USD
            2024-01-04,ABC.US,45,USD
            2024-01-05,"ABC.US",46,USD
            2024-01-05,XYZ.DE,17.49,EUR
            2024-01-08,XYZ.PL,81.4,PLN
            """);
        using var offline = OfflineClient();
        var provider = new MarketPriceProvider(offline, directory.FullName, path);
        Assert.Empty(await provider.GetAsync("XYZ.PL", Friday, Friday));
        Assert.Empty(await provider.GetAsync("MISSING.DE", Friday, Monday));
        Assert.Equal(new MarketQuote("XYZ.DE", Friday, 17.49m, Currency.EUR),
            Assert.Single(await provider.GetAsync("XYZ.DE", Friday, Monday)));
        Assert.Equal(new MarketQuote("XYZ.PL", Monday, 81.4m, Currency.PLN),
            Assert.Single(await provider.GetAsync("XYZ.PL", Friday, Monday)));
        Assert.Equal([
            new MarketQuote("ABC.US", Friday, 46m, Currency.USD),
            new MarketQuote("ABC.US", Monday, 50.123456789012345678m, Currency.USD)
        ], await provider.GetAsync("ABC.US", Friday, Monday));
    }

    [Theory]
    [InlineData("2024-01-05,XYZ.PL,12")]
    [InlineData("2024-01-05,,12,PLN")]
    [InlineData("05/01/2024,XYZ.PL,12,PLN")]
    [InlineData("2024-01-05,XYZ.PL,\"12,53\",PLN")]
    [InlineData("2024-01-05,XYZ.PL,-12,PLN")]
    [InlineData("2024-01-05,XYZ.PL,12,JPY")]
    [InlineData("2024-01-05,XYZ.PL,12,0")]
    [InlineData("2024-01-05,XYZ.PL,12,PLN\n2024-01-05,xyz.pl,15,PLN")]
    [InlineData("2024-01-05,XYZ.PL,12,PLN\n2024-01-08,XYZ.PL,15,EUR")]
    public async Task RejectsAmbiguousOrInvalidCsv(string rows)
    {
        var path = Path.Combine(directory.FullName, "prices.csv");
        await File.WriteAllTextAsync(path, "Date,Symbol,Close,Currency\n" + rows);
        using var client = OfflineClient();
        var provider = new MarketPriceProvider(client, directory.FullName, path);
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.GetAsync("XYZ.PL", Friday, Monday));
    }

    [Theory]
    [InlineData("ETFBCASH.PL", "ETFBCASH.WA", Currency.PLN)]
    [InlineData("SPYY.DE", "SPYY.DE", Currency.EUR)]
    [InlineData("AAPL.US", "AAPL", Currency.USD)]
    public async Task YahooMapsXtbAndCachesOnlyActualCloses(string symbol, string ticker, Currency currency)
    {
        using var client = new HttpClient(new Handler(request =>
        {
            Assert.Equal($"https://query1.finance.yahoo.com/v8/finance/chart/{ticker}?period1=1704412800&period2=1704758400&interval=1d", request.RequestUri!.AbsoluteUri);
            return Csv(YahooBody(ticker, currency.ToString(), "12.123456789012345678,null,17"));
        }));
        var quotes = await MarketPriceProvider.Yahoo(client, directory.FullName).GetAsync(symbol, Friday, Monday);
        Assert.Equal([new MarketQuote(symbol, Friday, 12.123456789012345678m, currency), new MarketQuote(symbol, Monday, 17, currency)], quotes);
        using var offline = OfflineClient();
        Assert.Equal(quotes, await MarketPriceProvider.Yahoo(offline, directory.FullName).GetAsync(symbol, Friday, Monday));
        if (currency != Currency.USD)
            await Assert.ThrowsAsync<HttpRequestException>(() => new MarketPriceProvider(offline, directory.FullName).GetAsync(symbol, Friday, Monday));
    }

    [Theory]
    [InlineData("ABC.WA", "EUR", "1,2,3")]
    [InlineData("OTHER.WA", "PLN", "1,2,3")]
    [InlineData("ABC.WA", "PLN", "1,2")]
    [InlineData("ABC.WA", "PLN", "1,0,3")]
    public async Task RejectsInconsistentYahooHistory(string ticker, string currency, string closes)
    {
        using var client = new HttpClient(new Handler(_ => Csv(YahooBody(ticker, currency, closes))));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            MarketPriceProvider.Yahoo(client, directory.FullName).GetAsync("ABC.PL", Friday, Monday));
    }

    private static string YahooBody(string ticker, string currency, string closes) => $$$"""
        {"chart":{"error":null,"result":[{"meta":{"symbol":"{{{ticker}}}","currency":"{{{currency}}}","exchangeTimezoneName":"Europe/Warsaw"},
        "timestamp":[1704441600,1704528000,1704700800],"indicators":{"quote":[{"close":[{{{closes}}}]}]}}]}}
        """;

    private static HttpClient OfflineClient() => new(new Handler(_ => throw new HttpRequestException()));

    private static HttpResponseMessage Csv(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, System.Text.Encoding.UTF8, "text/csv")
    };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
