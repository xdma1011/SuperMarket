using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Common.Time;
using SupermarketSystem.Domain.CashManagement;
using SupermarketSystem.Domain.Common;
using SupermarketSystem.Domain.Identity;
using SupermarketSystem.Domain.Payments;

namespace SupermarketSystem.Application.CashManagement.CompleteCashClosing;

// المبلغ المعدود فعليًا (يدويًا من الكاشير/المدير) لطريقة دفع معيّنة —
// عادةً هذا بيكون بس لـ"Cash" (العدّ الفعلي للدرج). باقي طرق الدفع
// (فيزا، CliQ) بتُترك بلا عدّ لحد ما يصير تكامل فعلي مع كشف البنك
// أو جهاز الدفع (§16.15 بالتصميم المعتمد) — مش خطأ ولا نقص، قرار مقصود.
public sealed record CompleteCashClosingCountDto(Guid PaymentMethodId, decimal CountedAmount);

public sealed record CompleteCashClosingCommand(
    Guid BranchId,
    // اليوم التجاري اللي هذا التقفيل بيغطيه — يُحدَّد صراحة من المستخدم،
    // ما يُشتق من وقت التقفيل نفسه (نفس مبدأ BusinessDate بـCashClosing،
    // شفناه سابقًا بإصلاح unique index).
    DateOnly BusinessDate,
    // إجمالي الكاش المعدود فعليًا بالدرج وقت التقفيل.
    decimal CountedCash,
    // عدّ اختياري لأي طريقة دفع تانية (فارغة = ما تم عدّها، طبيعي لفيزا/CliQ).
    IReadOnlyList<CompleteCashClosingCountDto> CountedDetails,
    // رقم الوردية ضمن نفس اليوم التجاري. null = الوردية الجاية تلقائيًا (أول تقفيل باليوم 1، بعده 2...) -
    // هيك بيبعت تطبيق الكاشير، فالكاشير بيقدر يقفّل أكتر من مرة باليوم (ظرف طارئ، تسليم وردية).
    // لوحة الإدارة بتبعت رقم صريح. راجع تعليق CashClosing.ShiftNumber بالـDomain - القيد الفريد الفعلي
    // (BranchId, BusinessDate, ShiftNumber)، لا (BranchId, BusinessDate) وحدها.
    int? ShiftNumber = null,
    // بيعات كانت لسه بطابور الكاشير (ما وصلت للسيرفر) لحظة التقفيل - عدد وقيمة (بند 23). الكاشير بيحاول يبعت الطابور
    // قبل التقفيل، فهاد اللي ضل عالق فعلًا. معلومة للتفسير بس: بتنحفظ مع التقفيل وبتنذكر بتنبيه العجز/الزيادة عشان
    // الفرق ما يبين اتهام لكاشير بريء. 0 = ما في (لوحة الإدارة، أو نسخة كاشير قديمة).
    int PendingSalesCount = 0,
    decimal PendingSalesAmount = 0m,
    // مفتاح المحاولة (§3.2): بيصير هو نفسه رقم التقفيل (Id)، فإعادة الإرسال بعد انقطاع بترجّع نفس التقفيل بدل ما تفتح وردية وهمية.
    Guid? ClientRequestId = null,
    // العدّ بالفئات زي ما كتبه الكاشير (اختياري): بيوصل لصاحب المحل بالتنبيه عشان يطابقه وقت الاستلام. ما بيتخزّن.
    CashBreakdownDto? Breakdown = null,
    // أول محاولة من الكاشير: لو الفرق كبير، ما بنحفظ وبنطلب يعيد العدّ (CashClosing.RecountNeeded). المحاولة التانية بتتبعت بلاها وبتنحفظ
    // مهما كان الفرق (§1.6). اللي ما بيبعتها (لوحة الإدارة، نسخة قديمة) سلوكه ما بيتغيّر.
    bool WarnOnLargeDifference = false);

public sealed record CashDenominationDto(decimal Value, int Count);

/// <summary>ورق بالفئة والعدد، والفراطة وأكياس الفراطة كمبلغ بالدينار.</summary>
public sealed record CashBreakdownDto(IReadOnlyList<CashDenominationDto> Notes, decimal Coins, decimal CoinBags)
{
    public decimal Total => Notes.Sum(n => n.Value * n.Count) + Coins + CoinBags;

    public string Describe() => string.Join("، ", Notes.Where(n => n.Count > 0).OrderByDescending(n => n.Value)
        .Select(n => $"{n.Value.ToString("0.###", global::System.Globalization.CultureInfo.InvariantCulture)}×{n.Count}")
        .Concat(Coins > 0 ? [$"فراطة {Coins:0.000}"] : [])
        .Concat(CoinBags > 0 ? [$"أكياس فراطة {CoinBags:0.000}"] : []));
}

public sealed record CompleteCashClosingDetailResponseDto(
    Guid PaymentMethodId,
    string PaymentMethodName,
    // المبلغ المتوقع حسب النظام (من فواتير البيع والإرجاع المكتملة خلال الفترة).
    decimal ExpectedAmount,
    // المبلغ المعدود يدويًا، لو انعطى؛ null لو ما تم عدّه.
    decimal? CountedAmount,
    // الفرق (معدود - متوقع)؛ null لو ما في عدّ أصلًا.
    decimal? Variance);

public sealed record CompleteCashClosingResponse(
    Guid CashClosingId,
    Guid BranchId,
    DateOnly BusinessDate,
    int ShiftNumber,
    // متوقع الكاش الفعلي بالدرج — محسوب من CashDrawerLog (السجل التاريخي
    // الكامل)، مش من فواتير البيع فقط — لأنه في حركات تانية بتأثر عالدرج
    // بلا ما تكون فاتورة بيع أصلًا (سحب/إيداع يدوي PayIn/PayOut، عكس دفعة
    // بسبب إلغاء).
    decimal ExpectedCash,
    decimal CountedCash,
    decimal Variance,
    IReadOnlyList<CompleteCashClosingDetailResponseDto> Details,
    bool WasReplay = false);

/// <summary>
/// تقفيل أعمى (27/12/2026): رد اللي ما معه Returns.Review (الكاشير) - بلا المتوقع ولا الفرق ولا تفاصيل طرق الدفع،
/// عشان ما يعرف كم لازم يكتب وكم الزيادة اللي بالدرج. الحقول مش موجودة أصلًا (مش null) - الإخفاء بالسيرفر مش بالشاشة بس.
/// </summary>
public sealed record CashClosingReceipt(
    Guid CashClosingId, Guid BranchId, DateOnly BusinessDate, int ShiftNumber, decimal CountedCash, bool WasReplay)
{
    public static CashClosingReceipt From(CompleteCashClosingResponse r) =>
        new(r.CashClosingId, r.BranchId, r.BusinessDate, r.ShiftNumber, r.CountedCash, r.WasReplay);
}

public static class CashClosingSettingsKeys
{
    /// <summary>
    /// فرق التقفيل (|CountedCash - ExpectedCash|) اللي فوقه يُرسَل تنبيه —
    /// التقفيل نفسه ما بيتأثر ولا بيُرفض، بس المدير يوصله تنبيه فوري بدل
    /// ما يكتشف الفرق لما يفتح التقرير صدفة. 0 = تعطيل التنبيه (أي فرق
    /// موجود أصلًا بالتقرير، بلا حاجة نضاعف الإشعار).
    /// </summary>
    public const string VarianceAlertThreshold = "CashClosing.VarianceAlertThreshold";

    /// <summary>فرق (دينار) لو وصله الكاشير بنطلب منه يعيد العدّ مرة وحدة قبل الحفظ. 0 = تعطيل.</summary>
    public const string RecountWarningAmount = "CashClosing.RecountWarningAmount";

    public const decimal DefaultRecountWarningAmount = 20m;

    /// <summary>كود الرد لما نطلب إعادة العدّ - تطبيق الكاشير بيعتمد عليه.</summary>
    public const string RecountNeededCode = "CashClosing.RecountNeeded";
}

public static class CompleteCashClosingValidator
{
    public static Error? Validate(CompleteCashClosingCommand command)
    {
        if (command.BranchId == Guid.Empty)
        {
            return Error.Validation("CashClosing.BranchRequired", "فرع مطلوب.");
        }

        if (command.BusinessDate == default)
        {
            return Error.Validation("CashClosing.BusinessDateRequired", "تاريخ اليوم التجاري مطلوب.");
        }

        if (command.CountedCash < 0)
        {
            return Error.Validation("CashClosing.CountedCashNegative", "المبلغ المعدود لا يمكن أن يكون سالبًا.");
        }

        if (command.Breakdown is { } breakdown
            && (breakdown.Notes is null || breakdown.Notes.Any(n => n.Value <= 0 || n.Count < 0) || breakdown.Coins < 0 || breakdown.CoinBags < 0
                || breakdown.Total != command.CountedCash))
        {
            return Error.Validation("CashClosing.BreakdownInvalid", "مجموع الفئات ما بيساوي المبلغ المعدود.");
        }

        if (command.ShiftNumber is < 1)
        {
            return Error.Validation("CashClosing.ShiftNumberInvalid", "رقم الوردية يجب أن يكون 1 على الأقل.");
        }

        if (command.PendingSalesCount < 0 || command.PendingSalesAmount < 0)
        {
            return Error.Validation("CashClosing.PendingSalesInvalid", "عدد وقيمة البيعات المعلّقة لا يمكن أن يكونا سالبين.");
        }

        foreach (var detail in command.CountedDetails)
        {
            if (detail.PaymentMethodId == Guid.Empty)
            {
                return Error.Validation("CashClosing.PaymentMethodRequired", "طريقة الدفع مطلوبة لكل بند عدّ.");
            }

            if (detail.CountedAmount < 0)
            {
                return Error.Validation("CashClosing.CountedAmountNegative", "المبلغ المعدود لا يمكن أن يكون سالبًا.");
            }
        }

        if (command.CountedDetails.Select(d => d.PaymentMethodId).Distinct().Count() != command.CountedDetails.Count)
        {
            return Error.Validation("CashClosing.DuplicatePaymentMethod", "لا يمكن تكرار نفس طريقة الدفع أكثر من مرة بنفس الطلب.");
        }

        return null;
    }
}

/// <summary>
/// تقفيل الصندوق اليومي — يقارن "المتوقع حسب النظام" بـ"المعدود فعليًا"،
/// ويسجّل الفرق (عجز أو زيادة) بدون ما يمنع أي شيء لاحقًا — نفس فلسفة
/// النظام كله: نسجّل، لا نمنع.
///
/// ═══════════════════════════════════════════════════════════════════
/// نقطتان مهمتان قررتهم أثناء البناء، لازم توثقوا:
/// ═══════════════════════════════════════════════════════════════════
///
/// 1) "المتوقع" بالرأس (ExpectedCash) مختلف عن "المتوقع" ببند الكاش
///    داخل Details — عن قصد، مش تكرار غلط:
///
///    - ExpectedCash (الرأس) = مجموع كل حركات CashDrawerLog الموقّعة
///      (بيع كاش +, إرجاع كاش -, عكس دفعة +/-, سحب/إيداع يدوي +/-).
///      هذا هو "قديش المفروض يكون بالدرج فعليًا" — بيشمل كل شي أثّر
///      عالدرج الفعلي، حتى لو ما إله علاقة مباشرة بفاتورة بيع (مثلًا
///      سحب يدوي PayOut لمصروف).
///
///    - بند "Cash" داخل Details = مجموع دفعات البيع بطريقة الدفع "Cash"
///      ناقص دفعات الإرجاع بنفس الطريقة، من SaleInvoicePayment/
///      ReturnInvoicePayment مباشرة. هذا "قديش المفروض دخل كاش من
///      المبيعات تحديدًا" — بلا السحب/الإيداع اليدوي.
///
///    الاثنان ممكن يختلفوا بشكل طبيعي وسليم (لو صار PayOut لمصروف
///    مثلًا)، وهذا مقصود — لو اختلفوا بشكل كبير بلا تفسير واضح
///    (PayIn/PayOut/إلغاء)، هذا بالضبط الإشارة اللي التقفيل موجود
///    عشان يكشفها.
///
/// 2) الفجوة اللي لقيتها ولازم أذكرها: CashDrawerReferenceType ما كان
///    فيه قيمة تشير لـCashClosing نفسها (بس SaleInvoicePayment/
///    ReturnInvoicePayment/ManualAdjustment). يعني ما كان في طريقة
///    نسجّل حركة "سحب الكاش المعدود من الدرج وقت التقفيل" بشكل مربوط
///    فعليًا بالتقفيل. ضفت قيمة جديدة (CashClosing) بالـenum — إضافة
///    بسيطة وآمنة (مش تعديل على قيم موجودة).
/// ═══════════════════════════════════════════════════════════════════
/// </summary>
public sealed class CompleteCashClosingHandler
{
    private static readonly TimeSpan InFlightSalesGrace = TimeSpan.FromSeconds(1);
    private const int MaxBusinessDateAgeDays = 31;

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ISettingsProvider _settingsProvider;
    private readonly INotificationDispatcher _notificationDispatcher;
    private readonly ITransactionalExecutor _transactionalExecutor;
    private readonly ILogger<CompleteCashClosingHandler> _logger;

    public CompleteCashClosingHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        IDateTimeProvider dateTimeProvider,
        ISettingsProvider settingsProvider,
        INotificationDispatcher notificationDispatcher,
        ITransactionalExecutor transactionalExecutor,
        ILogger<CompleteCashClosingHandler> logger)
    {
        _logger = logger;
        _transactionalExecutor = transactionalExecutor;
        _context = context;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
        _settingsProvider = settingsProvider;
        _notificationDispatcher = notificationDispatcher;
    }

    public async Task<Result<CompleteCashClosingResponse>> HandleAsync(
        CompleteCashClosingCommand command,
        CancellationToken cancellationToken)
    {
        var validationError = CompleteCashClosingValidator.Validate(command);
        if (validationError is not null)
        {
            return Result.Failure<CompleteCashClosingResponse>(validationError);
        }

        // الكتابة على فرع غير فرع المستخدم ممنوعة: قراءة الحركات مفلترة بفرعه، فكان التقفيل يطلع "متوقع صفر" ويخفي العجز.
        if (!_currentUser.IsCrossBranchAccessAllowed && _currentUser.BranchId != command.BranchId)
        {
            return Result.Failure<CompleteCashClosingResponse>(
                Error.Forbidden("CashClosing.BranchNotAllowed", "ما بتقدر تقفّل صندوق فرع غير فرعك."));
        }

        var branchExists = await _context.Branches.AsNoTracking()
            .AnyAsync(b => b.Id == command.BranchId, cancellationToken);
        if (!branchExists)
        {
            return Result.Failure<CompleteCashClosingResponse>(
                Error.NotFound("CashClosing.BranchNotFound", $"الفرع '{command.BranchId}' غير موجود."));
        }

        if (command.ClientRequestId is { } requestId && await FindReplayAsync(requestId, command.BranchId, cancellationToken) is { } replay)
        {
            return Result.Success(replay);
        }

        // التاريخ خانة بتنكتب باليد: سنة غلط كانت تسجّل التقفيل بيوم ما حدا بيشوفه.
        var today = (await BusinessTime.LoadAsync(_context, cancellationToken)).LocalDate(_dateTimeProvider.UtcNow);
        if (command.BusinessDate > today.AddDays(1) || command.BusinessDate < today.AddDays(-MaxBusinessDateAgeDays))
        {
            return Result.Failure<CompleteCashClosingResponse>(Error.Validation(
                "CashClosing.BusinessDateInvalid", $"تاريخ التقفيل مش صحيح ({command.BusinessDate:yyyy-MM-dd}). اليوم {today:yyyy-MM-dd}."));
        }

        var recountAmount = command.WarnOnLargeDifference
            ? await _settingsProvider.GetDecimalAsync(CashClosingSettingsKeys.RecountWarningAmount, CashClosingSettingsKeys.DefaultRecountWarningAmount, cancellationToken)
            : 0m;
        var expectedAtWarning = 0m;

        // الفترة بتبلّش من آخر تقفيل، فتقفيلين بنفس اللحظة (كاشير وأدمن، بيومين أو ورديتين مختلفتين) كانوا يقروا نفس البداية وكل واحد يحسب
        // نفس المبيعات. القفل على صف ترقيم النقل للفرع: موجود لكل فرع من أول يوم، والبيع والإرجاع ما بيلمسوه (صف الفرع نفسه بيوقّف البيع).
        var saved = await _transactionalExecutor.ExecuteAsync<ClosingOutcome>(async ct =>
        {
            await _context.BranchDocumentSequences.IgnoreQueryFilters()
                .Where(q => q.BranchId == command.BranchId && q.DocumentType == DocumentType.StockTransfer)
                .ExecuteUpdateAsync(u => u.SetProperty(q => q.CurrentValue, q => q.CurrentValue), ct);

            // نفس الطلب مرتين سوا: التاني بيوصل هون بعد ما الأول انحفظ.
            if (command.ClientRequestId is { } lockedRequestId && await FindReplayAsync(lockedRequestId, command.BranchId, ct) is { } savedMeanwhile)
            {
                return Result.Success(new ClosingOutcome(null, null, savedMeanwhile));
            }

            var shiftNumber = command.ShiftNumber
                ?? (await _context.CashClosings.AsNoTracking()
                    .Where(c => c.BranchId == command.BranchId && c.BusinessDate == command.BusinessDate)
                    .MaxAsync(c => (int?)c.ShiftNumber, ct) ?? 0) + 1;

            // فحص أوّلي ودّي — الحارس الحقيقي هو الـunique index على
            // (BranchId, BusinessDate, ShiftNumber) بقاعدة البيانات؛ هذا الفحص
            // بس لإرجاع خطأ واضح بدل استثناء SQL خام لو صار سباق تزامن نادر.
            var alreadyClosed = await _context.CashClosings.AsNoTracking()
                .AnyAsync(c => c.BranchId == command.BranchId && c.BusinessDate == command.BusinessDate
                               && c.ShiftNumber == shiftNumber, ct);
            if (alreadyClosed)
            {
                return Result.Failure<ClosingOutcome>(
                    Error.Conflict("CashClosing.AlreadyClosed", $"يوجد تقفيل مسبق لهذا الفرع بتاريخ {command.BusinessDate} للوردية {shiftNumber}."));
            }

            // === تحديد بداية الفترة: نهاية آخر تقفيل لنفس الفرع (لو وُجد) ===
            // null يعني "أول تقفيل إطلاقًا لهذا الفرع" — الفترة بتشمل كل شيء
            // من البداية.
            var previousClosedAtUtc = await _context.CashClosings.AsNoTracking()
                .Where(c => c.BranchId == command.BranchId)
                .OrderByDescending(c => c.ClosedAtUtc)
                .Select(c => (DateTime?)c.ClosedAtUtc)
                .FirstOrDefaultAsync(ct);

            // === نهاية الفترة: قبل أي قراءة، وكل القراءات مسقوفة فيها ===
            // كان وقت التقفيل بينوخذ بعد القراءات: بيعة بينهم ما بتنحسب هون (انقرأ قبلها) ولا بالوردية الجاية (وقتها قبل التقفيل) - مبلغها
            // بيضيع من التقفيلين. والبيعة بتختم وقتها قبل ما تلتزم بشوي، فبننتظر لحظة لحد ما تلتزم أي بيعة ختمت قبل وقت التقفيل.
            var closedAtUtc = _dateTimeProvider.UtcNow;
            await Task.Delay(InFlightSalesGrace, ct);

            // === حساب "متوقع الكاش الفعلي بالدرج" من CashDrawerLog ===
            // بنسحب الصفوف للذاكرة (عدد محدود — حركات وردية وحدة، مش ملايين
            // سطر) ونجمعها بمنطق C# — أوضح وأأمن من ترجمة switch لجملة SQL،
            // وما في مشكلة أداء لأنه هذا استعلام نادر (مرة كل إغلاق وردية).
            var cashMovements = await _context.CashDrawerLogs.AsNoTracking()
                .Where(c => c.BranchId == command.BranchId && c.OccurredAtUtc <= closedAtUtc
                            && (previousClosedAtUtc == null || c.OccurredAtUtc > previousClosedAtUtc))
                .Select(c => new { c.MovementType, c.Amount })
                .ToListAsync(ct);

            var expectedCash = cashMovements.Sum(m => GetSignedDirection(m.MovementType) * m.Amount);

            // صفر زيادة بالرقم، أو رزمة ما انعدّت. البيعات المعلّقة بتعمل زيادة طبيعية، فما بننبّه لو هي اللي بتفسّر الفرق.
            var difference = command.CountedCash - expectedCash;
            if (recountAmount > 0 && Math.Abs(difference) >= recountAmount && Math.Abs(difference - command.PendingSalesAmount) >= recountAmount)
            {
                expectedAtWarning = expectedCash;
                // بلا أي تلميح: لا الرقم المتوقع، ولا مقدار الفرق، ولا إذا زايد أو ناقص (تقفيل أعمى).
                return Result.Failure<ClosingOutcome>(Error.Conflict(
                    CashClosingSettingsKeys.RecountNeededCode, "في فرق كبير. عُدّ الكاش مرة تانية وتأكد من الأرقام اللي كتبتها."));
            }

            // === تحديد طرق الدفع اللي لازم تظهر بالتفصيل (Details) ===
            // الاتحاد بين: (أ) طرق الدفع الفعّالة حاليًا، و(ب) أي طريقة كان
            // فيها حركة فعلية بالفترة حتى لو تم تعطيلها بعدين — عشان لو طريقة
            // انعطّلت بمنتصف الوردية، مبيعاتها ما تختفي من تقرير التقفيل.
            var activeMethodIds = await _context.PaymentMethods.AsNoTracking()
                .Where(pm => pm.IsActive)
                .Select(pm => pm.Id)
                .ToListAsync(ct);

            var salesQuery = _context.SaleInvoicePayments.AsNoTracking()
                .Where(p => p.BranchId == command.BranchId && p.CreatedAtUtc <= closedAtUtc
                            && (p.Status == PaymentStatus.Completed || (p.Status == PaymentStatus.Reversed && p.ReversedAtUtc > closedAtUtc))
                            && (previousClosedAtUtc == null || p.CreatedAtUtc > previousClosedAtUtc));

            var refundsQuery = _context.ReturnInvoicePayments.AsNoTracking()
                .Where(p => p.BranchId == command.BranchId && p.CreatedAtUtc <= closedAtUtc && p.Status == PaymentStatus.Completed
                            && (previousClosedAtUtc == null || p.CreatedAtUtc > previousClosedAtUtc));

            // إلغاء فاتورة انقفلت بوردية سابقة: الدفعة كانت محسوبة بهديك الوردية، ورجوعها (فيزا مثلًا) لازم ينطرح من الوردية اللي
            // صار فيها الإلغاء - زي الكاش بالزبط (PaymentReversalCashOut). إلغاء بنفس الوردية: الدفعة أصلًا طالعة من salesQuery.
            var lateReversalsQuery = _context.SaleInvoicePayments.AsNoTracking()
                .Where(p => p.BranchId == command.BranchId && p.Status == PaymentStatus.Reversed
                            && previousClosedAtUtc != null && p.CreatedAtUtc <= previousClosedAtUtc && p.ReversedAtUtc > previousClosedAtUtc
                            && p.ReversedAtUtc <= closedAtUtc);

            var methodIdsWithSales = await salesQuery.Select(p => p.PaymentMethodId).Distinct().ToListAsync(ct);
            var methodIdsWithRefunds = await refundsQuery.Select(p => p.PaymentMethodId).Distinct().ToListAsync(ct);
            var methodIdsWithReversals = await lateReversalsQuery.Select(p => p.PaymentMethodId).Distinct().ToListAsync(ct);

            var relevantMethodIds = activeMethodIds
                .Union(methodIdsWithSales)
                .Union(methodIdsWithRefunds)
                .Union(methodIdsWithReversals)
                .Distinct()
                .ToList();

            var methodNames = await _context.PaymentMethods.AsNoTracking()
                .Where(pm => relevantMethodIds.Contains(pm.Id))
                .Select(pm => new { pm.Id, pm.Name })
                .ToDictionaryAsync(pm => pm.Id, pm => pm.Name, ct);

            var countedByMethod = command.CountedDetails.ToDictionary(d => d.PaymentMethodId, d => d.CountedAmount);

            // === بناء رأس التقفيل + التفاصيل ===
            var actorUserId = _currentUser.UserId ?? User.SystemUserId;

            var closing = new CashClosing(
                command.BranchId, actorUserId, command.BusinessDate, closedAtUtc, expectedCash, command.CountedCash,
                shiftNumber, command.PendingSalesCount, command.PendingSalesAmount, command.ClientRequestId);

            var responseDetails = new List<CompleteCashClosingDetailResponseDto>();

            foreach (var methodId in relevantMethodIds)
            {
                // الأقواس ضرورية: ?? أضعف من -، فبدونها المرتجع كان ينطرح من الصفر بس (لما ما في بيع) وما ينطرح من المبيعات.
                var expectedForMethod =
                    (await salesQuery.Where(p => p.PaymentMethodId == methodId).SumAsync(p => (decimal?)p.Amount, ct) ?? 0m)
                    - (await refundsQuery.Where(p => p.PaymentMethodId == methodId).SumAsync(p => (decimal?)p.Amount, ct) ?? 0m)
                    - (await lateReversalsQuery.Where(p => p.PaymentMethodId == methodId).SumAsync(p => (decimal?)p.Amount, ct) ?? 0m);

                var countedForMethod = countedByMethod.TryGetValue(methodId, out var counted) ? counted : (decimal?)null;

                closing.AddDetail(methodId, expectedForMethod, countedForMethod);

                responseDetails.Add(new CompleteCashClosingDetailResponseDto(
                    methodId,
                    methodNames.GetValueOrDefault(methodId, "(غير معروف)"),
                    expectedForMethod,
                    countedForMethod,
                    countedForMethod.HasValue ? countedForMethod.Value - expectedForMethod : null));
            }

            _context.CashClosings.Add(closing);

            // === تسجيل حركة "سحب الكاش المعدود من الدرج" — للتدقيق فقط ===
            // بلا هذه الحركة، سجل CashDrawerLog كان رح يضل ناقص خطوة مهمة:
            // الكاش المعدود بينسحب فعليًا من الدرج (لخزنة أو بنك)، والوردية
            // الجاية بتبلش من درج فاضي + إيداع افتتاحي جديد (DrawerOpen،
            // عملية منفصلة، مش جزء من هالتقفيل). لو ما سجّلنا هذا، أي حد رجع
            // يشوف CashDrawerLog بعدين ما رح يلاقي أثر لوين راح الكاش المعدود.
            //
            // يُسجَّل فقط لو في مبلغ فعلي معدود (> 0) — لأنه CashDrawerLog
            // نفسه بيرفض مبلغ صفر أو سالب (قيد موجود بالـDomain أصلًا).
            if (command.CountedCash > 0)
            {
                var drawerCloseLog = new CashDrawerLog(
                    command.BranchId,
                    CashDrawerMovementType.DrawerClose,
                    command.CountedCash,
                    CashDrawerReferenceType.CashClosing,
                    closing.Id,
                    actorUserId,
                    closedAtUtc);

                _context.CashDrawerLogs.Add(drawerCloseLog);
            }

            await _context.SaveChangesAsync(ct);

            return Result.Success(new ClosingOutcome(closing, previousClosedAtUtc, new CompleteCashClosingResponse(
                closing.Id,
                closing.BranchId,
                closing.BusinessDate,
                closing.ShiftNumber,
                closing.ExpectedCash,
                closing.CountedCash,
                closing.Variance,
                responseDetails)));
        }, cancellationToken);
        if (saved.IsFailure)
        {
            if (saved.Error!.Code == CashClosingSettingsKeys.RecountNeededCode)
            {
                await NotifyRecountAsync(command, expectedAtWarning, cancellationToken);
            }

            return Result.Failure<CompleteCashClosingResponse>(saved.Error!);
        }

        if (saved.Value.Closing is not { } cashClosing)
        {
            return Result.Success(saved.Value.Response);
        }

        // === تنبيه عند فرق تقفيل كبير — بعد نجاح الحفظ فعليًا ===
        var varianceThreshold = await _settingsProvider.GetDecimalAsync(
            CashClosingSettingsKeys.VarianceAlertThreshold, defaultValue: 0m, cancellationToken);

        // 0 (الافتراضي) = أي فرق بينبّه. كان 0 = التنبيه مطفي، فعجز الصندوق ما كان يوصل
        // لصاحب المحل أبدًا إلا لو غيّر الإعداد بنفسه. الزيادة كمان بتنبّه: ممكن تعني بيعات
        // ما انسجّلت (الكاشير بيقبض بلا فاتورة وبيسحب الفرق لاحقًا).
        if (cashClosing.Variance != 0 && Math.Abs(cashClosing.Variance) > varianceThreshold)
        {
            var isDeficit = cashClosing.Variance < 0;
            var closedBy = await AlertText.UserNameAsync(_context, _currentUser.UserId, cancellationToken);
            var branchName = await AlertText.BranchNameAsync(_context, command.BranchId, cancellationToken);
            await _notificationDispatcher.NotifyAsync(
                $"تقفيل صندوق — {(isDeficit ? "عجز" : "زيادة")} {Math.Abs(cashClosing.Variance):0.000}",
                $"الفرع: {branchName}\nقفّل: {closedBy}\nاليوم: {command.BusinessDate:yyyy-MM-dd} - وردية {cashClosing.ShiftNumber}\n" +
                $"المتوقع: {cashClosing.ExpectedCash:0.000} - المعدود: {cashClosing.CountedCash:0.000}" +
                (BreakdownLine(command) is { } counted ? $"\n{counted}" : "") +
                (isDeficit ? "" : "\nالزيادة ممكن تعني بيعات ما انسجّلت بفاتورة.") +
                // بيعات لسه بطابور الكاشير لحظة التقفيل: مصاري بالدرج ما انحسبت بالمتوقع، فبتفسّر الزيادة هون
                // وبتطلع عجز بالوردية الجاية لما توصل (بند 23) - بنذكرها عشان الفرق ما يبين اتهام لكاشير بريء.
                (command.PendingSalesCount > 0
                    ? $"\nملاحظة: فيه {command.PendingSalesCount} بيعة قيمتها {command.PendingSalesAmount:0.000} لسه بطابور الكاشير وما وصلت للسيرفر."
                    : ""),
                cancellationToken,
                isDeficit ? NotificationSeverity.Critical : NotificationSeverity.Warning,
                link: "/cash-closings");
        }

        await NotifyShiftWatchAsync(command, cashClosing, saved.Value.PreviousClosedAtUtc, cancellationToken);

        return Result.Success(saved.Value.Response);
    }

    private static string? BreakdownLine(CompleteCashClosingCommand command) =>
        command.Breakdown?.Describe() is { Length: > 0 } text ? $"العدّ بالفئات: {text}" : null;

    /// <summary>
    /// كل طلب إعادة عدّ بيوصل لصاحب المحل بالرقم الأول: غلطة طباعة بتبين غلطة، واللي بيجرّب أرقام ليعرف المتوقع بتبين محاولاته.
    /// </summary>
    private async Task NotifyRecountAsync(CompleteCashClosingCommand command, decimal expectedCash, CancellationToken cancellationToken)
    {
        var who = await AlertText.UserNameAsync(_context, _currentUser.UserId, cancellationToken);
        var branch = await AlertText.BranchNameAsync(_context, command.BranchId, cancellationToken);
        await _notificationDispatcher.NotifyAsync(
            $"إعادة عدّ الصندوق — كتب {command.CountedCash:0.000}",
            $"الفرع: {branch}\nالكاشير: {who}\nالمتوقع: {expectedCash:0.000}\n" +
            (BreakdownLine(command) is { } counted ? $"{counted}\n" : "") +
            "الفرق كبير، فطلبنا منه يعيد العدّ (بلا ما يعرف المتوقع). التقفيل لسا ما انحفظ. إذا تكررت بنفس الوردية، ممكن بيجرّب أرقام.",
            cancellationToken, NotificationSeverity.Warning, link: "/cash-closings");
    }

    /// <summary>التقفيل انحفظ: أي خطأ بالملخّص ما لازم يبين للكاشير كأن التقفيل فشل.</summary>
    private async Task NotifyShiftWatchAsync(CompleteCashClosingCommand command, CashClosing closing, DateTime? previousClosedAtUtc, CancellationToken cancellationToken)
    {
        try
        {
            var summary = await ShiftWatchSummary.BuildAsync(
                _context, closing.BranchId, previousClosedAtUtc, closing.ClosedAtUtc, closing.CountedCash, cancellationToken);
            if (summary is not { } watch)
            {
                return;
            }

            var closedBy = await AlertText.UserNameAsync(_context, _currentUser.UserId, cancellationToken);
            var branchName = await AlertText.BranchNameAsync(_context, closing.BranchId, cancellationToken);
            await _notificationDispatcher.NotifyAsync(
                $"رقابة وردية — {closing.BusinessDate:yyyy-MM-dd} وردية {closing.ShiftNumber}",
                $"الفرع: {branchName}\nقفّل: {closedBy}\n{(BreakdownLine(command) is { } counted ? counted + "\n" : "")}{watch.Message}",
                cancellationToken, watch.Severity, link: "/cash-closings");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "فشل ملخّص رقابة الوردية للتقفيل {CashClosingId}", closing.Id);
        }
    }

    /// <summary>Closing = null: نفس الطلب انحفظ قبل، فما في تنبيه جديد.</summary>
    private sealed record ClosingOutcome(CashClosing? Closing, DateTime? PreviousClosedAtUtc, CompleteCashClosingResponse Response);

    private async Task<CompleteCashClosingResponse?> FindReplayAsync(Guid requestId, Guid branchId, CancellationToken cancellationToken)
    {
        var existing = await _context.CashClosings.AsNoTracking().Include(c => c.Details)
            .FirstOrDefaultAsync(c => c.Id == requestId && c.BranchId == branchId, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        var methodIds = existing.Details.Select(d => d.PaymentMethodId).ToList();
        var names = await _context.PaymentMethods.AsNoTracking()
            .Where(pm => methodIds.Contains(pm.Id))
            .ToDictionaryAsync(pm => pm.Id, pm => pm.Name, cancellationToken);

        return new CompleteCashClosingResponse(
            existing.Id, existing.BranchId, existing.BusinessDate, existing.ShiftNumber,
            existing.ExpectedCash, existing.CountedCash, existing.Variance,
            existing.Details.Select(d => new CompleteCashClosingDetailResponseDto(
                d.PaymentMethodId, names.GetValueOrDefault(d.PaymentMethodId, "(غير معروف)"),
                d.ExpectedAmount, d.CountedAmount, d.CountedAmount - d.ExpectedAmount)).ToList(),
            WasReplay: true);
    }

    /// <summary>
    /// اتجاه كل نوع حركة (+1 دخول كاش للدرج، -1 خروج). Amount بالـ
    /// Domain دايمًا موجب (الاتجاه معبَّر عنه بالـMovementType نفسه لا
    /// بالإشارة) — هون بنترجم النوع لإشارة حسابية.
    /// </summary>
    private static int GetSignedDirection(CashDrawerMovementType movementType) => movementType switch
    {
        CashDrawerMovementType.SaleCashIn => 1,
        CashDrawerMovementType.ReturnCashOut => -1,
        CashDrawerMovementType.PaymentReversalCashOut => -1,
        CashDrawerMovementType.PaymentReversalCashIn => 1,
        CashDrawerMovementType.PayIn => 1,
        CashDrawerMovementType.PayOut => -1,
        CashDrawerMovementType.DrawerOpen => 1,
        CashDrawerMovementType.DrawerClose => -1,
        CashDrawerMovementType.PurchasePaymentCashOut => -1,
        CashDrawerMovementType.PurchasePaymentReversalCashIn => 1,
        _ => throw new InvalidOperationException($"قيمة CashDrawerMovementType غير معروفة: {movementType}")
    };
}
