namespace EquityHub.Domain;

public sealed record TargetPosition(string Symbol, decimal CurrentPln, decimal TargetPercent);
public sealed record RebalanceLine(string Symbol, decimal CurrentPln, decimal TargetPercent,
    decimal PurchasePln, decimal AfterPln, decimal AfterPercent);
public sealed record RebalancePlan(decimal? MinimumDeposit, decimal UnallocatedCash, IReadOnlyList<RebalanceLine> Lines);

public static class RebalanceCalculator
{
    public static RebalancePlan Calculate(IEnumerable<TargetPosition> positions, decimal availableCash, decimal deposit)
    {
        ArgumentNullException.ThrowIfNull(positions);
        if (availableCash < 0) throw new ArgumentException("Available cash cannot be negative.", nameof(availableCash));
        if (deposit < 0) throw new ArgumentException("Deposit cannot be negative.", nameof(deposit));

        var targets = positions as IReadOnlyList<TargetPosition> ?? positions.ToArray();
        var symbols = new HashSet<string>(StringComparer.Ordinal);
        decimal current = 0, targetSum = 0;
        decimal? minimumTotal = 0;
        foreach (var target in targets)
        {
            if (target is null || string.IsNullOrWhiteSpace(target.Symbol) || !symbols.Add(target.Symbol))
                throw new ArgumentException("Expected one position per nonempty symbol.", nameof(positions));
            if (target.CurrentPln < 0 || target.TargetPercent is < 0 or > 100)
                throw new ArgumentException("Expected nonnegative values and targets between 0 and 100.", nameof(positions));

            current += target.CurrentPln;
            targetSum += target.TargetPercent;
            // Without sales, each target's share of the final total must cover its current value.
            if (target.TargetPercent == 0 && target.CurrentPln > 0) minimumTotal = null;
            else if (target.TargetPercent > 0 && minimumTotal.HasValue)
                minimumTotal = Math.Max(minimumTotal.Value, target.CurrentPln * 100 / target.TargetPercent);
        }
        if (targetSum != 100) throw new ArgumentException("Target percentages must sum to 100.", nameof(positions));

        decimal? minimumDeposit = minimumTotal.HasValue
            ? Math.Ceiling(Math.Max(0, minimumTotal.Value - current - availableCash) * 100) / 100 : null;
        var budget = availableCash + deposit;
        var total = current + budget;
        var spendable = Math.Round(budget, 2, MidpointRounding.ToZero);
        var purchases = new decimal[targets.Count];
        if (spendable > 0) Allocate(targets, total, spendable, purchases);

        var lines = new RebalanceLine[targets.Count];
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            var after = target.CurrentPln + purchases[i];
            lines[i] = new(target.Symbol, target.CurrentPln, target.TargetPercent, purchases[i], after,
                total > 0 ? after * 100 / total : 0);
        }
        return new(minimumDeposit, budget - spendable, lines);
    }

    private static void Allocate(IReadOnlyList<TargetPosition> targets, decimal total, decimal budget, decimal[] purchases)
    {
        decimal deficits = 0;
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            purchases[i] = Math.Max(0, total * target.TargetPercent / 100 - target.CurrentPln);
            deficits += purchases[i];
        }

        // Assign whole grosze first, then give spare grosze to the largest fractional remainders.
        var remaining = budget;
        var fractions = new List<(int Index, decimal Remainder)>();
        for (var i = 0; i < purchases.Length; i++)
        {
            if (purchases[i] == 0) continue;
            var share = purchases[i] * budget / deficits;
            purchases[i] = Math.Round(share, 2, MidpointRounding.ToZero);
            remaining -= purchases[i];
            if (share > purchases[i]) fractions.Add((i, share - purchases[i]));
        }
        if (remaining == 0) return;

        foreach (var fraction in fractions.OrderByDescending(f => f.Remainder)
                     .ThenBy(f => targets[f.Index].Symbol, StringComparer.Ordinal))
        {
            purchases[fraction.Index] += 0.01m;
            remaining -= 0.01m;
            if (remaining == 0) break;
        }
    }
}
