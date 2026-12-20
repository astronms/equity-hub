using EquityHub.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace EquityHub.Infrastructure.Persistence;

public sealed class HubContext(DbContextOptions<HubContext> options) : DbContext(options)
{
    public DbSet<Portfolio> Portfolios => Set<Portfolio>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<ImportBatch> Batches => Set<ImportBatch>();
    public DbSet<CashEntry> CashOperations => Set<CashEntry>();
    public DbSet<OpenLot> OpenPositions => Set<OpenLot>();
    public DbSet<ClosedLot> ClosedPositions => Set<ClosedLot>();
    public DbSet<Transfer> Transfers => Set<Transfer>();
    public DbSet<InstrumentInfo> Instruments => Set<InstrumentInfo>();
    public DbSet<PortfolioSnapshot> PortfolioSnapshots => Set<PortfolioSnapshot>();
    public DbSet<PortfolioTarget> PortfolioTargets => Set<PortfolioTarget>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<PortfolioTarget>().HasKey(x => new { x.PortfolioId, x.Symbol });
        model.Entity<PortfolioTarget>().HasOne<Portfolio>().WithMany().HasForeignKey(x => x.PortfolioId);
        model.Entity<InstrumentInfo>().HasKey(x => new { x.Broker, x.Symbol });
        model.Entity<PortfolioSnapshot>().HasKey(x => new { x.Scope, x.Date });
        model.Entity<Portfolio>().HasIndex(x => x.Name).IsUnique();
        model.Entity<Account>().HasIndex(x => new { x.Broker, x.Number }).IsUnique();
        model.Entity<ImportBatch>().HasIndex(x => new { x.AccountId, x.FileHash, x.AsOf, x.Status });
        model.Entity<CashEntry>().HasIndex(x => new { x.AccountId, x.ExternalId }).IsUnique();
        model.Entity<CashEntry>().HasIndex(x => new { x.AccountId, x.PositionId });
        model.Entity<CashEntry>().HasIndex(x => new { x.Kind, x.Time });
        model.Entity<OpenLot>().HasIndex(x => new { x.AccountId, x.AsOf, x.PositionId }).IsUnique();
        model.Entity<ClosedLot>().HasIndex(x => new { x.AccountId, x.PositionId, x.ClosedAt, x.Part }).IsUnique();
        model.Entity<Transfer>().HasOne<CashEntry>().WithOne().HasForeignKey<Transfer>(x => x.OutgoingId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Transfer>().HasOne<CashEntry>().WithOne().HasForeignKey<Transfer>(x => x.IncomingId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class HubDesignFactory : IDesignTimeDbContextFactory<HubContext>
{
    public HubContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<HubContext>()
        .UseSqlite("Data Source=equity-hub.db").Options);
}

public sealed class Portfolio
{
    public long Id { get; set; }
    public required string Name { get; set; }
    public Currency BaseCurrency { get; set; } = Currency.PLN;
}

public sealed class Account
{
    public long Id { get; set; }
    public required string Broker { get; set; }
    public required string Number { get; set; }
    public required string Product { get; set; }
    public Currency Currency { get; set; }
    public long PortfolioId { get; set; }
    public required Portfolio Portfolio { get; set; }
}

public sealed class ImportBatch
{
    public long Id { get; set; }
    public long? AccountId { get; set; }
    public Account? Account { get; set; }
    public required string FileName { get; set; }
    public required string FileHash { get; set; }
    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;
    public DateTime? AsOf { get; set; }
    public required string Status { get; set; }
    public int Added { get; set; }
    public int Duplicates { get; set; }
    public string? Issues { get; set; }
}

public abstract class ImportedRow
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public required Account Account { get; set; }
    public long BatchId { get; set; }
    public required ImportBatch Batch { get; set; }
    public required Currency Currency { get; set; }
}

public sealed class CashEntry : ImportedRow
{
    public required string ExternalId { get; set; }
    public DateTime Time { get; set; }
    public CashKind Kind { get; set; }
    public decimal Amount { get; set; }
    public string? Symbol { get; set; }
    public string? PositionId { get; set; }
    public required string OriginalType { get; set; }
    public required string Comment { get; set; }
}

public abstract class Lot : ImportedRow
{
    public required string PositionId { get; set; }
    public required string Symbol { get; set; }
    public Side Side { get; set; }
    public decimal Quantity { get; set; }
    public DateTime OpenedAt { get; set; }
    public decimal OpenPrice { get; set; }
    public decimal? GrossProfit { get; set; }
}

public sealed class OpenLot : Lot
{
    public DateTime AsOf { get; set; }
    public decimal? MarketPrice { get; set; }
    public decimal? MarketValue { get; set; }
}

public sealed class ClosedLot : Lot
{
    public DateTime ClosedAt { get; set; }
    public decimal ClosePrice { get; set; }
    public decimal? Commission { get; set; }
    public int Part { get; set; }
}

public sealed class Transfer
{
    public long Id { get; set; }
    public long OutgoingId { get; set; }
    public long IncomingId { get; set; }
}
