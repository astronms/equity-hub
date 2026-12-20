using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using EquityHub.Application;
using EquityHub.Domain;

namespace EquityHub.Infrastructure.ExchangeRates;

public sealed class NbpRateProvider(HttpClient client, string cacheDirectory) : IExchangeRateProvider
{
    private static readonly DateOnly ArchiveStart = new(2002, 1, 2);
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
    private readonly ConcurrentDictionary<(Currency, DateOnly), RateSeries> months = new();

    private readonly record struct Rate(DateOnly EffectiveDate, decimal Mid);
    private sealed record RateSeries(string Table, string Code, Rate[] Rates, DateOnly Through = default);

    public async Task<decimal> GetPlnRateAsync(Currency currency, DateOnly date, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (currency == Currency.PLN) return 1m;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Warsaw));
        if (date < ArchiveStart || date > today) throw MissingRate(currency, date);

        var month = new DateOnly(date.Year, date.Month, 1);
        if (months.TryGetValue((currency, month), out var cached) && cached.Through >= date)
            return FindRate(cached, currency, date);

        var path = Path.Combine(cacheDirectory, FormattableString.Invariant($"{currency}-{month:yyyy-MM}.json"));
        if (cached is null && File.Exists(path))
        {
            cached = Parse(await File.ReadAllBytesAsync(path, cancellationToken), currency, date);
            if (cached.Through >= date)
            {
                var rate = FindRate(cached, currency, date);
                months[(currency, month)] = cached;
                return rate;
            }
        }

        // Include the previous week so holidays at the start of a month need no extra request.
        var start = month.AddDays(-7);
        if (start < ArchiveStart) start = ArchiveStart;
        var end = month.AddMonths(1).AddDays(-1);
        if (end > today) end = today;
        var url = FormattableString.Invariant($"https://api.nbp.pl/api/exchangerates/rates/a/{currency}/{start:yyyy-MM-dd}/{end:yyyy-MM-dd}/?format=json");
        using var response = await client.GetAsync(url, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) throw MissingRate(currency, date);
        response.EnsureSuccessStatusCode();
        var series = Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken), currency, date);
        var result = FindRate(series, currency, date);

        // A weekday's table may still be pending. Do not lock in yesterday's rate for today.
        if (end == today && today.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)
            && !series.Rates.Any(rate => rate.EffectiveDate == today))
            end = today.AddDays(-1);
        series = series with { Through = end };
        await SaveAsync(path, series, cancellationToken);
        months[(currency, month)] = series;
        return result;
    }

    private static RateSeries Parse(byte[] data, Currency currency, DateOnly date)
    {
        try
        {
            var series = JsonSerializer.Deserialize<RateSeries>(data, JsonSerializerOptions.Web);
            if (series is not { Table: "A", Rates.Length: > 0 } || series.Code != currency.ToString())
                throw MissingRate(currency, date);
            return series;
        }
        catch (JsonException ex)
        {
            throw MissingRate(currency, date, ex);
        }
    }

    private static decimal FindRate(RateSeries series, Currency currency, DateOnly date)
    {
        Rate latest = default;
        foreach (var rate in series.Rates)
        {
            if (rate.EffectiveDate < ArchiveStart || rate.Mid <= 0m) throw MissingRate(currency, date);
            if (rate.EffectiveDate <= date && rate.EffectiveDate > latest.EffectiveDate) latest = rate;
        }
        return latest == default ? throw MissingRate(currency, date) : latest.Mid;
    }

    private async Task SaveAsync(string path, RateSeries series, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(cacheDirectory);
        var temporary = Path.Combine(cacheDirectory, Path.GetRandomFileName());
        try
        {
            await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(series, JsonSerializerOptions.Web), cancellationToken);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static InvalidDataException MissingRate(Currency currency, DateOnly date, Exception? inner = null) =>
        new($"Brak prawidłowego kursu NBP {currency}/PLN na dzień {date:yyyy-MM-dd}.", inner);
}
