using System.Net;
using System.Text.Json;
using EquityHub.Application;
using EquityHub.Domain;

namespace EquityHub.Infrastructure.MarketData;

internal static class YahooFinance
{
    private static long Midnight(DateOnly day) => new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)).ToUnixTimeSeconds();

    public static async Task<List<MarketQuote>> DownloadAsync(HttpClient client, string symbol, Currency currency,
        DateOnly from, DateOnly to, CancellationToken token)
    {
        var ticker = currency switch
        {
            Currency.PLN => symbol[..^3] + ".WA",
            Currency.USD => symbol[..^3],
            _ => symbol
        };
        var url = FormattableString.Invariant($"https://query1.finance.yahoo.com/v8/finance/chart/{ticker}?period1={Midnight(from)}&period2={Midnight(to.AddDays(1))}&interval=1d");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; EquityHub/1.0)");
        using var response = await client.SendAsync(request, token);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent) return [];
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new InvalidDataException("Yahoo Finance ogranicza liczbę zapytań. Spróbuj ponownie później.");
        response.EnsureSuccessStatusCode();
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            var chart = json.RootElement.GetProperty("chart");
            if (chart.GetProperty("error").ValueKind != JsonValueKind.Null)
                throw new InvalidDataException($"Yahoo Finance nie zwróciło historii {ticker}.");
            var series = chart.GetProperty("result")[0];
            var meta = series.GetProperty("meta");
            if (!ticker.Equals(meta.GetProperty("symbol").GetString(), StringComparison.OrdinalIgnoreCase) ||
                meta.GetProperty("currency").GetString() != currency.ToString())
                throw new InvalidDataException($"Niezgodny symbol lub waluta notowań Yahoo Finance dla {symbol}.");
            if (!series.TryGetProperty("timestamp", out var times) || times.GetArrayLength() == 0) return [];
            var zone = TimeZoneInfo.FindSystemTimeZoneById(meta.GetProperty("exchangeTimezoneName").GetString()!);
            var closes = series.GetProperty("indicators").GetProperty("quote")[0].GetProperty("close");
            if (times.GetArrayLength() != closes.GetArrayLength()) throw new JsonException();
            var quotes = new List<MarketQuote>(times.GetArrayLength());
            var stamps = times.EnumerateArray();
            foreach (var close in closes.EnumerateArray())
            {
                stamps.MoveNext();
                if (close.ValueKind == JsonValueKind.Null) continue;
                var instant = DateTimeOffset.FromUnixTimeSeconds(stamps.Current.GetInt64());
                var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);
                if (date < from || date > to) continue;
                var price = close.GetDecimal();
                if (price <= 0 || quotes.Count > 0 && date <= quotes[^1].Date) throw new JsonException();
                quotes.Add(new(symbol, date, price, currency));
            }
            return quotes;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException
            or ArgumentException or IndexOutOfRangeException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new InvalidDataException($"Nieprawidłowe notowania Yahoo Finance dla {symbol}.", ex);
        }
    }
}
