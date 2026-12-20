namespace EquityHub.Domain;

public readonly record struct CashMovement(long AccountId, DateOnly Date, CashKind Kind, Money Value,
    long? CounterpartyId = null);

public sealed record PortfolioBalance(IReadOnlyDictionary<Currency, decimal> CashByCurrency,
    decimal CashPln, decimal ContributionsPln, decimal WithdrawalsPln,
    IReadOnlyList<DatedFlow> InvestorFlows, int UnmatchedTransfers)
{
    public decimal NetContributionsPln => ContributionsPln - WithdrawalsPln;
}

public static class PortfolioBalanceCalculator
{
    public static PortfolioBalance Calculate(IEnumerable<CashMovement> movements, IReadOnlySet<long> accounts,
        DateOnly asOf, Func<Money, DateOnly, decimal> toPln)
    {
        var cash = new Dictionary<Currency, decimal>();
        var flows = new List<DatedFlow>();
        decimal contributions = 0, withdrawals = 0;
        int unmatched = 0;
        foreach (var movement in movements)
        {
            if (movement.Date > asOf || !accounts.Contains(movement.AccountId)) continue;
            var currency = movement.Value.Currency;
            cash[currency] = cash.GetValueOrDefault(currency) + movement.Value.Amount;
            if (movement.Kind == CashKind.InternalTransfer)
            {
                if (movement.CounterpartyId is long other && accounts.Contains(other)) continue;
                if (movement.CounterpartyId is null) unmatched++;
            }
            else if (movement.Kind is not (CashKind.Deposit or CashKind.Withdrawal)) continue;

            var amount = toPln(movement.Value, movement.Date);
            if (amount > 0) contributions += amount;
            else withdrawals -= amount;
            // In XIRR a contribution is an outflow from the investor's perspective.
            flows.Add(new(movement.Date, -amount));
        }
        var cashPln = cash.Sum(pair => pair.Value == 0 ? 0 : toPln(new(pair.Value, pair.Key), asOf));
        return new(cash, cashPln, contributions, withdrawals, flows, unmatched);
    }
}
