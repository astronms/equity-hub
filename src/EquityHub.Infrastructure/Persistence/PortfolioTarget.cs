namespace EquityHub.Infrastructure.Persistence;

public sealed class PortfolioTarget
{
    public long PortfolioId { get; set; }
    public required string Symbol { get; set; }
    public decimal TargetPercent { get; set; }
}
