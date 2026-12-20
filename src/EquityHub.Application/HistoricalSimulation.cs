using EquityHub.Domain;

namespace EquityHub.Application;

public sealed record SimulationResult(IReadOnlyList<HistoryPoint> Series, int PaymentCount,
    IReadOnlyDictionary<string, DateOnly> DeferredPurchases, bool WaitForQuotes, int DelayedPayments)
{
    public DateOnly From => Series[0].Date;
    public DateOnly To => Series[^1].Date;
    public decimal StartPln => Series[0].NetContributionsPln;
    public decimal ContributedPln => Series[^1].NetContributionsPln;
    public decimal EndPln => Series[^1].ValuePln!.Value;
    public decimal ProfitPln => EndPln - ContributedPln;
    public decimal ReturnFraction => ProfitPln / ContributedPln;
}

public sealed class HistoricalSimulation(IMarketPriceProvider prices, IExchangeRateProvider rates)
{
    private sealed class Holding(string symbol, decimal weight, Currency currency, Dictionary<DateOnly, decimal> closes,
        DateOnly availableFrom)
    {
        public string Symbol { get; } = symbol;
        public decimal Weight { get; } = weight;
        public Currency Currency { get; } = currency;
        public Dictionary<DateOnly, decimal> Closes { get; } = closes;
        public DateOnly AvailableFrom { get; set; } = availableFrom;
        public decimal LastBuyPrice { get; private set; }
        private decimal valueAtPurchase;

        public decimal ValueAt(decimal price) => LastBuyPrice == 0 ? 0 : valueAtPurchase * price / LastBuyPrice;

        public void Buy(decimal price, decimal valueBefore, decimal purchase)
        {
            valueAtPurchase = valueBefore + purchase;
            LastBuyPrice = price;
        }
    }

    public async Task<SimulationResult> RunAsync(IReadOnlyList<AllocationSlice> weights, DateOnly? from, DateOnly to,
        decimal capitalPln, decimal monthlyPln = 0, bool waitForQuotes = false, CancellationToken cancellationToken = default)
    {
        try
        {
            return await CalculateAsync(weights, from, to, capitalPln, monthlyPln, waitForQuotes, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidDataException("Nie udało się pobrać notowań lub kursów walut do symulacji.", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidDataException("Przekroczono czas pobierania danych do symulacji.", ex);
        }
    }

    internal Task<SimulationResult> ReplayAsync(IReadOnlyList<AllocationSlice> weights, SimulationResult reference,
        CancellationToken token) =>
        CalculateAsync(weights, reference.From, reference.To, reference.StartPln, 0, reference.WaitForQuotes, token, reference);

    private async Task<SimulationResult> CalculateAsync(IReadOnlyList<AllocationSlice> weights, DateOnly? requestedFrom, DateOnly to,
        decimal capital, decimal monthly, bool waitForQuotes, CancellationToken cancellationToken, SimulationResult? reference = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var from = requestedFrom ?? DateOnly.FromDateTime(DateTime.UnixEpoch);
        if (from >= to) throw new InvalidDataException("Data początkowa symulacji musi być wcześniejsza niż końcowa.");
        if (capital <= 0 || decimal.Round(capital, 2) != capital)
            throw new InvalidDataException("Podaj dodatnią kwotę inwestycji z dokładnością do grosza.");
        if (monthly < 0 || decimal.Round(monthly, 2) != monthly)
            throw new InvalidDataException("Dopłata miesięczna nie może być ujemna ani zawierać części grosza.");
        var total = weights.Sum(x => x.ValuePln);
        if (total <= 0 || weights.Any(x => x.ValuePln < 0))
            throw new InvalidDataException("Symulacja wymaga dodatniego portfela bez ujemnych udziałów.");

        decimal cashWeight = 0;
        var holdings = new List<Holding>();
        foreach (var slice in weights)
        {
            if (slice.ValuePln == 0) continue;
            if (slice.Label == "Gotówka")
            {
                cashWeight += slice.ValuePln;
                continue;
            }

            var quotes = await prices.GetAsync(slice.Label, from, to, cancellationToken);
            var closes = new Dictionary<DateOnly, decimal>(quotes.Count);
            Currency? currency = null;
            foreach (var quote in quotes)
            {
                if (quote.Date < from || quote.Date > to) continue;
                currency ??= quote.Currency;
                if (quote.Close <= 0 || quote.Currency != currency || !closes.TryAdd(quote.Date, quote.Close))
                    throw new InvalidDataException($"Nieprawidłowe notowania {slice.Label} z dnia {quote.Date:yyyy-MM-dd}.");
            }
            if (currency is null || closes.Count < 2)
                throw new InvalidDataException($"Symulacja wymaga co najmniej dwóch notowań {slice.Label} w wybranym okresie.");
            holdings.Add(new(slice.Label, slice.ValuePln, currency.Value, closes, closes.Keys.Min()));
        }

        if (requestedFrom is null)
        {
            if (holdings.Count == 0)
                throw new InvalidDataException("Portfel zawiera tylko gotówkę. Wybierz datę rozpoczęcia.");
            from = waitForQuotes ? holdings.Min(h => h.AvailableFrom) : holdings.Max(h => h.AvailableFrom);
        }

        // A normal holiday gap moves the opening trade, except when matching an existing deposit calendar.
        foreach (var holding in holdings)
            if (!waitForQuotes || reference is null && holding.AvailableFrom.DayNumber - from.DayNumber <= 7)
                holding.AvailableFrom = from;

        var series = new List<HistoryPoint>();
        var deferred = new Dictionary<string, DateOnly>();
        var dailyRates = new Dictionary<Currency, decimal>();
        decimal contributed = 0, cash = 0, linked = 1, periodOpening = 0;
        var payments = 0;
        var delayedPayments = 0;
        decimal pending = 0;
        var pendingSince = 0;
        var months = (to.Year - from.Year) * 12 + to.Month - from.Month;
        DateOnly? NextPayment() => monthly > 0 && payments < months ? from.AddMonths(payments + 1) : null;
        var due = NextPayment();
        for (var day = from.DayNumber; day <= to.DayNumber; day++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var date = DateOnly.FromDayNumber(day);
            // Reuse the actual trade calendar, not a new schedule anchored to the first trading day.
            var benchmarkDay = reference?.Series[day - from.DayNumber];
            if (benchmarkDay is { ValuePln: null }) continue;
            if (pending > 0 && day - pendingSince > 7)
                throw new InvalidDataException("Brak notowań w ciągu tygodnia po wpłacie.");
            if (!HasAllCloses(holdings, date))
            {
                if (benchmarkDay is not null && (date == to || !waitForQuotes && benchmarkDay.ExternalFlowPln > 0))
                    throw new InvalidDataException($"Brak notowań na dzień wpłaty lub końcowej wyceny ({date:dd.MM.yyyy}).");
                if (benchmarkDay is { ExternalFlowPln: > 0 })
                {
                    pending = benchmarkDay.ExternalFlowPln;
                    pendingSince = day;
                    delayedPayments++;
                    payments++;
                }
                continue;
            }

            var opening = series.Count == 0;
            var flow = opening ? capital : 0m;
            // Always count from the original date: Jan 31 → Feb 28 → Mar 31.
            if (benchmarkDay is not null)
            {
                flow = benchmarkDay.ExternalFlowPln;
                if (!opening && flow > 0) payments++;
            }
            else if (!opening && due is { } scheduled && date >= scheduled)
            {
                if (date.DayNumber - scheduled.DayNumber > 7)
                    throw new InvalidDataException($"Brak wspólnej sesji w ciągu tygodnia od dopłaty {scheduled:dd.MM.yyyy}.");
                flow = monthly;
                payments++;
                due = NextPayment();
            }

            // During a local holiday the benchmark receives the deposit on time but cannot trade yet.
            if (!opening)
                for (var gap = series[^1].Date.DayNumber + 1; gap < day; gap++)
                {
                    var reserved = gap >= pendingSince ? pending : 0;
                    series.Add(new(DateOnly.FromDayNumber(gap), cash + reserved, null,
                        gap == pendingSince ? pending : 0, contributed + reserved, null));
                }
            var invested = flow + pending;
            pending = 0;

            dailyRates.Clear();
            var before = cash;
            var uninvested = cashWeight;
            foreach (var holding in holdings)
            {
                if (date < holding.AvailableFrom)
                {
                    uninvested += holding.Weight;
                    continue;
                }

                var price = await PricePlnAsync(holding, date, dailyRates, cancellationToken);
                var value = holding.ValueAt(price);
                before += value;
                var purchase = invested;
                if (holding.LastBuyPrice == 0 && !opening)
                {
                    // Transfer reserved cash into the newly quoted fund, not a second external flow.
                    purchase += contributed;
                    deferred.Add(holding.Symbol, date);
                }
                if (purchase > 0) holding.Buy(price, value, purchase * holding.Weight / total);
            }

            // Trades execute at the close. Link performance before adding that day's money.
            var growth = opening ? 1m : linked * (before / periodOpening);
            var closing = before + invested;
            if (invested > 0)
            {
                linked = growth;
                periodOpening = closing;
                contributed += invested;
            }
            cash = contributed * uninvested / total;
            series.Add(new(date, cash, closing - cash, flow, contributed, growth - 1));
        }
        if (series.Count < 2 || holdings.Exists(h => h.LastBuyPrice == 0))
            throw new InvalidDataException("Brak dwóch wspólnych sesji z notowaniami wszystkich instrumentów w wybranym okresie.");
        // Allow weekends and market holidays, but never silently turn a five-year period into a shorter one.
        if (series[0].Date.DayNumber - from.DayNumber > 7 || to.DayNumber - series[^1].Date.DayNumber > 7)
            throw new InvalidDataException($"Za mało danych dla wybranego okresu. Wspólne notowania: {series[0].Date:dd.MM.yyyy} – {series[^1].Date:dd.MM.yyyy}. Uzupełnij notowania lub zmień daty.");
        return new(series, payments, deferred, waitForQuotes, delayedPayments);
    }

    private async ValueTask<decimal> PricePlnAsync(Holding holding, DateOnly date, Dictionary<Currency, decimal> dailyRates,
        CancellationToken cancellationToken)
    {
        var close = holding.Closes[date];
        var currency = holding.Currency;
        if (currency == Currency.PLN) return close;
        if (!dailyRates.TryGetValue(currency, out var rate))
        {
            rate = await rates.GetPlnRateAsync(currency, date, cancellationToken);
            if (rate <= 0) throw new InvalidDataException($"Brak prawidłowego kursu {currency}/PLN na dzień {date:yyyy-MM-dd}.");
            dailyRates.Add(currency, rate);
        }
        return CurrencyConverter.ToPln(new(close, currency), rate);
    }

    private static bool HasAllCloses(List<Holding> holdings, DateOnly date)
    {
        foreach (var holding in holdings)
            if (date >= holding.AvailableFrom && !holding.Closes.ContainsKey(date)) return false;
        return true;
    }
}
