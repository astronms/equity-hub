using System.Text.Json;
using EquityHub.Infrastructure.MarketData;

namespace EquityHub.Web;

public sealed class WebSettings
{
    private sealed record Preferences(string Source, string? DefaultPortfolio);

    private readonly Lock gate = new();
    private readonly string directory;
    private readonly string settingsPath;
    private volatile Preferences current = new("yahoo", null);

    public string Source => current.Source;
    public string CsvPath { get; }
    public string? DefaultPortfolio => current.DefaultPortfolio;
    internal bool NeedsRepair { get; private set; }

    public WebSettings(string dataDirectory)
    {
        directory = Directory.CreateDirectory(dataDirectory).FullName;
        settingsPath = Path.Combine(directory, "settings.json");
        CsvPath = Path.Combine(directory, "prices.csv");
        if (!File.Exists(settingsPath)) return;

        try
        {
            using var file = File.OpenRead(settingsPath);
            var saved = JsonSerializer.Deserialize<Preferences>(file, JsonSerializerOptions.Web);
            if (saved is { Source: "yahoo" or "xtb" or "stooq" or "csv" } && (saved.Source != "csv" || File.Exists(CsvPath)))
                current = saved;
            else
                NeedsRepair = true;
        }
        catch (JsonException)
        {
            NeedsRepair = true;
        }
    }

    internal void RemapPortfolio(string previous, string? replacement)
    {
        lock (gate)
        {
            if (current.DefaultPortfolio == previous)
                Persist(current with { DefaultPortfolio = replacement });
        }
    }

    internal async Task SaveAsync(string source, string? defaultPortfolio, Stream? upload)
    {
        if (source is not ("yahoo" or "xtb" or "stooq" or "csv"))
            throw new InvalidDataException("Wybierz źródło notowań.");

        string? pending = null;
        try
        {
            if (source == "csv" && upload is not null)
            {
                pending = Path.Combine(directory, Path.GetRandomFileName());
                await using (var file = File.Create(pending))
                    await upload.CopyToAsync(file);
                await MarketPriceProvider.ValidateCsvAsync(pending);
            }

            lock (gate)
            {
                if (pending is not null)
                    File.Move(pending, CsvPath, overwrite: true);
                else if (source == "csv" && !File.Exists(CsvPath))
                    throw new InvalidDataException("Wybierz plik CSV z notowaniami.");

                Persist(new(source, defaultPortfolio));
            }
        }
        finally
        {
            if (pending is not null) File.Delete(pending);
        }
    }

    private void Persist(Preferences next)
    {
        if (current == next && !NeedsRepair) return;
        var temporary = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            using (var file = File.Create(temporary))
                JsonSerializer.Serialize(file, next, JsonSerializerOptions.Web);
            File.Move(temporary, settingsPath, overwrite: true);
            current = next;
            NeedsRepair = false;
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
