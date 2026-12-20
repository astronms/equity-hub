using EquityHub.Domain;
using Xunit;

namespace EquityHub.Domain.Tests;

public sealed class PortfolioBalanceCalculatorTests
{
    private static readonly DateOnly Today = new(2026, 1, 5);

    [Theory]
    [InlineData(true, true, 100, 0, 10, 1)]
    [InlineData(true, false, 100, 90, 10, 2)]
    [InlineData(false, true, 90, 0, 0, 1)]
    public void TransferCrossingSelectionIsAnExternalFlow(bool standard, bool retirement,
        int deposits, int withdrawals, int cash, int flowCount)
    {
        var accounts = new HashSet<long>();
        if (standard) accounts.Add(1);
        if (retirement) accounts.Add(2);
        var balance = PortfolioBalanceCalculator.Calculate([
            new(1, Today, CashKind.Deposit, new(100, Currency.PLN)),
            new(1, Today, CashKind.InternalTransfer, new(-90, Currency.PLN), 2),
            new(2, Today, CashKind.InternalTransfer, new(90, Currency.PLN), 1),
            new(2, Today, CashKind.TradeSettlement, new(-90, Currency.PLN))
        ], accounts, Today, (money, _) => money.Amount);
        Assert.Equal(deposits, balance.ContributionsPln);
        Assert.Equal(withdrawals, balance.WithdrawalsPln);
        Assert.Equal(cash, balance.CashPln);
        Assert.Equal(flowCount, balance.InvestorFlows.Count);
        Assert.Equal(-balance.NetContributionsPln, balance.InvestorFlows.Sum(x => x.Amount));
    }

    [Fact]
    public void UsesHistoricalRatesForExternalFlowsAndClosingRatesForCash()
    {
        var yesterday = Today.AddDays(-1);
        var result = PortfolioBalanceCalculator.Calculate([
            new(1, yesterday, CashKind.Deposit, new(50, Currency.USD)),
            new(1, Today, CashKind.Withdrawal, new(-10, Currency.USD)),
            new(1, Today, CashKind.Dividend, new(2, Currency.USD)),
            new(1, Today, CashKind.WithholdingTax, new(-0.3m, Currency.USD)),
            new(1, Today, CashKind.Commission, new(-1, Currency.PLN)),
            new(1, Today.AddDays(1), CashKind.Deposit, new(100, Currency.PLN))
        ], new HashSet<long> { 1 }, Today, (m, d) => m.Amount * (m.Currency == Currency.PLN ? 1 : d == yesterday ? 4 : 5));
        Assert.Equal(150m, result.NetContributionsPln);
        Assert.Equal(207.5m, result.CashPln);
        Assert.Equal(41.7m, result.CashByCurrency[Currency.USD]);
        Assert.Equal(new[] { new DatedFlow(yesterday, -200), new DatedFlow(Today, 50) }, result.InvestorFlows);
    }
}
