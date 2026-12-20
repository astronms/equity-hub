using System.Collections.Immutable;

namespace EquityHub.Domain;

// A partially closed position contributes one lot per closed portion and one for the remainder.
public sealed record HistoricalLot(long AccountId, string PositionId, string Symbol, decimal Quantity,
    DateTime OpenedAt, DateTime? ClosedAt);

public sealed record LedgerMovement(long AccountId, DateTime Time, Money Value, bool IsExternal);
public sealed record Holding(long AccountId, string Symbol, decimal Quantity);
public sealed record DayState(DateOnly Date, IReadOnlyList<Holding> Holdings,
    IReadOnlyDictionary<Currency, decimal> Cash, IReadOnlyDictionary<Currency, decimal> ExternalFlows);

public static class PortfolioReconstructor
{
    private static readonly IComparer<(long AccountId, string Symbol)> HoldingOrder =
        Comparer<(long AccountId, string Symbol)>.Create((left, right) =>
        {
            var account = left.AccountId.CompareTo(right.AccountId);
            return account != 0 ? account : StringComparer.Ordinal.Compare(left.Symbol, right.Symbol);
        });

    public static IEnumerable<DayState> Replay(IEnumerable<HistoricalLot> lots,
        IEnumerable<LedgerMovement> movements, DateOnly through)
    {
        ArgumentNullException.ThrowIfNull(lots);
        ArgumentNullException.ThrowIfNull(movements);

        var trades = new Dictionary<int, List<(HistoricalLot Lot, decimal Delta)>>();
        var ledger = new Dictionary<int, List<LedgerMovement>>();
        var firstDay = through.DayNumber + 1;

        void Schedule<T>(Dictionary<int, List<T>> events, DateOnly date, T item)
        {
            firstDay = Math.Min(firstDay, date.DayNumber);
            if (!events.TryGetValue(date.DayNumber, out var items))
                events.Add(date.DayNumber, items = []);
            items.Add(item);
        }

        foreach (var lot in lots)
        {
            ArgumentNullException.ThrowIfNull(lot);
            var opened = DateOnly.FromDateTime(lot.OpenedAt);
            if (opened > through) continue;
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lot.AccountId);
            ArgumentException.ThrowIfNullOrWhiteSpace(lot.PositionId);
            ArgumentException.ThrowIfNullOrWhiteSpace(lot.Symbol);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lot.Quantity);
            if (lot.ClosedAt < lot.OpenedAt)
                throw new ArgumentException($"Position {lot.PositionId} closes before it opens.", nameof(lots));

            Schedule(trades, opened, (lot, lot.Quantity));
            if (lot.ClosedAt is DateTime close)
            {
                var closed = DateOnly.FromDateTime(close);
                if (closed <= through) Schedule(trades, closed, (lot, -lot.Quantity));
            }
        }

        foreach (var movement in movements)
        {
            ArgumentNullException.ThrowIfNull(movement);
            var date = DateOnly.FromDateTime(movement.Time);
            if (date > through) continue;
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(movement.AccountId);
            if (!Enum.IsDefined(movement.Value.Currency))
                throw new ArgumentOutOfRangeException(nameof(movements), movement.Value.Currency, "Unknown currency.");
            Schedule(ledger, date, movement);
        }

        if (firstDay > through.DayNumber) yield break;

        var active = new SortedDictionary<(long AccountId, string Symbol), Holding>(HoldingOrder);
        IReadOnlyList<Holding> holdings = ImmutableArray<Holding>.Empty;
        var cash = ImmutableDictionary.CreateBuilder<Currency, decimal>();
        var flows = ImmutableDictionary.CreateBuilder<Currency, decimal>();
        for (var day = firstDay; day <= through.DayNumber; day++)
        {
            if (trades.Remove(day, out var changes))
            {
                foreach (var (lot, delta) in changes)
                {
                    var key = (lot.AccountId, lot.Symbol);
                    var quantity = (active.GetValueOrDefault(key)?.Quantity ?? 0m) + delta;
                    if (quantity == 0) active.Remove(key);
                    else active[key] = new(lot.AccountId, lot.Symbol, quantity);
                }
                holdings = active.Values.ToImmutableArray();
            }

            // Cash is cumulative, but external flows belong only to the day they occur.
            flows.Clear();
            if (ledger.Remove(day, out var entries))
            {
                foreach (var entry in entries)
                {
                    var (amount, currency) = entry.Value;
                    cash[currency] = cash.GetValueOrDefault(currency) + amount;
                    if (entry.IsExternal) flows[currency] = flows.GetValueOrDefault(currency) + amount;
                }
            }
            yield return new(DateOnly.FromDayNumber(day), holdings, cash.ToImmutable(), flows.ToImmutable());
        }
    }
}
