namespace SupermarketSystem.Application.Common.Policies;

/// <summary>فحص مدخلات المصاري المشترك: تقريب للفلس قبل فحص "أكبر من صفر"، وتاريخ معقول (مش سنة 1 ولا 9999).</summary>
public static class MoneyInputPolicy
{
    private static readonly DateTime EarliestDate = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static decimal Round(decimal amount) => Math.Round(amount, 3, MidpointRounding.AwayFromZero);

    /// <summary>عمود الكمية بأربع خانات: 0.00004 كانت تنقبل وتنحفظ صفر، وبعدها إلغاء الفاتورة أو إرجاعها بيقسم على صفر (500).</summary>
    public static bool IsStorableQuantity(decimal quantity) => Math.Round(quantity, 4, MidpointRounding.AwayFromZero) > 0;

    /// <summary>
    /// دفعة على فاتورة: لو المبلغ المدفوع هو الباقي مقرّبًا للفلس = بتتسكّر الفاتورة كاملة. تكلفة شراء بكسور (7 × 0.1234 = 0.8638) بلا هيك
    /// بيضل عليها جزء من فلس للأبد: 0.863 بيترك باقي و0.864 "أكبر من الفاتورة".
    /// </summary>
    public static decimal SettleAmount(decimal amount, decimal remaining) => amount == Round(remaining) ? remaining : amount;

    public static bool IsPlausiblePastDate(DateTime valueUtc, DateTime nowUtc) => valueUtc >= EarliestDate && valueUtc <= nowUtc.AddDays(1);

    /// <summary>لحد السنة الجاي (إيجار مدفوع مقدّم). سنة غلط بالطباعة كانت بتخفي المصروف من كل كشوف الربح.</summary>
    public static bool IsPlausibleYear(int year, DateTime nowUtc) => year >= 2000 && year <= nowUtc.Year + 1;
}
