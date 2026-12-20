namespace EquityHub.Infrastructure.Persistence;

public sealed class InstrumentInfo
{
    public required string Broker { get; set; }
    public required string Symbol { get; set; }
    public required string AssetClass { get; set; }
}

public sealed class PortfolioSnapshot
{
    // Delimit both ends so an import for account 2 cannot invalidate account 12.
    public required string Scope { get; set; }
    public DateOnly Date { get; set; }
    public decimal CashPln { get; set; }
    public decimal? MarketPln { get; set; }
    public decimal ExternalFlowPln { get; set; }
    public decimal NetContributionsPln { get; set; }
    public decimal? CumulativeTwr { get; set; }
}
