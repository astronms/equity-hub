using System.Net;
using EquityHub.Domain;
using EquityHub.Infrastructure.ExchangeRates;
using Xunit;

namespace EquityHub.Infrastructure.Tests;

public sealed class NbpRateProviderTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();

    public void Dispose() => directory.Delete(recursive: true);

    [Fact]
    public async Task PlnNeedsNoNetworkOrRateHistory()
    {
        using var client = new HttpClient(new Handler(_ => throw new HttpRequestException()));
        var provider = new NbpRateProvider(client, directory.FullName);
        Assert.Equal(1m, await provider.GetPlnRateAsync(Currency.PLN, new DateOnly(2000, 1, 1)));
    }

    [Fact]
    public async Task ReusesHistoricalRatesOfflineWithoutLookingAheadOnHolidaysOrWeekends()
    {
        using var client = new HttpClient(new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.StartsWith("https://api.nbp.pl/api/exchangerates/rates/a/USD/", request.RequestUri!.AbsoluteUri);
            return Json("""
                {"table":"A","code":"USD","rates":[
                  {"effectiveDate":"2024-01-02","mid":3.9123},
                  {"effectiveDate":"2024-01-08","mid":3.9888},
                  {"effectiveDate":"2024-01-05","mid":3.956789012345678901},
                  {"effectiveDate":"2023-12-29","mid":3.9350}
                ]}
                """);
        }));
        var provider = new NbpRateProvider(client, directory.FullName);
        Assert.Equal(3.9350m, await provider.GetPlnRateAsync(Currency.USD, new DateOnly(2024, 1, 1)));

        using var offline = new HttpClient(new Handler(_ => throw new HttpRequestException()));
        var reopened = new NbpRateProvider(offline, directory.FullName);
        Assert.Equal(3.956789012345678901m, await reopened.GetPlnRateAsync(Currency.USD, new DateOnly(2024, 1, 7)));
        Assert.Equal(3.9123m, await reopened.GetPlnRateAsync(Currency.USD, new DateOnly(2024, 1, 2)));
        Assert.Equal(3.9888m, await reopened.GetPlnRateAsync(Currency.USD, new DateOnly(2024, 1, 8)));
    }

    [Fact]
    public async Task MissingDataCannotBorrowRatesFromAnotherCurrencyOrMonth()
    {
        using var client = new HttpClient(new Handler(request =>
            request.RequestUri!.AbsolutePath.Contains("/EUR/") && request.RequestUri.AbsolutePath.Contains("2024-01-31")
                ? Json("""{"table":"A","code":"EUR","rates":[{"effectiveDate":"2024-01-31","mid":4.34}]}""")
                : new HttpResponseMessage(HttpStatusCode.NotFound)));
        var provider = new NbpRateProvider(client, directory.FullName);
        var date = new DateOnly(2024, 1, 31);
        Assert.Equal(4.34m, await provider.GetPlnRateAsync(Currency.EUR, date));
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.GetPlnRateAsync(Currency.USD, date));
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.GetPlnRateAsync(Currency.EUR, date.AddMonths(1)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not JSON")]
    [InlineData("""{"table":"A","code":"USD","rates":[]}""")]
    [InlineData("""{"table":"A","code":"EUR","rates":[{"effectiveDate":"2024-01-05","mid":4.35}]}""")]
    [InlineData("""{"table":"A","code":"USD","rates":[{"effectiveDate":"2024-01-05","mid":0}]}""")]
    [InlineData("""{"table":"A","code":"USD","rates":[{"effectiveDate":"2024-01-08","mid":4.1}]}""")]
    public async Task RejectsMissingInvalidOrFutureOnlyQuotes(string body)
    {
        using var client = new HttpClient(new Handler(_ => Json(body)));
        var provider = new NbpRateProvider(client, directory.FullName);
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.GetPlnRateAsync(Currency.USD, new DateOnly(2024, 1, 7)));
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
    };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
