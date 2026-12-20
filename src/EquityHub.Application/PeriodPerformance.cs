using EquityHub.Domain;

namespace EquityHub.Application;

public sealed record PeriodPerformance(decimal? OpeningPln, decimal? ClosingPln, decimal NetFlowPln,
    decimal? ProfitPln, decimal? Twr, decimal? Xirr, IReadOnlyList<HistoryPoint> Series)
{
    public decimal? ReturnOnCapital => OpeningPln + NetFlowPln > 0 ? ProfitPln / (OpeningPln + NetFlowPln) : null;

    // Both dates are inclusive. Start with the previous close; never treat an unknown mark as zero.
    public static PeriodPerformance Calculate(IReadOnlyList<HistoryPoint> history, DateOnly from, DateOnly to)
    {
        if (from > to || history.Count == 0 || from < history[0].Date || to > history[^1].Date)
            throw new ArgumentOutOfRangeException(nameof(from));
        int first = from.DayNumber - history[0].Date.DayNumber;
        int count = to.DayNumber - from.DayNumber + 1;
        decimal? opening = first == 0 ? 0m : history[first - 1].ValuePln;
        var points = new HistoryPoint[count];
        var valuations = new DailyValuation[count];
        var flows = new List<DatedFlow>();
        decimal netFlow = 0;
        if (opening is > 0) flows.Add(new(from.AddDays(-1), -opening.Value));
        for (int i = 0; i < count; i++)
        {
            var day = history[first + i];
            netFlow += day.ExternalFlowPln;
            if (day.ExternalFlowPln != 0) flows.Add(new(day.Date, -day.ExternalFlowPln));
            valuations[i] = new(day.Date, day.ValuePln, day.ExternalFlowPln + (i == 0 ? opening ?? 0 : 0));
            points[i] = day with { NetContributionsPln = (opening ?? 0) + netFlow, CumulativeTwr = null };
        }
        var close = points[^1].ValuePln;
        decimal? xirr = null;
        if (opening is >= 0)
        {
            var returns = TwrCalculator.Calculate(valuations);
            for (int i = 0; i < count; i++) points[i] = points[i] with { CumulativeTwr = returns[i].CumulativeReturn };
            if (close.HasValue)
            {
                flows.Add(new(to, close.Value));
                xirr = XirrCalculator.Calculate(flows);
            }
        }
        return new(opening, close, netFlow, close - opening - netFlow, points[^1].CumulativeTwr, xirr, points);
    }
}
