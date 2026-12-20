using EquityHub.Domain;
using Xunit;

namespace EquityHub.Domain.Tests;

public sealed class CurrencyConverterTests
{
    [Fact]
    public void PlnAmountsAreNeverConvertedTwice() =>
        Assert.Equal(123.456m, CurrencyConverter.ToPln(new Money(123.456m, Currency.PLN), 4.12m));

    [Fact]
    public void ForeignFlowsKeepTheirSignAndFractionalGrosze()
    {
        Assert.Equal(-0.499875m, CurrencyConverter.ToPln(new Money(-0.125m, Currency.USD), 3.999m));
        Assert.Equal(42.34567890123456789m, CurrencyConverter.ToPln(new Money(10m, Currency.EUR), 4.234567890123456789m));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveRatesCannotValueForeignMoney(int rate) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CurrencyConverter.ToPln(new Money(1m, Currency.USD), rate));
}
