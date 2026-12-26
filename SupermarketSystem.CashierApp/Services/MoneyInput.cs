using System.Globalization;

namespace SupermarketSystem.CashierApp.Services;

/// <summary>
/// قراءة مبلغ أو كمية كتبها الكاشير: الفاصلة (, أو ٫) فاصلة عشرية زي النقطة - "150,500" = 150.500، مش 150500
/// (NumberStyles.Number كان بيعتبرها فاصلة آلاف وبيكبّر المبلغ ألف مرة). "1,500.250" مرفوضة بدل ما نخمّن.
/// </summary>
public static class MoneyInput
{
    private const NumberStyles Style =
        NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

    public static bool TryParse(string? text, out decimal value) =>
        decimal.TryParse(text?.Replace(',', '.').Replace('٫', '.'), Style, CultureInfo.InvariantCulture, out value);
}
