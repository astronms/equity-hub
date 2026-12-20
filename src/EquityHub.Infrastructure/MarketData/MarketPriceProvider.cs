using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using CsvHelper;
using CsvHelper.Configuration;
using EquityHub.Application;
using EquityHub.Domain;

namespace EquityHub.Infrastructure.MarketData;

public sealed class MarketPriceProvider(HttpClient client, string cacheDirectory, string? csvPath = null, string? apiKey = null) : IMarketPriceProvider
{
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
    private Dictionary<string, List<MarketQuote>>? local;
    private bool UseYahoo { get; init; }
    public static MarketPriceProvider Yahoo(HttpClient client, string cacheDirectory) =>
        new(client, cacheDirectory) { UseYahoo = true };

    private sealed record Series(DateOnly From, DateOnly Through, DateOnly FetchedOn, List<MarketQuote> Quotes);

    public async Task<IReadOnlyList<MarketQuote>> GetAsync(string symbol, DateOnly from, DateOnly to,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        ArgumentOutOfRangeException.ThrowIfLessThan(to, from);
        symbol = symbol.Trim().ToUpperInvariant();
        if (csvPath is not null)
        {
            if (local is null)
            {
                using var reader = new StreamReader(csvPath, new UTF8Encoding(false, true));
                local = await ParseAsync(reader, null, default, cancellationToken);
            }
            return local.TryGetValue(symbol, out var quotes) ? Between(quotes, from, to) : [];
        }

        if (symbol.Length <= 3 || symbol.AsSpan(..^3).ContainsAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789")) return [];
        var currency = symbol[^3..] switch
        {
            ".PL" => Currency.PLN,
            ".DE" => Currency.EUR,
            ".US" when UseYahoo => Currency.USD,
            _ => (Currency?)null
        };
        if (currency is null) return [];

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Warsaw));
        if (from > today) return [];
        var path = Path.Combine(cacheDirectory, $"{(UseYahoo ? "yahoo" : "stooq")}-{symbol}.json");
        var start = from;
        var end = to;
        if (File.Exists(path))
        {
            var cached = await LoadAsync(path, symbol, currency.Value, cancellationToken);
            // A close on the day of download may still be provisional or absent.
            if (from >= cached.From && to <= cached.Through && to < cached.FetchedOn)
                return Between(cached.Quotes, from, to);

            // Refresh the series together: corporate actions can revise historical closes.
            if (cached.From < start) start = cached.From;
            if (cached.Through > end) end = cached.Through;
        }

        if (end > today) end = today;
        var downloaded = await DownloadAsync(symbol, currency.Value, start, end, cancellationToken);
        if (downloaded.Count == 0) return [];
        await SaveAsync(path, new Series(start, end, today, downloaded), cancellationToken);
        return Between(downloaded, from, to);
    }

    public static async Task ValidateCsvAsync(string path)
    {
        using var reader = new StreamReader(path, new UTF8Encoding(false, true));
        var symbols = await ParseAsync(reader, null, default, CancellationToken.None);
        if (symbols.Count == 0) throw new InvalidDataException("Plik nie zawiera notowań.");
    }

    private static IReadOnlyList<MarketQuote> Between(List<MarketQuote> quotes, DateOnly from, DateOnly to)
    {
        if (quotes[0].Date >= from && quotes[^1].Date <= to) return quotes.AsReadOnly();
        return quotes.FindAll(q => q.Date >= from && q.Date <= to);
    }

    public async Task TestConnectionAsync()
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Warsaw));
        if ((await DownloadAsync("PKO.PL", Currency.PLN, today.AddDays(-14), today, CancellationToken.None)).Count == 0)
            throw new InvalidDataException("Brak notowań testowych PKO.PL.");
    }

    private async Task<List<MarketQuote>> DownloadAsync(string symbol, Currency currency, DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        if (UseYahoo) return await YahooFinance.DownloadAsync(client, symbol, currency, from, to, cancellationToken);
        var ticker = (currency == Currency.PLN ? symbol[..^3] : symbol).ToLowerInvariant();
        var url = FormattableString.Invariant($"https://stooq.com/q/d/l/?s={ticker}&d1={from:yyyyMMdd}&d2={to:yyyyMMdd}&i=d");
        var key = apiKey;
        if (!string.IsNullOrWhiteSpace(key)) url += "&apikey=" + Uri.EscapeDataString(key);
        try
        {
            using var response = await client.GetAsync(url, cancellationToken);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent) return [];
            response.EnsureSuccessStatusCode();
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken), new UTF8Encoding(false, true));
            var data = await ParseAsync(reader, symbol, currency, cancellationToken);
            if (!data.TryGetValue(symbol, out var quotes)) return [];
            quotes.RemoveAll(q => q.Date < from || q.Date > to);
            return quotes;
        }
        catch (HttpRequestException ex)
        {
            // The request URL can include the user's API key.
            throw new HttpRequestException($"Nie można pobrać notowań Stooq dla {symbol}.", null, ex.StatusCode);
        }
    }

    private static async Task<Dictionary<string, List<MarketQuote>>> ParseAsync(TextReader reader, string? ticker,
        Currency currency, CancellationToken cancellationToken)
    {
        using var csv = new CsvParser(reader, new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            TrimOptions = TrimOptions.Trim, ExceptionMessagesContainRawData = false
        });
        var data = new Dictionary<string, List<MarketQuote>>(StringComparer.Ordinal);
        try
        {
            if (!await csv.ReadAsync()) throw new InvalidDataException("Brak nagłówka CSV z notowaniami.");
            var header = csv.Record!;
            if (ticker is not null && header is ["No data"]) return data;
            if (ticker is not null && header[0].Contains("apikey", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Stooq wymaga ważnego klucza STOOQ_API_KEY lub użycia lokalnego CSV.");

            var close = Array.IndexOf(header, "Close");
            if (ticker is null ? header is not ["Date", "Symbol", "Close", "Currency"]
                : header[0] != "Date" || close < 0 || close != Array.LastIndexOf(header, "Close"))
                throw new InvalidDataException("Nieprawidłowy nagłówek CSV z notowaniami.");

            while (await csv.ReadAsync())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = csv.Record!;
                if (row.Length != header.Length ||
                    !DateOnly.TryParseExact(row[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                    !decimal.TryParse(row[close], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price) || price <= 0m)
                    throw InvalidRow(csv.RawRow);
                var symbol = ticker ?? row[1].ToUpperInvariant();
                if (ticker is null)
                {
                    currency = row[3] switch
                    {
                        "PLN" => Currency.PLN,
                        "USD" => Currency.USD,
                        "EUR" => Currency.EUR,
                        _ => throw InvalidRow(csv.RawRow)
                    };
                    if (string.IsNullOrWhiteSpace(symbol)) throw InvalidRow(csv.RawRow);
                }
                if (!data.TryGetValue(symbol, out var quotes)) data.Add(symbol, quotes = []);
                if (quotes.Count > 0 && quotes[0].Currency != currency) throw InvalidRow(csv.RawRow);
                quotes.Add(new MarketQuote(symbol, date, price, currency));
            }
        }
        catch (Exception ex) when (ex is CsvHelperException or DecoderFallbackException)
        {
            throw InvalidRow(csv.RawRow);
        }

        foreach (var quotes in data.Values)
        {
            quotes.Sort((a, b) => a.Date.CompareTo(b.Date));
            for (var i = 1; i < quotes.Count; i++)
                if (quotes[i].Date == quotes[i - 1].Date)
                    throw new InvalidDataException($"Powtórzone notowanie {quotes[i].Symbol} na dzień {quotes[i].Date:yyyy-MM-dd}.");
        }
        return data;
    }

    private static InvalidDataException InvalidRow(int row) => new($"Nieprawidłowe notowanie w wierszu {row} CSV.");

    private static async Task<Series> LoadAsync(string path, string symbol, Currency currency, CancellationToken cancellationToken)
    {
        try
        {
            await using var file = File.OpenRead(path);
            var series = await JsonSerializer.DeserializeAsync<Series>(file, JsonSerializerOptions.Web, cancellationToken);
            if (series is not { Quotes.Count: > 0 } || series.From == default || series.Through > series.FetchedOn)
                throw new InvalidDataException($"Nieprawidłowa pamięć podręczna notowań {symbol}.");
            var previous = default(DateOnly);
            foreach (var quote in series.Quotes)
            {
                if (quote is null || quote.Symbol != symbol || quote.Currency != currency || quote.Close <= 0m ||
                    quote.Date < series.From || quote.Date > series.Through || quote.Date <= previous)
                    throw new InvalidDataException($"Nieprawidłowa pamięć podręczna notowań {symbol}.");
                previous = quote.Date;
            }
            return series;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Nieprawidłowa pamięć podręczna notowań {symbol}.", ex);
        }
    }

    private async Task SaveAsync(string path, Series series, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(cacheDirectory);
        var temporary = Path.Combine(cacheDirectory, Path.GetRandomFileName());
        try
        {
            await using (var file = File.Create(temporary))
                await JsonSerializer.SerializeAsync(file, series, JsonSerializerOptions.Web, cancellationToken);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
