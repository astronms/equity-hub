namespace EquityHub.Domain;

public sealed record DividendEntry(long AccountId, DateOnly Date, string? Symbol, CashKind Kind, decimal AmountPln);

public sealed record DividendPeriod(int Year, int? Month, decimal Gross, decimal Tax)
{
    public decimal Net => Gross - Tax;
}

public sealed record DividendBreakdown(int Year, int Month, long AccountId, string? Symbol, decimal Gross, decimal Tax)
{
    public decimal Net => Gross - Tax;
}

public sealed record DividendSummary(IReadOnlyList<DividendPeriod> Monthly, IReadOnlyList<DividendPeriod> Annual,
    IReadOnlyList<DividendBreakdown> Breakdown);

public static class DividendAggregator
{
    public static DividendSummary Calculate(IEnumerable<DividendEntry> entries)
    {
        var totals = new Dictionary<(int Year, int Month, long AccountId, string? Symbol), (decimal Gross, decimal Tax)>();
        foreach (var entry in entries)
        {
            if (entry.Kind is not (CashKind.Dividend or CashKind.WithholdingTax))
                continue;

            var key = (entry.Date.Year, entry.Date.Month, entry.AccountId, entry.Symbol);
            totals.TryGetValue(key, out var total);
            if (entry.Kind == CashKind.Dividend)
                total.Gross += entry.AmountPln;
            else
                total.Tax -= entry.AmountPln; // A debit increases tax paid; a refund reduces it.
            totals[key] = total;
        }

        var breakdown = totals.Select(pair => new DividendBreakdown(pair.Key.Year, pair.Key.Month,
                pair.Key.AccountId, pair.Key.Symbol, pair.Value.Gross, pair.Value.Tax))
            .OrderBy(row => row.Year).ThenBy(row => row.Month)
            .ThenBy(row => row.AccountId).ThenBy(row => row.Symbol, StringComparer.Ordinal)
            .ToArray();
        var monthly = breakdown.GroupBy(row => (row.Year, row.Month))
            .Select(group => new DividendPeriod(group.Key.Year, group.Key.Month,
                group.Sum(row => row.Gross), group.Sum(row => row.Tax)))
            .ToArray();
        var annual = monthly.GroupBy(row => row.Year)
            .Select(group => new DividendPeriod(group.Key, null, group.Sum(row => row.Gross), group.Sum(row => row.Tax)))
            .ToArray();
        return new DividendSummary(monthly, annual, breakdown);
    }
}
