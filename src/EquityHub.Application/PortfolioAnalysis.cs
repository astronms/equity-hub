using EquityHub.Domain;

namespace EquityHub.Application;

public sealed record PortfolioAnalysis(DateOnly AsOf, PortfolioBalance Balance, ProfitLoss Profit,
    DividendSummary Dividends, decimal? Xirr, bool UsesFifo, IReadOnlyList<string> Warnings);

public interface IPortfolioAnalytics
{
    Task<PortfolioAnalysis> AnalyzeAsync(string? portfolio = null, long? accountId = null,
        CancellationToken cancellationToken = default);
}
