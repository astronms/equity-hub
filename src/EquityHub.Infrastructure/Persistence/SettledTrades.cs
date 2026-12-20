using EquityHub.Domain;

namespace EquityHub.Infrastructure.Persistence;

internal static class SettledTrades
{
    // Use actual cash settlements, not quantity × quoted instrument price: XTB may have
    // converted the trade to account currency and split a fractional purchase into rows.
    public static FifoResult? Calculate(IEnumerable<OpenLot> open, IEnumerable<ClosedLot> closed,
        IEnumerable<CashEntry> cash, Func<CashEntry, decimal> inPln)
    {
        var payments = cash.Where(x => x.Kind == CashKind.TradeSettlement)
            .ToLookup(x => (x.AccountId, x.PositionId));
        var lots = open.Cast<Lot>().Concat(closed).GroupBy(x => (x.AccountId, x.PositionId));
        var fills = new List<Fill>();
        var matched = 0;
        foreach (var group in lots)
        {
            var first = group.First();
            if (group.Any(x => x.Side != Side.Buy || x.Symbol != first.Symbol || x.OpenedAt != first.OpenedAt)) return null;
            var rows = payments[group.Key];
            var purchases = rows.Where(x => x.Amount < 0).ToArray();
            if (purchases.Length == 0) return null;
            matched += purchases.Length;
            fills.Add(new(first.AccountId, first.Symbol, first.OpenedAt, Side.Buy, group.Sum(x => x.Quantity), -purchases.Sum(inPln)));

            var proceeds = rows.Where(x => x.Amount > 0).ToLookup(x => x.Time.Date);
            foreach (var sales in group.OfType<ClosedLot>().GroupBy(x => x.ClosedAt.Date))
            {
                var receipts = proceeds[sales.Key];
                if (!receipts.Any()) return null;
                matched += receipts.Count();
                // Proceeds can be consolidated by day. FIFO costs still depend on exact sale order.
                var remaining = receipts.Sum(inPln);
                var quantity = sales.Sum(x => x.Quantity);
                foreach (var sale in sales.OrderBy(x => x.ClosedAt))
                {
                    var amount = sale.Quantity == quantity ? remaining : remaining * sale.Quantity / quantity;
                    fills.Add(new(first.AccountId, first.Symbol, sale.ClosedAt, Side.Sell, sale.Quantity, amount));
                    remaining -= amount;
                    quantity -= sale.Quantity;
                }
            }
        }
        // Separately booked commissions are already debited in cash and stay in Other.
        if (matched != payments.Sum(group => group.Count())) return null;
        return FifoCalculator.Calculate(fills);
    }
}
