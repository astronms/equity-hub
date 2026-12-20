using EquityHub.Application;
using EquityHub.Domain;
using Microsoft.EntityFrameworkCore;

namespace EquityHub.Infrastructure.Persistence;

public sealed class PortfolioAnalytics(HubContext db, IExchangeRateProvider rates) : IPortfolioAnalytics
{
    internal static (HashSet<long> Accounts, DateOnly Date, OpenLot[] Open, ClosedLot[] Closed,
        CashEntry[] Cash, Dictionary<long, long> Counterparties) LoadLedger(HubContext db, string? portfolio, long? accountId)
    {
        var accounts = db.Accounts.AsNoTracking().Where(a => (portfolio == null || a.Portfolio.Name == portfolio)
            && (accountId == null || a.Id == accountId)).Select(x => x.Id).ToHashSet();
        if (accounts.Count == 0) throw new InvalidDataException("Nie znaleziono rachunków do analizy.");
        var ids = accounts.ToArray();
        var snapshots = db.Batches.Where(x => x.AccountId != null && ids.Contains(x.AccountId.Value)
                && x.Status == "Imported" && x.AsOf != null)
            .GroupBy(x => x.AccountId!.Value).Select(g => new { Id = g.Key, AsOf = g.Max(b => b.AsOf!.Value) })
            .ToDictionary(x => x.Id, x => x.AsOf);
        if (snapshots.Count != accounts.Count || snapshots.Values.Select(t => t.Date).Distinct().Count() != 1)
            throw new InvalidDataException("Potrzebne są wyceny wszystkich wybranych rachunków z tego samego dnia.");
        var day = snapshots.Values.First().Date;
        var date = DateOnly.FromDateTime(day);
        var end = day.AddDays(1);
        var open = db.OpenPositions.AsNoTracking().Where(x => ids.Contains(x.AccountId) && x.AsOf >= day && x.AsOf < end)
            .AsEnumerable().Where(x => snapshots[x.AccountId] == x.AsOf).ToArray();
        // Date-only imports describe the whole day; a timestamp limits the account to that instant.
        bool Included(long id, DateTime time) => !snapshots.TryGetValue(id, out var cutoff)
            || cutoff.TimeOfDay == TimeSpan.Zero || time <= cutoff;
        var closed = db.ClosedPositions.AsNoTracking().Where(x => ids.Contains(x.AccountId) && x.ClosedAt < end)
            .AsEnumerable().Where(x => Included(x.AccountId, x.ClosedAt)).ToArray();
        var cash = db.CashOperations.AsNoTracking().Where(x => ids.Contains(x.AccountId) && x.Time < end)
            .OrderBy(x => x.Time).AsEnumerable().Where(x => Included(x.AccountId, x.Time)).ToArray();
        var counterparties = new Dictionary<long, long>();
        var pairs = from link in db.Transfers
                    join debit in db.CashOperations on link.OutgoingId equals debit.Id
                    join credit in db.CashOperations on link.IncomingId equals credit.Id
                    where (ids.Contains(debit.AccountId) || ids.Contains(credit.AccountId)) && debit.Time < end && credit.Time < end
                    select new { link.OutgoingId, link.IncomingId, From = debit.AccountId, To = credit.AccountId,
                        Sent = debit.Time, Received = credit.Time };
        foreach (var pair in pairs)
        {
            if (!Included(pair.From, pair.Sent) || !Included(pair.To, pair.Received)) continue;
            counterparties.Add(pair.OutgoingId, pair.To);
            counterparties.Add(pair.IncomingId, pair.From);
        }

        return (accounts, date, open, closed, cash, counterparties);
    }

    public async Task<PortfolioAnalysis> AnalyzeAsync(string? portfolio = null, long? accountId = null,
        CancellationToken cancellationToken = default)
    {
        var (accounts, date, open, closed, cash, counterparties) = LoadLedger(db, portfolio, accountId);
        if (open.Any(x => x.MarketValue is null))
            throw new InvalidDataException("Brak wartości rynkowej pozycji w walucie rachunku.");
        var fx = new Dictionary<(Currency, DateOnly), decimal>();
        async Task Load(Currency currency, DateOnly at)
        {
            if (currency != Currency.PLN && !fx.ContainsKey((currency, at)))
                fx[(currency, at)] = await rates.GetPlnRateAsync(currency, at, cancellationToken);
        }
        decimal Pln(Money money, DateOnly at) => CurrencyConverter.ToPln(money,
            money.Currency == Currency.PLN ? 1m : fx[(money.Currency, at)]);
        decimal EntryPln(CashEntry x) => Pln(new(x.Amount, x.Currency), DateOnly.FromDateTime(x.Time));
        foreach (var row in cash)
        {
            await Load(row.Currency, date);
            if (row.Kind is CashKind.Deposit or CashKind.Withdrawal or CashKind.InternalTransfer
                or CashKind.Dividend or CashKind.WithholdingTax or CashKind.TradeSettlement)
                await Load(row.Currency, DateOnly.FromDateTime(row.Time));
        }
        foreach (var lot in open) await Load(lot.Currency, date);
        var movements = cash.Select(x => new CashMovement(x.AccountId, DateOnly.FromDateTime(x.Time), x.Kind,
            new(x.Amount, x.Currency), counterparties.TryGetValue(x.Id, out var other) ? other : null));
        var balance = PortfolioBalanceCalculator.Calculate(movements, accounts, date, Pln);
        var dividends = DividendAggregator.Calculate(cash.Where(x => x.Kind is CashKind.Dividend or CashKind.WithholdingTax)
            .Select(x => new DividendEntry(x.AccountId, DateOnly.FromDateTime(x.Time), x.Symbol, x.Kind, EntryPln(x))));
        var market = open.Sum(x => Pln(new(x.MarketValue!.Value, x.Currency), date));
        var fifo = SettledTrades.Calculate(open, closed, cash, EntryPln);
        var warnings = new List<string>();
        decimal realized, unrealized;
        if (fifo is not null)
        {
            realized = fifo.RealizedPln;
            unrealized = market - fifo.RemainingCostPln;
        }
        else
        {
            if (open.Any(x => x.GrossProfit is null) || closed.Any(x => x.GrossProfit is null))
                throw new InvalidDataException("Brak pełnych rozliczeń FIFO i wyniku brutto brokera.");
            warnings.Add("Niepełne powiązania rozliczeń. Podział wyniku według danych brutto brokera, nie FIFO.");
            foreach (var lot in closed) await Load(lot.Currency, DateOnly.FromDateTime(lot.ClosedAt));
            realized = closed.Sum(x => Pln(new(x.GrossProfit!.Value, x.Currency), DateOnly.FromDateTime(x.ClosedAt)));
            unrealized = open.Sum(x => Pln(new(x.GrossProfit!.Value, x.Currency), date));
        }
        var profit = ProfitLossCalculator.Calculate(balance.NetContributionsPln, balance.CashPln, market, realized, unrealized);
        if (balance.UnmatchedTransfers > 0) warnings.Add("Niepowiązane transfery potraktowano jako przepływy zewnętrzne.");
        if (cash.Any(x => x.Kind == CashKind.Other)) warnings.Add("Nierozpoznane operacje wpływają na saldo, ale nie na wkład.");
        var xirr = XirrCalculator.Calculate(balance.InvestorFlows.Append(new DatedFlow(date, profit.Value)));
        if (xirr is not null && date.DayNumber - balance.InvestorFlows.Min(x => x.Date.DayNumber) < 365)
            warnings.Add("XIRR jest przeliczony na rok z okresu krótszego niż rok, nie jest prognozą.");
        return new(date, balance, profit, dividends, xirr, fifo is not null, warnings);
    }
}
