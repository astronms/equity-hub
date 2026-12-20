using System.Security.Cryptography;
using System.Text.Json;
using EquityHub.Application;
using EquityHub.Domain;
using Microsoft.EntityFrameworkCore;

namespace EquityHub.Infrastructure.Persistence;

public sealed class ImportService(HubContext db, IBrokerReportParser parser) : IImportService
{
    public IReadOnlyList<ImportResult> Import(IEnumerable<ImportFile> files)
    {
        var results = new List<ImportResult>();
        foreach (var file in files)
        {
            using var buffer = file.Content.CanSeek ? null : new MemoryStream();
            if (buffer is not null) file.Content.CopyTo(buffer);
            var stream = buffer ?? file.Content;
            stream.Position = 0;
            var batch = new ImportBatch { FileName = Path.GetFileName(file.FileName),
                FileHash = Convert.ToHexString(SHA256.HashData(stream)), Status = "Imported" };
            stream.Position = 0;
            try
            {
                var report = parser.Parse(stream, batch.FileName, file.Account, file.AsOf);
                batch.AsOf = report.AsOf;
                if (!report.IsValid) results.Add(Reject(batch, report.Issues));
                else results.Add(Store(batch, report, file.Portfolio));
            }
            catch (Exception ex) when (ex is InvalidDataException or FormatException or NotSupportedException
                or CsvHelper.CsvHelperException or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException
                or System.Xml.XmlException or System.IO.FileFormatException)
            {
                results.Add(Reject(batch, [new(batch.FileName, 0, ex.Message)]));
            }
            finally { db.ChangeTracker.Clear(); }
        }
        return results;
    }

    private ImportResult Reject(ImportBatch batch, IReadOnlyList<ImportIssue> issues)
    {
        db.ChangeTracker.Clear();
        return Save(new ImportBatch { FileName = batch.FileName, FileHash = batch.FileHash,
            AsOf = batch.AsOf, Status = "Rejected" }, issues);
    }

    private ImportResult Save(ImportBatch batch, IReadOnlyList<ImportIssue> issues)
    {
        if (issues.Count > 0) batch.Issues = JsonSerializer.Serialize(issues);
        db.Batches.Add(batch);
        db.SaveChanges();
        return new(batch.FileName, batch.Status, batch.Added, batch.Duplicates, issues);
    }

    private ImportResult Store(ImportBatch batch, BrokerReport report, string? portfolio)
    {
        if (report.OpenPositions.Count > 0 && report.AsOf is null)
            throw new InvalidDataException("Brak daty wyceny otwartych pozycji.");
        using var tx = db.Database.BeginTransaction();
        var info = report.Account;
        var account = db.Accounts.Include(x => x.Portfolio).SingleOrDefault(x => x.Broker == info.Broker && x.Number == info.Number);
        if (account is not null && (account.Currency != info.Currency || account.Product != info.Product ||
            portfolio is not null && account.Portfolio.Name != portfolio.Trim()))
            throw new InvalidDataException("Rachunek ma już przypisany inny produkt, portfel lub walutę.");
        if (account is null)
        {
            var name = portfolio?.Trim() ?? info.Product;
            if (name.Length == 0) throw new InvalidDataException("Pusta nazwa portfela.");
            account = new Account { Broker = info.Broker, Number = info.Number, Currency = info.Currency,
                Product = info.Product, Portfolio = db.Portfolios.SingleOrDefault(x => x.Name == name) ?? new Portfolio { Name = name } };
        }
        batch.Account = account;
        // Re-importing an older file can supply categories absent before the history migration.
        if (report.AssetClasses.Count > 0)
        {
            var symbols = report.AssetClasses.Keys.ToArray();
            var known = db.Instruments.Where(x => x.Broker == info.Broker && symbols.Contains(x.Symbol))
                .Select(x => x.Symbol).ToHashSet();
            foreach (var (symbol, category) in report.AssetClasses)
                if (!known.Contains(symbol))
                    db.Instruments.Add(new InstrumentInfo { Broker = info.Broker, Symbol = symbol, AssetClass = category });
        }
        var count = report.CashOperations.Count + report.OpenPositions.Count + report.ClosedPositions.Count;
        if (account.Id != 0 && db.Batches.Any(x => x.AccountId == account.Id && x.Status == "Imported" &&
            x.FileHash == batch.FileHash && x.AsOf == report.AsOf))
        {
            batch.Status = "Duplicate";
            batch.Duplicates = count;
        }
        else
        {
            AddCash(account, batch, report.CashOperations);
            AddLots(account, batch, report);
            batch.Added = count - batch.Duplicates;
        }
        var result = Save(batch, report.Issues);
        if (batch.Added > 0 && report.CashOperations.Any(x => x.Kind == CashKind.InternalTransfer))
            TransferMatcher.Link(db);
        if (batch.Added > 0 || batch.Status == "Imported" && batch.AsOf.HasValue)
            db.PortfolioSnapshots.Where(x => x.Scope.Contains($",{account.Id},")).ExecuteDelete();
        tx.Commit();
        return result;
    }

    private void AddCash(Account account, ImportBatch batch, IReadOnlyList<CashOperation> rows)
    {
        if (rows.Count == 0) return;
        var ids = rows.Select(x => x.ExternalId).ToArray();
        var known = db.CashOperations.AsNoTracking().Where(x => x.AccountId == account.Id && ids.Contains(x.ExternalId))
            .ToDictionary(x => x.ExternalId);
        foreach (var row in rows)
        {
            if (known.TryGetValue(row.ExternalId, out var existing))
            {
                if (existing.Amount != row.Value.Amount || existing.Currency != row.Value.Currency || existing.Time != row.Time ||
                    existing.Kind != row.Kind || existing.PositionId != row.PositionId || existing.Symbol != row.Symbol)
                    throw new InvalidDataException("Sprzeczne dane operacji o tym samym ID.");
                batch.Duplicates++;
                continue;
            }
            var entry = new CashEntry { Account = account, Batch = batch, ExternalId = row.ExternalId,
                Time = row.Time, Kind = row.Kind, Amount = row.Value.Amount, Currency = row.Value.Currency,
                Symbol = row.Symbol, PositionId = row.PositionId, OriginalType = row.OriginalType, Comment = row.Comment };
            known.Add(entry.ExternalId, entry);
            db.CashOperations.Add(entry);
        }
    }

    private void AddLots(Account account, ImportBatch batch, BrokerReport report)
    {
        if (report.OpenPositions.Count > 0)
        {
            var asOf = report.AsOf!.Value;
            var known = db.OpenPositions.AsNoTracking().Where(x => x.AccountId == account.Id && x.AsOf == asOf)
                .ToDictionary(x => x.PositionId);
            foreach (var row in report.OpenPositions)
            {
                var t = row.Opening;
                if (known.TryGetValue(t.PositionId, out var old))
                {
                    if (!SameLot(old, t, row.GrossProfit) || old.MarketValue != row.MarketValue?.Amount || old.MarketPrice != row.MarketPrice)
                        throw new InvalidDataException("Sprzeczne wyceny pozycji z tą samą datą.");
                    batch.Duplicates++;
                    continue;
                }
                var lot = new OpenLot { Account = account, Batch = batch, PositionId = t.PositionId, Symbol = t.Symbol,
                    OpenedAt = t.Time, Side = t.Side, Quantity = t.Quantity, OpenPrice = t.Price, AsOf = asOf,
                    Currency = row.MarketValue?.Currency ?? row.GrossProfit?.Currency ?? account.Currency,
                    MarketPrice = row.MarketPrice, MarketValue = row.MarketValue?.Amount, GrossProfit = row.GrossProfit?.Amount };
                known.Add(t.PositionId, lot);
                db.OpenPositions.Add(lot);
            }
        }
        if (report.ClosedPositions.Count == 0) return;
        var ids = report.ClosedPositions.Select(x => x.Opening.PositionId).ToArray();
        var saved = db.ClosedPositions.AsNoTracking().Where(x => x.AccountId == account.Id && ids.Contains(x.PositionId))
            .ToLookup(x => (x.PositionId, x.ClosedAt));
        // A position can be closed in several fills, even at the same timestamp.
        foreach (var group in report.ClosedPositions.GroupBy(x => (x.Opening.PositionId, x.Closing.Time)))
        {
            var available = saved[group.Key].ToList();
            var part = available.Count;
            foreach (var row in group)
            {
                var t = row.Opening;
                var match = available.FindIndex(x => SameLot(x, t, row.GrossProfit) && x.ClosePrice == row.Closing.Price && x.Commission == row.Commission?.Amount);
                if (match >= 0)
                {
                    available.RemoveAt(match);
                    batch.Duplicates++;
                    continue;
                }
                db.ClosedPositions.Add(new ClosedLot { Account = account, Batch = batch, PositionId = t.PositionId, Symbol = t.Symbol,
                    Side = t.Side, OpenedAt = t.Time, OpenPrice = t.Price, Quantity = t.Quantity, GrossProfit = row.GrossProfit?.Amount,
                    Currency = row.GrossProfit?.Currency ?? row.Commission?.Currency ?? account.Currency,
                    ClosedAt = row.Closing.Time, ClosePrice = row.Closing.Price, Commission = row.Commission?.Amount, Part = ++part });
            }
        }
    }

    private static bool SameLot(Lot lot, Trade opening, Money? profit) => lot.Symbol == opening.Symbol &&
        lot.OpenedAt == opening.Time && lot.OpenPrice == opening.Price && lot.Side == opening.Side &&
        lot.Quantity == opening.Quantity && lot.GrossProfit == profit?.Amount;
}
