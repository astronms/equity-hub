namespace EquityHub.Domain;

// TotalPln is the gross consideration on either side; fees are positive expenses.
public sealed record Fill(long AccountId, string Symbol, DateTime Time, Side Side,
    decimal Quantity, decimal TotalPln, decimal FeePln = 0m);

public readonly record struct FifoLot(long AccountId, string Symbol, DateTime Time,
    decimal Quantity, decimal CostPln);

public sealed record FifoResult(decimal RealizedPln, IReadOnlyList<FifoLot> RemainingLots)
{
    public decimal RemainingCostPln => RemainingLots.Sum(lot => lot.CostPln);
}

public static class FifoCalculator
{
    public static FifoResult Calculate(IEnumerable<Fill> fills)
    {
        var remaining = new List<FifoLot>();
        decimal realized = 0m;

        foreach (var position in fills.GroupBy(fill => (fill.AccountId, fill.Symbol)))
        {
            // Stable ordering preserves the broker's sequence for simultaneous fills.
            var ordered = position.OrderBy(fill => fill.Time).ToArray();
            decimal available = 0m, sold = 0m;
            foreach (var fill in ordered)
            {
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fill.Quantity);
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fill.TotalPln);
                ArgumentOutOfRangeException.ThrowIfNegative(fill.FeePln);

                switch (fill.Side)
                {
                    case Side.Buy:
                        available += fill.Quantity;
                        break;
                    case Side.Sell:
                        if (fill.Quantity > available)
                            throw new InvalidOperationException(
                                $"Account {fill.AccountId} cannot sell {fill.Quantity} {fill.Symbol} at {fill.Time:O}; only {available} available.");
                        available -= fill.Quantity;
                        sold += fill.Quantity;
                        realized += fill.TotalPln - fill.FeePln;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(fills), fill.Side, "Unknown trade side.");
                }
            }

            // With short sales excluded, all sales consume a prefix of the buys. Split the
            // boundary lot only once so repeated sales never round away a fee residual.
            foreach (var buy in ordered)
            {
                if (buy.Side != Side.Buy) continue;
                var cost = buy.TotalPln + buy.FeePln;
                if (sold >= buy.Quantity)
                {
                    realized -= cost;
                    sold -= buy.Quantity;
                    continue;
                }

                var consumedCost = sold == 0m ? 0m : cost * sold / buy.Quantity;
                realized -= consumedCost;
                remaining.Add(new FifoLot(buy.AccountId, buy.Symbol, buy.Time,
                    buy.Quantity - sold, cost - consumedCost));
                sold = 0m;
            }
        }

        return new FifoResult(realized, remaining);
    }
}
