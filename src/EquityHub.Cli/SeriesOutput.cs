using System.Text.Json;
using EquityHub.Application;
using EquityHub.Domain;

internal static class SeriesOutput
{
    public static void Print(PortfolioHistory history, bool json)
    {
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(history, JsonSerializerOptions.Web));
            return;
        }
        if (history.Series.Count == 0)
        {
            Console.WriteLine("Brak operacji w wybranym zakresie.");
            return;
        }
        Console.WriteLine("Dzienny TWR: przepływy zewnętrzne na początku dnia. Wyceny w PLN.");
        Console.WriteLine("Data             Gotówka      Wkład netto        Wartość          Wynik         TWR");
        foreach (var row in history.Series)
            Console.WriteLine($"{row.Date:yyyy-MM-dd} {row.CashPln,13:N2} {row.NetContributionsPln,16:N2} {Amount(row.ValuePln),14} {Amount(row.ProfitPln),14} {Percent(row.CumulativeTwr),11}");
        if (history.Allocation is { } allocation)
        {
            PrintSlices("Instrumenty", allocation.ByInstrument);
            PrintSlices("Waluty notowań i gotówki", allocation.ByCurrency);
            PrintSlices("Klasy aktywów", allocation.ByAssetClass);
        }
        foreach (var warning in history.Warnings) Console.Error.WriteLine(warning);
    }

    private static string Amount(decimal? amount) => amount?.ToString("N2") ?? "—";
    private static string Percent(decimal? fraction) => fraction?.ToString("P2") ?? "—";

    private static void PrintSlices(string label, IReadOnlyList<AllocationSlice> slices)
    {
        Console.WriteLine(label);
        foreach (var slice in slices)
            Console.WriteLine($"  {slice.Label,-24} {slice.ValuePln,14:N2} PLN {Percent(slice.Weight),11}");
    }
}
