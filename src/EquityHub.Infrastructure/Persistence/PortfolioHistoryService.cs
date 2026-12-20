using EquityHub.Application;
using EquityHub.Domain;
using Microsoft.EntityFrameworkCore;

namespace EquityHub.Infrastructure.Persistence;

public sealed class PortfolioHistoryService(HubContext db, IExchangeRateProvider rates, IMarketPriceProvider? prices)
    : IPortfolioHistoryService
{
    public async Task<PortfolioHistory> BuildAsync(string? portfolio = null, long? accountId = null,
        CancellationToken cancellationToken = default)
    {
        var revision = db.Batches.Max(x => (long?)x.Id);
        var (accounts, date, open, closed, cash, counterparties) = PortfolioAnalytics.LoadLedger(db, portfolio, accountId);
        var warnings = new HashSet<string>();
        if (cash.Any(x => x.Kind == CashKind.InternalTransfer && !counterparties.ContainsKey(x.Id)))
            warnings.Add("Niepowiązane transfery potraktowano jako przepływy zewnętrzne.");
        if (cash.Any(x => x.Kind == CashKind.Other)) warnings.Add("Nierozpoznane operacje wpływają na saldo, ale nie na wkład.");
        if (open.Any(x => x.Side != Side.Buy) || closed.Any(x => x.Side != Side.Buy))
            throw new InvalidDataException("Wycena historyczna nie obsługuje pozycji krótkich.");
        var lots = open.Select(x => new HistoricalLot(x.AccountId, x.PositionId, x.Symbol, x.Quantity, x.OpenedAt, null))
            .Concat(closed.Select(x => new HistoricalLot(x.AccountId, x.PositionId, x.Symbol, x.Quantity, x.OpenedAt, x.ClosedAt))).ToArray();
        var movements = cash.Select(x => new LedgerMovement(x.AccountId, x.Time, new Money(x.Amount, x.Currency),
            x.Kind is CashKind.Deposit or CashKind.Withdrawal || x.Kind == CashKind.InternalTransfer &&
            (!counterparties.TryGetValue(x.Id, out var other) || !accounts.Contains(other))));
        var ids = accounts.Order().ToArray();
        var scope = $",{string.Join(',', ids)},";
        var brokers = db.Accounts.Where(x => ids.Contains(x.Id)).ToDictionary(x => x.Id, x => x.Broker);
        var classes = db.Instruments.AsNoTracking().ToDictionary(x => (x.Broker, x.Symbol), x => x.AssetClass);
        var marks = BrokerMarks(ids, date, open);
        var quotes = new Dictionary<(string, DateOnly), MarketQuote>();
        var currencies = new Dictionary<string, Currency>();
        if (prices is not null)
        {
            foreach (var group in lots.GroupBy(l => l.Symbol))
            {
                var from = DateOnly.FromDateTime(group.Min(l => l.OpenedAt));
                var to = group.Max(l => l.ClosedAt is { } time ? DateOnly.FromDateTime(time).AddDays(-1) : date);
                if (to < from) continue;
                try
                {
                    var data = await prices.GetAsync(group.Key, from.AddDays(-2), to, cancellationToken);
                    foreach (var quote in data)
                    {
                        if (currencies.TryGetValue(group.Key, out var unit) && unit != quote.Currency)
                            throw new InvalidDataException($"Niespójna waluta notowań {group.Key}.");
                        currencies[group.Key] = quote.Currency;
                        quotes.Add((group.Key, quote.Date), quote);
                    }
                }
                catch (HttpRequestException) { warnings.Add($"{group.Key}: źródło notowań niedostępne."); }
                catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
                { warnings.Add($"{group.Key}: przekroczono czas pobierania notowań."); }
            }
        }

        // New imports invalidate affected scopes. A later offline run must not erase
        // complete historical valuations just because it has no quote source.
        var saved = prices is null
            ? db.PortfolioSnapshots.AsNoTracking().Where(x => x.Scope == scope && x.Date < date && x.MarketPln != null)
                .ToDictionary(x => x.Date, x => x.MarketPln!.Value)
            : null;
        var series = new List<HistoryPoint>();
        var exposures = new List<Exposure>();
        decimal net = 0;
        async ValueTask<decimal> Convert(decimal amount, Currency currency, DateOnly day)
        {
            if (currency == Currency.PLN || amount == 0) return amount;
            return CurrencyConverter.ToPln(new(amount, currency), await rates.GetPlnRateAsync(currency, day, cancellationToken));
        }
        foreach (var state in PortfolioReconstructor.Replay(lots, movements, date))
        {
            cancellationToken.ThrowIfCancellationRequested();
            decimal balance = 0, flow = 0;
            decimal? market = 0;
            foreach (var (unit, amount) in state.Cash)
            {
                var value = await Convert(amount, unit, state.Date);
                balance += value;
                if (state.Date == date && value != 0) exposures.Add(new("Gotówka", unit, "Gotówka", value));
            }
            foreach (var (unit, amount) in state.ExternalFlows) flow += await Convert(amount, unit, state.Date);
            net += flow;
            if (saved is not null && saved.TryGetValue(state.Date, out var previous))
            {
                series.Add(new(state.Date, balance, previous, flow, net, null));
                continue;
            }
            foreach (var holding in state.Holdings)
            {
                var symbol = holding.Symbol;
                var key = (holding.AccountId, symbol, state.Date);
                decimal value;
                if (marks.TryGetValue(key, out var mark) && mark.Quantity == holding.Quantity)
                    value = await Convert(mark.Value.Amount, mark.Value.Currency, state.Date);
                else if (quotes.TryGetValue((symbol, TradingDay(state.Date)), out var quote))
                    value = await Convert(holding.Quantity * quote.Close, quote.Currency, state.Date);
                else
                {
                    warnings.Add($"{symbol}: brak części wycen. Luki w historii nie są zerami.");
                    market = null;
                    continue;
                }
                market += value;
                if (state.Date != date) continue;
                var category = classes.GetValueOrDefault((brokers[holding.AccountId], symbol), "Nieznana");
                if (!currencies.TryGetValue(symbol, out var currency))
                {
                    currency = Path.GetExtension(symbol).ToUpperInvariant() switch
                    {
                        ".PL" => Currency.PLN, ".US" => Currency.USD, ".DE" => Currency.EUR,
                        _ => throw new InvalidDataException($"Nieznana waluta notowań {symbol}. Podaj notowania CSV z walutą.")
                    };
                }
                exposures.Add(new(symbol, currency, category, value));
            }
            series.Add(new(state.Date, balance, market, flow, net, null));
        }
        var twr = TwrCalculator.Calculate(series.Select(x => new DailyValuation(x.Date, x.ValuePln, x.ExternalFlowPln)));
        for (int i = 0; i < series.Count; i++) series[i] = series[i] with { CumulativeTwr = twr[i].CumulativeReturn };
        var allocation = series.Count > 0 && series[^1].ValuePln.HasValue ? AllocationCalculator.Calculate(exposures) : null;
        if (series.Count > 0 && series[^1].CumulativeTwr is null)
            warnings.Add("Brak wycen lub kapitału potrzebnych do obliczenia TWR.");
        await SaveAsync(scope, series, revision, cancellationToken);
        return new(series, allocation, warnings.ToArray());
    }

    private static DateOnly TradingDay(DateOnly day) => day.DayOfWeek switch
    {
        DayOfWeek.Saturday => day.AddDays(-1), DayOfWeek.Sunday => day.AddDays(-2), _ => day
    };

    private Dictionary<(long, string, DateOnly), (decimal Quantity, Money Value)> BrokerMarks(long[] accounts, DateOnly date, OpenLot[] open)
    {
        var start = date.ToDateTime(TimeOnly.MinValue);
        var rows = db.OpenPositions.AsNoTracking().Where(x => accounts.Contains(x.AccountId) && x.AsOf < start)
            .AsEnumerable().Concat(open);
        var marks = new Dictionary<(long, string, DateOnly), (decimal, Money)>();
        foreach (var daily in rows.GroupBy(x => (x.AccountId, x.Symbol, DateOnly.FromDateTime(x.AsOf))))
        {
            var latest = daily.Max(x => x.AsOf);
            var lots = daily.Where(x => x.AsOf == latest).ToArray();
            if (lots.Any(x => !x.MarketValue.HasValue || x.Currency != lots[0].Currency)) continue;
            marks[daily.Key] = (lots.Sum(x => x.Quantity), new(lots.Sum(x => x.MarketValue!.Value), lots[0].Currency));
        }
        return marks;
    }

    private async Task SaveAsync(string scope, List<HistoryPoint> series, long? revision, CancellationToken token)
    {
        using var tx = db.Database.BeginTransaction();
        if (revision != db.Batches.Max(x => (long?)x.Id))
            throw new InvalidDataException("W trakcie analizy zmieniły się dane. Uruchom analizę ponownie.");
        var existing = await db.PortfolioSnapshots.Where(x => x.Scope == scope).ToDictionaryAsync(x => x.Date, token);
        foreach (var point in series)
        {
            if (!existing.Remove(point.Date, out var snapshot))
            {
                snapshot = new PortfolioSnapshot { Scope = scope, Date = point.Date };
                db.PortfolioSnapshots.Add(snapshot);
            }
            snapshot.CashPln = point.CashPln;
            snapshot.MarketPln = point.MarketPln;
            snapshot.ExternalFlowPln = point.ExternalFlowPln;
            snapshot.NetContributionsPln = point.NetContributionsPln;
            snapshot.CumulativeTwr = point.CumulativeTwr;
        }
        db.PortfolioSnapshots.RemoveRange(existing.Values);
        await db.SaveChangesAsync(token);
        tx.Commit();
    }
}
