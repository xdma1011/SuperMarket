using SupermarketSystem.CashierApp.Services;

namespace SupermarketSystem.CashierHeadlessTests;

public sealed class MoneyInputTests
{
    [Theory]
    [InlineData("150,500", 150.5)]
    [InlineData("150.500", 150.5)]
    [InlineData("150٫5", 150.5)]
    [InlineData(" 20 ", 20)]
    public void الفاصلة_فاصلة_عشرية_مش_فاصلة_آلاف(string text, double expected)
    {
        Assert.True(MoneyInput.TryParse(text, out var value));
        Assert.Equal((decimal)expected, value);
    }

    [Theory]
    [InlineData("1,500.250")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(null)]
    public void الملتبس_والغلط_مرفوض(string? text) => Assert.False(MoneyInput.TryParse(text, out _));

    [Fact]
    public void توزيع_المرتجع_على_طرق_الدفع()
    {
        Guid cash = Guid.NewGuid(), visa = Guid.NewGuid();
        var paid = new[] { new RefundableMethodDto(visa, "Visa", 99m), new RefundableMethodDto(cash, "Cash", 1m) };

        // المختارة أول لحد المدفوع فيها، والباقي على التانية.
        Assert.Equal(new[] { (cash, 1m), (visa, 49m) }, RefundSplitter.Split(50m, cash, paid));
        Assert.Equal(new[] { (visa, 50m) }, RefundSplitter.Split(50m, visa, paid));
        // بالدين (المدفوع ما بيغطي) أو سيرفر قديم = زي ما هو، والسيرفر بيقرر.
        Assert.Equal(new[] { (cash, 150m) }, RefundSplitter.Split(150m, cash, paid));
        Assert.Equal(new[] { (cash, 5m) }, RefundSplitter.Split(5m, cash, null));
        Assert.Empty(RefundSplitter.Split(0m, cash, Array.Empty<RefundableMethodDto>()));
    }
}
