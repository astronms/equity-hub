namespace EquityHub.Domain;

public enum Currency { PLN, USD, EUR }
public enum Side { Buy, Sell }
public enum CashKind
{
    Deposit, Withdrawal, Dividend, WithholdingTax, Interest, InterestTax, Commission,
    CurrencyConversion, InternalTransfer, TradeSettlement, Fee, Other
}

public readonly record struct Money(decimal Amount, Currency Currency);
public sealed record BrokerAccount(string Broker, string Number, Currency Currency, string Product = "Standard");
public sealed record CashOperation(string ExternalId, DateTime Time, CashKind Kind, Money Value,
    string? Symbol, string OriginalType, string Comment, string? PositionId = null);

// Prices are quoted in the instrument's currency, not necessarily the account currency.
public sealed record Trade(string PositionId, string Symbol, Side Side, decimal Quantity,
    DateTime Time, decimal Price);
public sealed record ClosedPosition(Trade Opening, Trade Closing, Money? GrossProfit, Money? Commission);
public sealed record PositionSnapshot(Trade Opening, decimal? MarketPrice, Money? GrossProfit, Money? MarketValue = null);
