using EquityHub.Domain;

namespace EquityHub.Application;

public sealed record MarketQuote(string Symbol, DateOnly Date, decimal Close, Currency Currency);

public interface IMarketPriceProvider
{
    Task<IReadOnlyList<MarketQuote>> GetAsync(string symbol, DateOnly from, DateOnly to,
        CancellationToken cancellationToken = default);
}
