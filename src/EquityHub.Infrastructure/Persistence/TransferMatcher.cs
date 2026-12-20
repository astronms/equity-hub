using EquityHub.Domain;
using Microsoft.EntityFrameworkCore;

namespace EquityHub.Infrastructure.Persistence;

internal static class TransferMatcher
{
    public static void Link(HubContext db)
    {
        var entries = db.CashOperations.AsNoTracking()
            .Where(x => x.Kind == CashKind.InternalTransfer)
            .Select(x => new { x.Id, x.AccountId, x.Account.Broker, x.Time, x.Currency, x.Amount, x.OriginalType })
            .ToList();
        var pairs = new Dictionary<long, long>();
        // XTB records the two legs milliseconds apart. Require a unique match in both directions.
        foreach (var group in entries.GroupBy(x => (x.Broker, x.Currency, Math.Abs(x.Amount), x.OriginalType)))
        {
            var sorted = group.OrderBy(x => x.Time).ToArray();
            for (int i = 0; i < sorted.Length; i++)
            {
                var a = sorted[i];
                for (int j = i + 1; j < sorted.Length && sorted[j].Time - a.Time <= TimeSpan.FromSeconds(1); j++)
                {
                    var b = sorted[j];
                    if (a.AccountId == b.AccountId || a.Amount == b.Amount) continue;
                    if (!pairs.TryAdd(a.Id, b.Id)) pairs[a.Id] = 0;
                    if (!pairs.TryAdd(b.Id, a.Id)) pairs[b.Id] = 0;
                }
            }
        }
        var expected = entries.Where(x => x.Amount < 0 && pairs.TryGetValue(x.Id, out var other) && other != 0 && pairs[other] == x.Id)
            .ToDictionary(x => x.Id, x => pairs[x.Id]);
        // A later file can make a previously unique match ambiguous.
        foreach (var link in db.Transfers)
            if (expected.GetValueOrDefault(link.OutgoingId) == link.IncomingId) expected.Remove(link.OutgoingId);
            else db.Transfers.Remove(link);
        foreach (var (outgoing, incoming) in expected)
            db.Transfers.Add(new Transfer { OutgoingId = outgoing, IncomingId = incoming });
        db.SaveChanges();
    }
}
