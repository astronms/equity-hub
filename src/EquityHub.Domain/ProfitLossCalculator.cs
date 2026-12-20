namespace EquityHub.Domain;

public sealed record ProfitLoss(decimal Value, decimal Total, decimal Realized,
    decimal Unrealized, decimal Other, decimal? ReturnFraction);

public static class ProfitLossCalculator
{
    public static ProfitLoss Calculate(decimal netContributions, decimal cash,
        decimal marketValue, decimal realized, decimal unrealized)
    {
        var value = cash + marketValue;
        var total = value - netContributions;
        var other = total - realized - unrealized;
        return new ProfitLoss(value, total, realized, unrealized, other,
            netContributions > 0m ? total / netContributions : null);
    }
}
