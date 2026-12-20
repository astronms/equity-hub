namespace EquityHub.Domain;

public readonly record struct DailyValuation(DateOnly Date, decimal? Value, decimal ExternalFlow);
public sealed record TwrPoint(DateOnly Date, decimal? CumulativeReturn);

public static class TwrCalculator
{
    public static IReadOnlyList<TwrPoint> Calculate(IEnumerable<DailyValuation> days)
    {
        var points = new List<TwrPoint>();
        DateOnly? previousDate = null;
        decimal? previousClose = 0m;
        decimal? opening = 0m;
        decimal linked = 1m;
        decimal? growth = null;

        foreach (var day in days.OrderBy(day => day.Date))
        {
            if (previousDate == day.Date)
                throw new ArgumentException("Expected one valuation per date.", nameof(days));

            // Link only at the start of a new cash-flow period. A missing close
            // at this boundary makes the entire cumulative chain unknowable.
            if (day.ExternalFlow != 0 && opening.HasValue)
            {
                opening = previousDate.HasValue && day.Date.DayNumber - previousDate.Value.DayNumber > 1
                    ? null : previousClose + day.ExternalFlow;
                linked = growth ?? 1m;
            }

            if (opening < 0 || day.Value < 0 || (opening == 0 && day.Value > 0))
                opening = null;

            // A full withdrawal leaves the earned return intact until reinvestment.
            // Before the first investment there is no return to report.
            if (opening > 0 && day.Value is decimal close)
                growth = linked * (close / opening.Value);

            points.Add(new(day.Date, opening.HasValue && day.Value.HasValue ? growth - 1m : null));
            previousDate = day.Date;
            previousClose = day.Value;
        }
        return points;
    }
}
