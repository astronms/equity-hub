namespace EquityHub.Domain;

public sealed record Exposure(string Symbol, Currency Currency, string AssetClass, decimal ValuePln);
public sealed record AllocationSlice(string Label, decimal ValuePln, decimal? Weight);
public sealed record AllocationSummary(IReadOnlyList<AllocationSlice> ByInstrument,
    IReadOnlyList<AllocationSlice> ByCurrency, IReadOnlyList<AllocationSlice> ByAssetClass);

public static class AllocationCalculator
{
    public static AllocationSummary Calculate(IEnumerable<Exposure> exposures)
    {
        var instruments = new Dictionary<string, decimal>();
        var currencies = new Dictionary<Currency, decimal>();
        var classes = new Dictionary<string, decimal>();
        decimal total = 0;
        foreach (var exposure in exposures)
        {
            instruments[exposure.Symbol] = instruments.GetValueOrDefault(exposure.Symbol) + exposure.ValuePln;
            currencies[exposure.Currency] = currencies.GetValueOrDefault(exposure.Currency) + exposure.ValuePln;
            classes[exposure.AssetClass] = classes.GetValueOrDefault(exposure.AssetClass) + exposure.ValuePln;
            total += exposure.ValuePln;
        }

        return new(Slices(instruments, total), Slices(currencies, total), Slices(classes, total));
    }

    private static AllocationSlice[] Slices<TKey>(Dictionary<TKey, decimal> values, decimal total) where TKey : notnull =>
        values.Select(pair => new AllocationSlice(pair.Key.ToString()!, pair.Value, total > 0 ? pair.Value / total : null))
            .OrderByDescending(slice => slice.ValuePln)
            .ThenBy(slice => slice.Label, StringComparer.Ordinal)
            .ToArray();
}
