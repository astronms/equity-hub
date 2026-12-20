using EquityHub.Domain;

namespace EquityHub.Application;

public sealed record HistoryPoint(DateOnly Date, decimal CashPln, decimal? MarketPln, decimal ExternalFlowPln,
    decimal NetContributionsPln, decimal? CumulativeTwr)
{
    public decimal? ValuePln => CashPln + MarketPln;
    public decimal? ProfitPln => ValuePln - NetContributionsPln;
}

public sealed record PortfolioHistory(IReadOnlyList<HistoryPoint> Series, AllocationSummary? Allocation,
    IReadOnlyList<string> Warnings);

public interface IPortfolioHistoryService
{
    Task<PortfolioHistory> BuildAsync(string? portfolio = null, long? accountId = null,
        CancellationToken cancellationToken = default);
}
