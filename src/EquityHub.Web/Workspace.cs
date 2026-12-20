using EquityHub.Application;
using EquityHub.Infrastructure.MarketData;
using EquityHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.JSInterop;

namespace EquityHub.Web;

public sealed class Workspace(IDbContextFactory<HubContext> factory, WebSettings settings,
    IExchangeRateProvider rates, HttpClient http, IJSRuntime js, string cache)
{
    public string? Portfolio { get; private set; }
    public string[] Portfolios { get; private set; } = [];
    public bool HasAccounts { get; private set; }
    public PortfolioAnalysis? Analysis { get; private set; }
    public PortfolioHistory? History { get; private set; }
    public IReadOnlyList<ImportResult> LastImport { get; set; } = [];
    public string? Error { get; private set; }
    public bool Dark { get; private set; }
    public bool Busy { get; private set; }
    public int Revision { get; private set; }
    public event Action? Changed;

    public async Task InitializeAsync()
    {
        try { Dark = await js.InvokeAsync<string?>("localStorage.getItem", "equity.theme") == "dark"; }
        catch (JSDisconnectedException) { return; }
        catch (JSException) { Dark = false; }
        Portfolio = settings.DefaultPortfolio;
        await RefreshAsync();
    }

    public async Task ToggleThemeAsync()
    {
        Dark = !Dark;
        try { await js.InvokeVoidAsync("localStorage.setItem", "equity.theme", Dark ? "dark" : "light"); }
        catch (JSDisconnectedException) { return; }
        catch (JSException) { Error = "Przeglądarka zablokowała zapis motywu."; }
        Changed?.Invoke();
    }

    private IMarketPriceProvider? PriceSource() => settings.Source switch
    {
        "yahoo" => MarketPriceProvider.Yahoo(http, cache),
        "csv" => new MarketPriceProvider(http, cache, settings.CsvPath),
        "stooq" => new MarketPriceProvider(http, cache, apiKey: StooqKey.Read()),
        _ => null
    };

    public Task<SimulationResult> SimulateAsync(DateOnly? from, DateOnly to, decimal capitalPln, decimal monthlyPln,
        bool waitForQuotes, CancellationToken token)
    {
        if (History?.Allocation is not { ByInstrument.Count: > 0 } allocation)
            throw new InvalidDataException("Brak bieżącej alokacji wybranego portfela.");
        var prices = PriceSource() ?? throw new InvalidDataException("W ustawieniach wybierz Yahoo Finance, CSV lub Stooq.");
        return new HistoricalSimulation(prices, rates).RunAsync(allocation.ByInstrument, from, to, capitalPln,
            monthlyPln, waitForQuotes, token);
    }

    public Task<ComparisonResult> CompareAsync(SimulationResult reference, IEnumerable<ModelStrategy> strategies,
        CancellationToken token)
    {
        var prices = PriceSource() ?? throw new InvalidDataException("Wybierz źródło notowań w ustawieniach.");
        return new StrategyComparison(prices, rates).CompareAsync(reference, strategies, token);
    }

    public Task SelectAsync(string? name)
    {
        Portfolio = string.IsNullOrEmpty(name) ? null : name;
        return RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        Busy = true;
        Changed?.Invoke();
        try
        {
            await using var db = await factory.CreateDbContextAsync();
            Portfolios = await db.Portfolios.OrderBy(x => x.Name).Select(x => x.Name).ToArrayAsync();
            if (Portfolio != null && !Portfolios.Contains(Portfolio)) Portfolio = null;
            HasAccounts = await db.Accounts.AnyAsync(x => Portfolio == null || x.Portfolio.Name == Portfolio);
            Analysis = null;
            Error = null;
            History = null;
            if (!HasAccounts) return;
            try { Analysis = await new PortfolioAnalytics(db, rates).AnalyzeAsync(Portfolio); }
            catch (InvalidDataException ex) { Error = ex.Message; }
            History = await new PortfolioHistoryService(db, rates, PriceSource()).BuildAsync(Portfolio);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or TaskCanceledException)
        {
            Error = ex.Message;
        }
        finally
        {
            Busy = false;
            Revision++;
            Changed?.Invoke();
        }
    }
}
