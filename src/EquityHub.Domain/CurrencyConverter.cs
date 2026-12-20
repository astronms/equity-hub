namespace EquityHub.Domain;

public static class CurrencyConverter
{
    public static decimal ToPln(Money money, decimal rate)
    {
        if (money.Currency == Currency.PLN) return money.Amount;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate);
        return money.Amount * rate;
    }
}
