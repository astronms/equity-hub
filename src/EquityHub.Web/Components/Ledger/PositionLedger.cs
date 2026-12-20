using EquityHub.Domain;
using EquityHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EquityHub.Web.Components.Ledger;

internal sealed record PositionLedger(List<OpenLot> Open, List<ClosedLot> Closed, bool Adjusted)
{
    public static async Task<PositionLedger> LoadAsync(HubContext db, string? portfolio)
    {
        // A report with no open rows still supersedes the previous snapshot.
        var latest = db.Batches.Where(x => x.Status == "Imported" && x.AccountId != null && x.AsOf != null)
            .GroupBy(x => x.AccountId!.Value)
            .Select(g => new { AccountId = g.Key, AsOf = g.Max(x => x.AsOf!.Value) });
        var open = await db.OpenPositions.AsNoTrackingWithIdentityResolution().Include(x => x.Account)
            .Where(x => portfolio == null || x.Account.Portfolio.Name == portfolio)
            .Join(latest, x => new { x.AccountId, x.AsOf }, x => x, (lot, snapshot) => lot)
            .ToListAsync();
        var closed = await db.ClosedPositions.AsNoTrackingWithIdentityResolution().Include(x => x.Account)
            .Where(x => portfolio == null || x.Account.Portfolio.Name == portfolio)
            .OrderBy(x => x.Id).ToListAsync();

        // A separate closed-positions export can contain fills after the last valuation.
        // Midnight denotes a date-only report, covering all trades that day.
        var adjusted = false;
        if (open.Count != 0 && closed.Count != 0)
        {
            var sales = closed.ToLookup(x => (x.AccountId, x.PositionId, x.Symbol, x.OpenedAt));
            open.RemoveAll(lot =>
            {
                var sold = sales[(lot.AccountId, lot.PositionId, lot.Symbol, lot.OpenedAt)]
                    .Where(x => lot.AsOf.TimeOfDay == TimeSpan.Zero ? x.ClosedAt.Date > lot.AsOf : x.ClosedAt > lot.AsOf)
                    .Sum(x => x.Quantity);
                if (sold == 0) return false;
                adjusted = true;
                lot.Quantity -= sold;
                lot.MarketValue = lot.GrossProfit = null;
                return lot.Quantity <= 0;
            });
        }
        return new(open, closed, adjusted);
    }

    public IEnumerable<Execution> Executions()
    {
        // One opening can be represented by the remaining position and several closed parts.
        foreach (var group in Open.Cast<Lot>().Concat(Closed).GroupBy(x => new
                 { x.AccountId, x.PositionId, x.Symbol, x.OpenedAt, x.OpenPrice, x.Side }))
            yield return new(group.First(), group.Sum(x => x.Quantity), group.Count(), null);
        foreach (var lot in Closed)
            yield return new(lot, lot.Quantity, 1, lot);
    }
}

internal sealed record Execution(Lot Lot, decimal Quantity, int Parts, ClosedLot? Closing)
{
    public DateTime Time => Closing?.ClosedAt ?? Lot.OpenedAt;
    public decimal Price => Closing?.ClosePrice ?? Lot.OpenPrice;
    public bool IsBuy => (Lot.Side == Side.Buy) == (Closing is null);
}
