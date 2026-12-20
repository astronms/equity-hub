using EquityHub.Domain;

namespace EquityHub.Application;

public interface IExchangeRateProvider
{
    Task<decimal> GetPlnRateAsync(Currency currency, DateOnly date, CancellationToken cancellationToken = default);
}
