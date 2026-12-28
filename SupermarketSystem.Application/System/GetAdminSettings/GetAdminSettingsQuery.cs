using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Costing;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Inventory.RecordComplimentaryIssue;

namespace SupermarketSystem.Application.System.GetAdminSettings;

public enum AdminSettingDataType
{
    Boolean = 1,
    Decimal = 2,
    String = 3
}

public sealed record AdminSettingDto(string Key, string Label, string Value, AdminSettingDataType DataType);

public sealed record GetAdminSettingsResponse(IReadOnlyList<AdminSettingDto> Settings);

/// <summary>
/// طول العملية اليومية الحسّاسة (إلغاء بيع، إرجاع، خصم يدوي، ضيافة...)
/// قابلة للتشغيل/الإيقاف من صفحة إعدادات واحدة بدل تعديل مباشر بقاعدة
/// البيانات. القائمة هون *محدودة عمدًا* (whitelist صريحة) - أسرار زي
/// مفاتيح Gemini/Claude/Telegram Bot Token متعمَّد استبعادها من هالصفحة،
/// لأنها تحتاج تعامل مختلف (إخفاء/Masking) لا نص عادي بالواجهة.
/// </summary>
public sealed class GetAdminSettingsHandler
{
    // (المفتاح، تسمية عربية للواجهة، نوع القيمة) - كل إعداد الصفحة هاي بتديره.
    internal static readonly (string Key, string Label, AdminSettingDataType DataType)[] ManagedSettings =
    {
        (BackupSettingsKeys.StorageDirectory, "مجلد النسخ الاحتياطي (مسار كامل على جهاز SQL Server، مثلًا D:\\Backups) - فاضي = مجلد SQL Server الافتراضي", AdminSettingDataType.String),
        (BackupSettingsKeys.SecondaryDirectory, "مجلد النسخة الاحتياطية الثانية (فلاشة/Drive/مشاركة شبكة، مكان غير الهارد الأصلي) - فاضي = بلا نسخة ثانية", AdminSettingDataType.String),
        (BackupSettingsKeys.RetentionCount, "عدد النسخ الاحتياطية المحفوظة قبل حذف الأقدم (0 = بلا حذف تلقائي)", AdminSettingDataType.Decimal),
        (PosPolicyKeys.AllowVoidSale, "السماح بإلغاء فاتورة بيع مكتملة", AdminSettingDataType.Boolean),
        (PosPolicyKeys.AllowReturn, "السماح بمعالجة إرجاع من زبون", AdminSettingDataType.Boolean),
        (PosPolicyKeys.AllowCrossMethodRefund, "السماح بالاسترجاع بطريقة دفع مختلفة عن الأصلية", AdminSettingDataType.Boolean),
        (PosPolicyKeys.AllowManualDiscount, "السماح بخصم يدوي عند البيع", AdminSettingDataType.Boolean),
        (PosPolicyKeys.MaxManualDiscountPercentage, "أقصى نسبة خصم يدوي مسموحة (%) - 0 يعطّل الخصم اليدوي كليًا", AdminSettingDataType.Decimal),
        (PosPolicyKeys.AllowPaymentReversal, "السماح بعكس دفعة مكتملة", AdminSettingDataType.Boolean),
        (PosPolicyKeys.HighValueReturnThreshold, "حد قيمة الإرجاع المرتفعة - يُعلَّم للمراجعة فوقه (0 = تعطيل)", AdminSettingDataType.Decimal),
        (CostingSettingsKeys.EstimatedMarginPercent, "هامش الربح التقديري (%) للصنف اللي ما إله تكلفة شراء معروفة: التكلفة = سعر البيع × (1 − الهامش). الافتراضي 15 (من 0 إلى 90) - 0 = تعطيل (الصنف بيتستبعد من الربح). بيتجمّد بالبيعة وقت البيع", AdminSettingDataType.Decimal),
        (Common.Notifications.AlertDigestSettingsKeys.DigestIntervalMinutes, "تلغرام: كل كم دقيقة بيوصلك ملخّص التنبيهات غير الخطيرة (0 = كل تنبيه لحاله فورًا). الخطير بيوصل فورًا دايمًا. الافتراضي 30", AdminSettingDataType.Decimal),
        (Common.Notifications.AlertDigestSettingsKeys.CriticalReminderMinutes, "تلغرام: بعد كم دقيقة بنذكّرك بتنبيه خطير ما انقرأ، مرة وحدة لكل تنبيه (0 = بلا تذكير). الافتراضي 60", AdminSettingDataType.Decimal),
        (CashManagement.CompleteCashClosing.CashClosingSettingsKeys.RecountWarningAmount, "تقفيل الصندوق: فرق (دينار) لو وصله الكاشير بنطلب منه يعيد العدّ مرة وحدة، بلا ما نقوله الفرق (0 = تعطيل). الافتراضي 20", AdminSettingDataType.Decimal),
        (InventorySettingsKeys.StocktakeSurplusCriticalValue, "قيمة فائض الجرد (دينار، بالتكلفة) اللي فوقها التنبيه بيصير \"خطير\" - أي فائض أقل بينبّه كـ\"مهم\" (0 = ما بيصعّد أبدًا). الافتراضي 100", AdminSettingDataType.Decimal),
        (Sales.AtCostWithdrawal.EmployeeSaleSettingsKeys.MarkupPercent, "البيع للموظف: نسبة (%) بتنزاد على سعر التكلفة (0 = بالتكلفة بالضبط، لحد 100)", AdminSettingDataType.Decimal),
        (InventorySettingsKeys.AllowNegativeStock, "السماح بالبيع رغم نقص المخزون بالنظام", AdminSettingDataType.Boolean),
        (ComplimentarySettingsKeys.DailyReviewThresholdQuantity, "الحد اليومي لكمية الضيافة قبل التعليم للمراجعة", AdminSettingDataType.Decimal),
        // معرَّف بـInfrastructure.Services.PendingReviewSettingsKeys - Application
        // ما بيقدر يعتمد على Infrastructure (اتجاه الاعتمادية)، فالمفتاح
        // مكرَّر هون كنص صريح عمدًا، لا استيراد.
        ("PendingReview.EscalationThresholdDays", "عدد الأيام قبل تصعيد عنصر بانتظار المراجعة", AdminSettingDataType.Decimal),
        (PurchasingPolicyKeys.PriceIncreaseWarningThresholdPercent, "نسبة ارتفاع سعر الشراء (%) قبل التعليم للمراجعة (مقارنة بمتوسط آخر 5 عمليات شراء)", AdminSettingDataType.Decimal),
        (OrderingPolicyKeys.Enabled, "استقبال طلبات تطبيق الزبائن مفعَّل", AdminSettingDataType.Boolean),
        (OrderingPolicyKeys.UnansweredAlertMinutes, "بعد كم دقيقة بيوصلك تنبيه خطير على طلب زبون ما حدا قبله ولا رفضه (0 = تعطيل). الافتراضي 5", AdminSettingDataType.Decimal),
        (OrderingPolicyKeys.MinimumOrderAmount, "أقل مبلغ إجمالي مسموح للطلب (0 = بلا حد أدنى)", AdminSettingDataType.Decimal),
        (OrderingPolicyKeys.LoyaltyEnabled, "إظهار وتفعيل نقاط الولاء بتطبيق الزبائن", AdminSettingDataType.Boolean),
        (OrderingPolicyKeys.LoyaltyPointsPerCurrencyUnit, "عدد نقاط الولاء لكل دينار من قيمة الطلب المكتمل (0 = بلا اكتساب)", AdminSettingDataType.Decimal),
        (OrderingPolicyKeys.VisibilityHighPriceThreshold, "الحد الفاصل الأعلى للسعر (دينار) لقاعدة إخفاء المخزون القليل بتطبيق الزبائن", AdminSettingDataType.Decimal),
        (OrderingPolicyKeys.VisibilityLowPriceThreshold, "الحد الفاصل الأدنى للسعر (دينار) لقاعدة إخفاء المخزون القليل بتطبيق الزبائن", AdminSettingDataType.Decimal),
        (OrderingPolicyKeys.MinVisibleStockHighPrice, "أقل كمية مخزون لإظهار منتج سعره أعلى من الحد الفاصل الأعلى", AdminSettingDataType.Decimal),
        (OrderingPolicyKeys.MinVisibleStockMidPrice, "أقل كمية مخزون لإظهار منتج سعره بين الحدّين", AdminSettingDataType.Decimal),
        (OrderingPolicyKeys.MinVisibleStockLowPrice, "أقل كمية مخزون لإظهار منتج سعره أقل من الحد الفاصل الأدنى", AdminSettingDataType.Decimal),
        (TelegramSettingsKeys.BotUsername, "اسم مستخدم بوت تلغرام (بدون @، للرابط العلني)", AdminSettingDataType.String),
        (StoreBrandingKeys.StoreName, "اسم المحل (يُطبع بأعلى فاتورة الكاشير)", AdminSettingDataType.String),
        (OrderingPolicyKeys.DailyOrderCountAlertThreshold, "عدد طلبات نفس الزبون باليوم قبل تنبيهك (إساءة استخدام محتملة)", AdminSettingDataType.Decimal),
        (PaymentSettingsKeys.UsdToJodExchangeRate, "سعر تحويل الدولار إلى الدينار الأردني (يُستخدم بكبسات الفكة بالكاشير)", AdminSettingDataType.Decimal),
        (Partners.PartnerVerificationSettingsKeys.TelegramOtpEnabled, "سحب شريك من الكاشير: السماح بالتحقق بكود على تلغرام الشريك (يوزر وكلمة السر دايمًا شغّالين)", AdminSettingDataType.Boolean),
        (Partners.PartnerVerificationSettingsKeys.BarcodeEnabled, "سحب شريك من الكاشير: السماح بالتحقق بباركود الشريك الشخصي (بينصدر من صفحة الشركاء)", AdminSettingDataType.Boolean),
        (ClientVersionSettingsKeys.CashierMinimumVersion, "أقل نسخة مقبولة من تطبيق الكاشير (مثلًا 1.2.0) - نسخة أقدم بتشوف رسالة \"حدّث البرنامج\" بدل ما بيعاتها تعلق. فاضي = بلا فحص", AdminSettingDataType.String)
    };

    // إعدادات إلها قيمة افتراضية بالكود (مفيش صف بالجدول لحد ما ينحفظ) - الصفحة لازم تعرض القيمة الفعّالة مش خانة فاضية.
    private static readonly Dictionary<string, string> DefaultValues = new()
    {
        [Sales.AtCostWithdrawal.EmployeeSaleSettingsKeys.MarkupPercent] = "0",
        [Common.Notifications.AlertDigestSettingsKeys.DigestIntervalMinutes] = Common.Notifications.AlertDigestSettingsKeys.DefaultDigestIntervalMinutes.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
        [Common.Notifications.AlertDigestSettingsKeys.CriticalReminderMinutes] = Common.Notifications.AlertDigestSettingsKeys.DefaultCriticalReminderMinutes.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
        [CashManagement.CompleteCashClosing.CashClosingSettingsKeys.RecountWarningAmount] = CashManagement.CompleteCashClosing.CashClosingSettingsKeys.DefaultRecountWarningAmount.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
        [OrderingPolicyKeys.UnansweredAlertMinutes] = OrderingPolicyKeys.DefaultUnansweredAlertMinutes.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
        [InventorySettingsKeys.StocktakeSurplusCriticalValue] = InventorySettingsKeys.DefaultStocktakeSurplusCriticalValue.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
        [CostingSettingsKeys.EstimatedMarginPercent] = CostingSettingsKeys.DefaultEstimatedMarginPercent.ToString(global::System.Globalization.CultureInfo.InvariantCulture)
    };

    private readonly IApplicationDbContext _context;

    public GetAdminSettingsHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<GetAdminSettingsResponse> HandleAsync(CancellationToken cancellationToken)
    {
        var keys = ManagedSettings.Select(m => m.Key).ToList();

        var values = await _context.SystemSettings.AsNoTracking()
            .Where(s => keys.Contains(s.Key))
            .Select(s => new { s.Key, s.Value })
            .ToDictionaryAsync(s => s.Key, s => s.Value, cancellationToken);

        var settings = ManagedSettings
            .Select(m => new AdminSettingDto(m.Key, m.Label, values.GetValueOrDefault(m.Key, DefaultValues.GetValueOrDefault(m.Key, string.Empty)), m.DataType))
            .ToList();

        return new GetAdminSettingsResponse(settings);
    }
}
