using EquityHub.Domain;

namespace EquityHub.Application;

public sealed record ModelStrategy(string Name, string Description, IReadOnlyList<AllocationSlice> Weights)
{
    public static IReadOnlyList<ModelStrategy> Presets { get; } = [
        new("Akcje globalne", "MSCI ACWI", [new("SPYY.DE", 100, 1)]),
        new("S&P 500", "Duże spółki USA", [new("SXR8.DE", 100, 1)]),
        new("Akcje polskie", "Duże spółki z GPW · BETA ETF WIG20TR", [new("ETFBW20TR.PL", 100, 1)]),
        new("Globalny 60/40", "Akcje i obligacje globalne (zabezpieczenie obligacji do EUR)",
            [new("SPYY.DE", 60, 0.6m), new("EUNA.DE", 40, 0.4m)]),
        new("Globalny 80/20", "Akcje i obligacje globalne (zabezpieczenie obligacji do EUR)",
            [new("SPYY.DE", 80, 0.8m), new("EUNA.DE", 20, 0.2m)]),
        new("Świat i Polska 50/50", "Akcje globalne i polskie obligacje skarbowe TBSP (nie EDO)",
            [new("SPYY.DE", 50, 0.5m), new("ETFBTBSP.PL", 50, 0.5m)]),
        new("Ze złotem 50/30/20", "Akcje globalne, obligacje globalne zabezpieczone do EUR i złoto",
            [new("SPYY.DE", 50, 0.5m), new("EUNA.DE", 30, 0.3m), new("4GLD.DE", 20, 0.2m)])
    ];
}

public sealed record StrategyOutcome(string Name, SimulationResult Result, decimal DifferencePln,
    decimal? AnnualGrowth, decimal MaxDrawdown)
{
    internal static StrategyOutcome Measure(string name, SimulationResult result, decimal referenceEnd)
    {
        // A deposit is not a recovery from a drawdown. Use the linked, flow-neutral growth index.
        decimal peak = 1, drawdown = 0;
        foreach (var point in result.Series)
        {
            if (point.CumulativeTwr is not decimal twr) continue;
            var level = 1 + twr;
            peak = Math.Max(peak, level);
            drawdown = Math.Min(drawdown, level / peak - 1);
        }
        // The annualized return of one unit of the index is its CAGR (ACT/365).
        var annual = result.To.DayNumber - result.From.DayNumber < 365 ? null : XirrCalculator.Calculate(
            [new(result.From, -1), new(result.To, 1 + result.Series[^1].CumulativeTwr!.Value)]);
        return new(name, result, result.EndPln - referenceEnd, annual, drawdown);
    }
}

public sealed record ComparisonResult(IReadOnlyList<StrategyOutcome> Outcomes, IReadOnlyList<string> Warnings);

public sealed class StrategyComparison(IMarketPriceProvider prices, IExchangeRateProvider rates)
{
    // Every replay in one comparison requests the same date range. Share even failed requests.
    private sealed class ComparisonPrices(IMarketPriceProvider source) : IMarketPriceProvider
    {
        private readonly Dictionary<string, Task<IReadOnlyList<MarketQuote>>> values = [];

        public Task<IReadOnlyList<MarketQuote>> GetAsync(string symbol, DateOnly from, DateOnly to,
            CancellationToken cancellationToken = default)
        {
            if (!values.TryGetValue(symbol, out var quotes))
                values.Add(symbol, quotes = source.GetAsync(symbol, from, to, cancellationToken));
            return quotes;
        }
    }

    public async Task<ComparisonResult> CompareAsync(SimulationResult reference, IEnumerable<ModelStrategy> strategies,
        CancellationToken token = default)
    {
        var engine = new HistoricalSimulation(new ComparisonPrices(prices), rates);
        var outcomes = new List<StrategyOutcome> { StrategyOutcome.Measure("Twój portfel", reference, reference.EndPln) };
        var warnings = new List<string>();
        foreach (var strategy in strategies)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var result = await engine.ReplayAsync(strategy.Weights, reference, token);
                outcomes.Add(StrategyOutcome.Measure(strategy.Name, result, reference.EndPln));
            }
            catch (InvalidDataException ex) { warnings.Add($"{strategy.Name}: {ex.Message}"); }
            catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !token.IsCancellationRequested)
            {
                warnings.Add($"{strategy.Name}: nie udało się pobrać notowań lub kursów walut.");
            }
        }
        return new(outcomes, warnings);
    }
}
