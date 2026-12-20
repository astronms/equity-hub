using System.Globalization;
using EquityHub.Domain;
using EquityHub.Infrastructure.Persistence;

namespace EquityHub.Web.Components.Ledger;

public sealed record LedgerColumn<T>(string Label, Func<T, IComparable?> Key, bool Numeric = false);

internal static class LedgerText
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    public static string Number(decimal? value) => value?.ToString("#,0.############################", Polish) ?? "—";
    public static string Amount(decimal? value, Currency currency) => value is null
        ? "—" : $"{value.Value.ToString("#,0.00##########################", Polish)} {currency}";
    public static string Tone(decimal? value) => value switch { > 0 => "positive", < 0 => "negative", _ => "" };
    public static string Day(DateTime time) => time.ToString("dd.MM.yyyy", Polish);
    public static string Clock(DateTime time) => time.ToString("HH:mm:ss", Polish);
    public static string Stamp(DateTime time) => time.TimeOfDay == TimeSpan.Zero ? Day(time) : $"{Day(time)} {Clock(time)}";
    public static bool Contains(string? value, string query) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
    public static bool MatchesLot(Lot lot, string query) => Contains(lot.Symbol, query) || Contains(lot.PositionId, query);
    public static string Direction(Lot lot) => lot.Side == Side.Buy ? "Długa" : "Krótka";
}
