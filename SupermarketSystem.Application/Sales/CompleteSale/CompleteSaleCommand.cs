using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Costing;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Common.Promotions;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Partners;
using SupermarketSystem.Application.Sales.Common;
using SupermarketSystem.Domain.CashManagement;
using SupermarketSystem.Domain.Common;
using SupermarketSystem.Domain.Identity;
using SupermarketSystem.Domain.Inventory;
using SupermarketSystem.Domain.Sales;

namespace SupermarketSystem.Application.Sales.CompleteSale;

/// <summary>
/// NOTE WHAT IS ABSENT: there is no UnitPrice field. The selling price is
/// read server-side from ProductBranch and snapshotted; a client cannot
/// propose one. Accepting a price from the POS terminal would let anyone
/// able to call this endpoint sell at any price they chose, which no
/// after-the-fact report could reliably distinguish from a legitimate sale.
///
/// ManualDiscountAmount IS accepted, because an ad-hoc checkout discount is
/// a real business need — but it is bounded by policy (§16.6 /
/// PosPolicyKeys.MaxManualDiscountPercentage) and recorded with
/// DiscountId = null, which is exactly what makes it show up in the manual
/// discounts management report.
/// </summary>
public sealed record CompleteSaleItemDto(
    Guid ProductId,
    Guid ProductUnitId,
    decimal Quantity,
    decimal ManualDiscountAmount,
    // Required when the product is batch-tracked. No batch is auto-selected — see handler remarks on costing.
    Guid? ProductBatchId,
    // رقم نسخة الكتالوج المحلية اللي الكاشير قرأ منها سعر هالسطر (أوفلاين). لو السعر تغيّر
    // بعدها، السطر بينحسب بسعر نسخته لا بسعر اللحظة - قرار صاحب المشروع (24/9/2026). لكل سطر
    // لحاله لأن المزامنة الخلفية ممكن تحدّث الأسعار والكاشير بنص السلة. null (لوحة الإدارة،
    // الطلبات) = السعر الحالي زي قبل. راجع OFFLINE PRICE بالـHandler.
    long? CatalogVersion = null,
    // عرض الكمية اللي الكاشير طبّقه على هالسطر (29/9/2026) - بس بسطر فيه CatalogVersion (يعني من الكاشير):
    // null = الكاشير ما طبّق عرض، فالسيرفر ما بيطبّق كمان (الزبون دفع السعر الكامل). راجع OFFLINE PROMOTION.
    Guid? PromotionId = null);

public sealed record CompleteSalePaymentDto(
    Guid PaymentMethodId,
    decimal Amount,
    string? ExternalReference,
    Guid ClientRequestId);

public sealed record CompleteSaleCommand(
    Guid BranchId,
    // Idempotency key for the sale as a whole. A retry with the same value returns the original sale instead of creating a second one.
    Guid ClientRequestId,
    Guid? CustomerId,
    decimal InvoiceLevelDiscountAmount,
    IReadOnlyList<CompleteSaleItemDto> Items,
    IReadOnlyList<CompleteSalePaymentDto> Payments,
    // "بيع بالدين" قرار صريح لكل فاتورة، مش استنتاج من وجود CustomerId -
    // CompleteOrderHandler (طلبات تطبيق الزبائن/التوصيل) دايمًا بيبعت
    // CustomerId، فلو كان الاستنتاج تلقائي، أي مبلغ ناقص بالغلط من السائق
    // كان رح يصير دين صامت بدل ما يفشل زي قبل.
    bool AllowCreditSale = false,
    // طلب جاهز من مساعد الكاشير (SuspendedSale، 28/9/2026) - بعد البيع بيتعلّم "انحاسب" بنفس المعاملة.
    // طلب مش موجود أو مسكّر ما بيوقف البيع (الكاشير ممكن يكون عدّل السلة، أو البيعة وصلت متأخرة من
    // الطابور الأوفلاين) - الفلوس الحقيقية أهم من حالة الطلب.
    Guid? PreparedOrderId = null,
    // رقم الزبون اختياري من الكاشير (28/9/2026): لو بيطابق زبون مسجّل (آخر 9 أرقام) الفاتورة بتنربط فيه،
    // وإلا بينحفظ الرقم على الفاتورة بس (CustomerPhoneSnapshot) بلا إنشاء زبون. رقم غلط ما بيوقف البيع
    // أبدًا (بينبعت أوفلاين وبيوصل متأخر) - بينتجاهل بس. CustomerId الصريح (لوحة الإدارة/الطلبات) أولى منه.
    string? CustomerPhone = null,
    // وقت البيع الفعلي عند الكاشير (بند 22): الكاشير بيختم كل بيعة بساعة موثوقة (ساعة السيرفر المحفوظة محليًا) عشان
    // بيعة أوفلاين توصل متأخرة تنحسب بوقتها مش بوقت وصولها. السيرفر بيقبله بحدود وبيعلّم المشبوه - راجع SaleTimeRules.
    // null (لوحة الإدارة، الطلبات، كاشير قديم) = وقت الوصول زي قبل.
    DateTime? OccurredAtUtc = null,
    // مين باع فعليًا: بيعة من طابور الأوفلاين ممكن يبعتها كاشير الوردية الجاية، وكانت تنحسب عليه. السيرفر بيقبله بس لو المستخدم
    // مربوط بنفس الفرع، وإلا بينتجاهل (البيعة ما بتوقف). null = صاحب التوكن زي قبل.
    Guid? SoldByUserId = null);

public sealed record CompleteSaleResponse(
    Guid SaleInvoiceId,
    string InvoiceNumber,
    decimal TotalAmount,
    decimal TotalPaidAmount,
    bool WasReplay,
    IReadOnlyList<string> ReviewFlags);

public static class CompleteSaleValidator
{
    public static Error? Validate(CompleteSaleCommand command)
    {
        if (command.BranchId == Guid.Empty)
        {
            return Error.Validation("Sale.BranchRequired", "اختار الفرع.");
        }

        if (command.ClientRequestId == Guid.Empty)
        {
            return Error.Validation("Sale.ClientRequestIdRequired", "رقم طلب البيع ناقص. جرّب مرة تانية.");
        }

        if (command.Items.Count == 0)
        {
            return Error.Validation("Sale.ItemsRequired", "ضيف صنف واحد عالأقل للفاتورة.");
        }

        if (command.InvoiceLevelDiscountAmount < 0)
        {
            return Error.Validation("Sale.InvoiceDiscountNegative", "خصم الفاتورة ما بيصير يكون بالسالب.");
        }

        foreach (var item in command.Items)
        {
            if (item.ProductId == Guid.Empty || item.ProductUnitId == Guid.Empty)
            {
                return Error.Validation("Sale.ItemProductRequired", "كل سطر لازم يكون فيه صنف ووحدة.");
            }

            if (!MoneyInputPolicy.IsStorableQuantity(item.Quantity))
            {
                return Error.Validation("Sale.ItemQuantityInvalid", "الكمية بكل سطر لازم تكون أكبر من صفر.");
            }

            if (item.ManualDiscountAmount < 0)
            {
                return Error.Validation("Sale.ItemDiscountNegative", "خصم الصنف ما بيصير يكون بالسالب.");
            }
        }

        foreach (var payment in command.Payments)
        {
            if (payment.PaymentMethodId == Guid.Empty)
            {
                return Error.Validation("Sale.PaymentMethodRequired", "اختار طريقة الدفع.");
            }

            if (payment.Amount <= 0)
            {
                return Error.Validation("Sale.PaymentAmountInvalid", "مبلغ كل دفعة لازم يكون أكبر من صفر.");
            }

            if (payment.ClientRequestId == Guid.Empty)
            {
                return Error.Validation("Sale.PaymentClientRequestIdRequired", "رقم طلب الدفعة ناقص. جرّب مرة تانية.");
            }
        }

        if (command.Payments.Select(p => p.ClientRequestId).Distinct().Count() != command.Payments.Count)
        {
            return Error.Validation("Sale.DuplicatePaymentRequestId", "في دفعة مكررة بنفس البيعة.");
        }

        return null;
    }
}

/// <summary>
/// The central POS transaction. Everything built in Phases A–C converges
/// here, so the ordering below is deliberate rather than incidental:
///
///  1. Idempotency check FIRST — a replay must never consume an invoice
///     number or touch stock.
///  2. All validation and price resolution BEFORE the transaction opens,
///     so the transaction (which holds row locks on Stock) is as short as
///     possible. Long transactions on the checkout hot path are how a busy
///     store deadlocks itself.
///  3. Invoice number reserved outside the transaction — its reservation
///     commits independently by design (Architecture Review §4); a rolled
///     back sale burns the number, which is accepted and documented.
///  4. Inside the transaction: atomic stock decrements first (the operation
///     most likely to fail), then the invoice graph, then one SaveChanges,
///     then commit.
///
/// PRICING ASSUMPTION (was not explicitly locked in the Architecture
/// Review, stated here rather than buried): ProductBranch.SellingPrice is
/// the price of ONE BASE UNIT. Selling in a larger unit multiplies by that
/// unit's ConversionFactorToBase. Since the locked model gives a
/// ProductBranch exactly one price, deriving other units from the base is
/// the only internally consistent reading. If the business needs genuinely
/// independent per-unit prices (a case priced cheaper per item than singles),
/// that is a model change — an extra price column on ProductUnit or a
/// per-unit price table — not something to fudge here.
///
/// COSTING: batch selection itself is still manual (Architecture Review
/// §12) — for batch-tracked products the caller states which batch is being
/// sold; the system does not choose. Auto-selection would be an implicit
/// costing policy, which the brief explicitly forbids inventing.
///
/// PROFIT ASSUMPTION — UnitCostSnapshot (added for GetMonthlyProfitStatement):
/// for a batch-tracked line, ProductBatch.UnitCost is used as-is; for a
/// non-batch line, a weighted average is computed from Received purchase
/// invoices up to this exact sale's moment (same style as
/// GetCurrentCapitalValueQuery.cs's WeightedAverageCost, just time-bounded
/// instead of all-time so a later purchase can never retroactively change a
/// past sale's recorded cost). Both are treated as the cost of ONE BASE
/// UNIT — same convention CapitalValue/SupplierPriceComparison already use
/// implicitly — then scaled by the sale line's ConversionFactorToBase
/// exactly like UnitPriceSnapshot. Purchase lines are normalized to the base
/// unit first (PurchaseCostBasis, 29/9/2026 fix - buying 4 cartons at 8.000
/// used to record a per-piece cost of 8.000 instead of 0.800, and batches
/// stored the carton price). A product with zero purchase history before this
/// sale (no Received purchase invoice yet for a non-batch product)
/// snapshots null, not zero — GetMonthlyProfitStatement must exclude
/// null-cost lines from cost totals explicitly rather than assume free
/// stock.
/// </summary>
public sealed class CompleteSaleHandler
{
    private readonly IApplicationDbContext _context;
    private readonly IDocumentNumberGenerator _documentNumberGenerator;
    private readonly IStockOperations _stockOperations;
    private readonly ITransactionalExecutor _transactionalExecutor;
    private readonly IPosPolicyService _posPolicyService;
    private readonly ISettingsProvider _settingsProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly INotificationDispatcher _notificationDispatcher;

    public CompleteSaleHandler(
        IApplicationDbContext context,
        IDocumentNumberGenerator documentNumberGenerator,
        IStockOperations stockOperations,
        ITransactionalExecutor transactionalExecutor,
        IPosPolicyService posPolicyService,
        ISettingsProvider settingsProvider,
        ICurrentUserContext currentUser,
        IDateTimeProvider dateTimeProvider,
        INotificationDispatcher notificationDispatcher)
    {
        _context = context;
        _documentNumberGenerator = documentNumberGenerator;
        _stockOperations = stockOperations;
        _transactionalExecutor = transactionalExecutor;
        _posPolicyService = posPolicyService;
        _settingsProvider = settingsProvider;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
        _notificationDispatcher = notificationDispatcher;
    }

    public Task<Result<CompleteSaleResponse>> HandleAsync(
        CompleteSaleCommand command,
        CancellationToken cancellationToken) =>
        HandleCoreAsync(command, atCost: null, coupon: null, cancellationToken);

    /// <summary>
    /// طلب تطبيق الزبائن عليه كوبون (29/9/2026): الخصم بينحسب هون على مجموع الأسطر **بأسعار السيرفر لحظة التسليم**
    /// وبينضاف لخصم الفاتورة (نفس خانة DiscountAmountSnapshot - فالتقارير والربح والإرجاع بتحسبه زي أي خصم فاتورة)،
    /// بلا فحص حد الخصم اليدوي (مش خصم يدوي من الكاشير - كوبون صاحب المحل). مش جزء من CompleteSaleCommand عمدًا:
    /// بيوصل بس من CompleteOrderHandler بعد ما يتأكد من حجز الكوبون.
    /// </summary>
    public Task<Result<CompleteSaleResponse>> HandleOrderWithCouponAsync(
        CompleteSaleCommand command,
        CouponSaleDiscount coupon,
        CancellationToken cancellationToken) =>
        HandleCoreAsync(command, atCost: null, coupon, cancellationToken);

    /// <summary>
    /// بيع طلب زبون: afterSaved بيشتغل جوّا نفس معاملة البيعة بعد حفظها (بيسكّر الطلب)، فشله بيرجّع البيعة كلها. قبل هيك الطلب كان
    /// يتسكّر بمعاملة تانية، فبيعة منجزة ممكن طلبها ينرفض وكوبونها يرجع.
    /// goodsAlreadyOut = البضاعة طلعت مع السائق والزبون دفع: صنف انوقف وهو بالطريق بيتسجّل وبيتعلّم للمراجعة، مش بيعلّق المصاري بلا فاتورة.
    /// </summary>
    public Task<Result<CompleteSaleResponse>> HandleOrderAsync(
        CompleteSaleCommand command, CouponSaleDiscount? coupon,
        Func<CompleteSaleResponse, CancellationToken, Task<Result>> afterSaved, CancellationToken cancellationToken, bool goodsAlreadyOut = false) =>
        HandleCoreAsync(command, atCost: null, coupon, cancellationToken, afterSaved, goodsAlreadyOut);

    /// <summary>
    /// سحب بضاعة لصاحب المحل/شريك بسعر التكلفة (28/9/2026) - نفس مسار البيع بالكامل (مخزون ذري، رقم
    /// فاتورة، حركات، صندوق)، بس سعر كل سطر = تكلفته، بلا عروض ولا خصومات. منتج بلا تكلفة معروفة
    /// مرفوض (قرار صاحب المشروع). مش جزء من CompleteSaleCommand عمدًا - ما في طريقة لكاشير يبعت علم
    /// "بسعر التكلفة" بطلب بيع عادي؛ بيوصل بس من CompleteAtCostWithdrawalHandler بصلاحيته الخاصة.
    /// </summary>
    public Task<Result<CompleteSaleResponse>> HandleAtCostWithdrawalAsync(
        CompleteSaleCommand command,
        bool deductFromShare,
        Guid? employeeId,
        CancellationToken cancellationToken) =>
        HandleCoreAsync(command, new AtCostMode(deductFromShare, employeeId), coupon: null, cancellationToken);

    private sealed record AtCostMode(bool DeductFromShare, Guid? EmployeeId);

    private async Task<Result<CompleteSaleResponse>> HandleCoreAsync(
        CompleteSaleCommand command,
        AtCostMode? atCost,
        CouponSaleDiscount? coupon,
        CancellationToken cancellationToken,
        Func<CompleteSaleResponse, CancellationToken, Task<Result>>? afterSaved = null,
        bool goodsAlreadyOut = false)
    {
        var validationError = CompleteSaleValidator.Validate(command);
        if (validationError is not null)
        {
            return Result.Failure<CompleteSaleResponse>(validationError);
        }

        // --- 1. Idempotency: has this exact sale already been recorded? ---
        var replay = await _context.SaleInvoices
            .AsNoTracking()
            .Where(s => s.ClientRequestId == command.ClientRequestId)
            .Select(s => new { s.Id, s.InvoiceNumber, s.TotalAmount, s.TotalPaidAmount })
            .FirstOrDefaultAsync(cancellationToken);

        if (atCost is not null)
        {
            if (command.InvoiceLevelDiscountAmount != 0 || command.Items.Any(i => i.ManualDiscountAmount != 0))
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.Validation("Sale.AtCostNoDiscounts", "السحب بسعر التكلفة ما بياخد خصومات."));
            }

            if (atCost.DeductFromShare && command.Payments.Count > 0)
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.Validation("Sale.AtCostDeductHasPayments", "\"اخصمها مني\" بلا دفع - المبلغ بينسجّل على الشريك."));
            }
        }

        if (replay is not null)
        {
            // Returning the ORIGINAL sale, not an error: from the cashier's
            // point of view the operation succeeded (it did, the first time),
            // and surfacing a failure would invite them to ring it up again.
            return Result.Success(new CompleteSaleResponse(
                replay.Id, replay.InvoiceNumber, replay.TotalAmount, replay.TotalPaidAmount,
                WasReplay: true, ReviewFlags: Array.Empty<string>()));
        }

        var branchExists = await _context.Branches.AsNoTracking()
            .AnyAsync(b => b.Id == command.BranchId, cancellationToken);
        if (!branchExists)
        {
            return Result.Failure<CompleteSaleResponse>(
                Error.NotFound("Sale.BranchNotFound", "الفرع مش موجود."));
        }

        // --- 2. Resolve customer snapshot (historical truth, §11) ---
        string? customerName = null;
        string? customerPhone = null;
        var linkedCustomerId = command.CustomerId;
        if (command.CustomerId is { } customerId)
        {
            var customer = await _context.Customers.AsNoTracking()
                .Where(c => c.Id == customerId)
                .Select(c => new { c.FullName, c.Phone })
                .FirstOrDefaultAsync(cancellationToken);

            if (customer is null)
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.NotFound("Sale.CustomerNotFound", "الزبون مش موجود."));
            }

            // Snapshotted so a later change to the customer record cannot
            // rewrite what this invoice says (Architecture Review §4/§15).
            customerName = customer.FullName;
            customerPhone = customer.Phone;
        }
        else if (SaleCustomerPhone.Normalize(command.CustomerPhone) is { } enteredPhone)
        {
            customerPhone = enteredPhone;
            var lastDigits = SaleCustomerPhone.MatchKey(enteredPhone);
            var matches = await _context.Customers.AsNoTracking()
                .Where(c => c.Phone != null && EF.Functions.Like(c.Phone, "%" + lastDigits))
                .Select(c => new { c.Id, c.FullName })
                .Take(2)
                .ToListAsync(cancellationToken);

            // زبون واحد بس بهالرقم = ربط؛ أكتر من واحد (نادر) = الرقم بس، بلا تخمين.
            if (matches.Count == 1)
            {
                linkedCustomerId = matches[0].Id;
                customerName = matches[0].FullName;
            }
        }

        // --- 3. Resolve units and server-side prices ---
        var unitIds = command.Items.Select(i => i.ProductUnitId).Distinct().ToList();
        var units = await _context.ProductUnits.AsNoTracking()
            .Where(u => unitIds.Contains(u.Id))
            .Select(u => new { u.Id, u.ProductId, u.ConversionFactorToBase, u.IsBaseUnit })
            .ToDictionaryAsync(u => u.Id, cancellationToken);

        var productIds = command.Items.Select(i => i.ProductId).Distinct().ToList();

        var productBranches = await _context.ProductBranches.AsNoTracking()
            .Where(pb => pb.BranchId == command.BranchId && productIds.Contains(pb.ProductId))
            .Select(pb => new { pb.Id, pb.ProductId, pb.SellingPrice, pb.IsAvailableForSale })
            .ToDictionaryAsync(pb => pb.ProductId, cancellationToken);

        // OFFLINE PRICE: الكاشير بيبعت مع كل سطر رقم نسخة الكتالوج اللي قرأ منها السعر
        // (CompleteSaleItemDto.CatalogVersion)، والدفعة محسوبة بأسعار هالنسخة. كل تغيير سعر معتمد مختوم برقم النسخة اللي صار فيها فعّال
        // (PriceChangeRequest.AppliedAtCatalogVersion، بنفس معاملة تغيير السعر)، فالسعر اللي
        // كان عند الكاشير = السعر الجديد لآخر تغيير ≤ نسخته، أو (لو ما في) السعر القديم لأول
        // تغيير بعدها. لو ما في أي تغيير بعد نسخته، سعره هو السعر الحالي نفسه.
        // مش سعر من العميل (§3.6): السيرفر بيختار من أسعار كانت فعلًا معتمدة للمنتج بهالفرع،
        // وأي فرق عن السعر الحالي بيتعلّم للمراجعة (§1.6) - نسخة مزوّرة قديمة بتنكشف هيك.
        var appliedPriceChanges = new List<AppliedPriceChange>();
        if (atCost is null && command.Items.Any(i => i.CatalogVersion is not null) && productBranches.Count > 0)
        {
            var productBranchIds = productBranches.Values.Select(pb => pb.Id).ToList();
            appliedPriceChanges = await _context.PriceChangeRequests.AsNoTracking()
                .Where(r => productBranchIds.Contains(r.ProductBranchId) && r.AppliedAtCatalogVersion != null)
                .Select(r => new AppliedPriceChange(r.ProductBranchId, r.AppliedAtCatalogVersion!.Value, r.PreviousPrice, r.RequestedPrice))
                .ToListAsync(cancellationToken);
        }

        var products = await _context.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Name, p.Status, p.IsBatchTracked })
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        // PROMOTION UNITS (9/10/2026، قرار صاحب المشروع): عرض الكمية ("N بسعر كذا") معرَّف بالوحدة الأساسية. لو الكاشير باع بوحدة
        // أكبر (كرتونة = 12 حبة مثلًا) بنحوّل كمية السطر للوحدة الأساسية (كمية × معامل التحويل) وبنحسب العرض عليها بسعر الحبة العادي،
        // فكرتونة 12 علبة فول بعرض "3 بدينار" (والحبة 0.500) = 4 حزم = 4.000 بدل 6.000. نفس الحاسبة بدون أي مفهوم سعر جديد؛ للوحدة
        // الأساسية المعامل 1 فالسلوك القديم بالضبط. سقف الكمية بالفاتورة (MaxQuantityPerInvoice) بالوحدة الأساسية لكل سطر.
        // نفس المبدأ: أقصى عرض واحد نشط فعليًا لكل (منتج، فرع) بنفس اللحظة
        // - لو تصادف أكتر من صف (خطأ إداري بإدخال عروض متداخلة تواريخها)،
        // نأخذ الأقدم إنشاءً بهدوء بدل ما نفشل البيع بالكامل.
        // بند 22: وقت البيع الفعلي (الأوفلاين) مش وقت الوصول - بيحدد تكلفة الوحدة المجمَّدة والعروض الشغّالة، وبيتختم على
        // الفاتورة (SaleInvoice.SetSaleTime). سجلات الصندوق والمخزون بتضل بوقت الوصول (occurredAtUtc تحت).
        var saleTime = SaleTimeRules.Resolve(command.OccurredAtUtc, _dateTimeProvider.UtcNow);
        var nowUtc = saleTime.SaleTimeUtc;

        // --- تكلفة الوحدة وقت البيع (UnitCostSnapshot) - راجع تعليق PROFIT ASSUMPTION فوق ---
        var (batchUnitCosts, weightedAverageCosts) = await SaleUnitCosts.LoadAsync(
            _context,
            command.BranchId,
            command.Items.Select(i => (i.ProductId, i.ProductBatchId)).ToList(),
            nowUtc,
            cancellationToken);
        // هامش التكلفة التقديرية للصنف بلا تكلفة معروفة (0 = معطّل) - يتجمّد بسطر البيع مع علامة IsCostEstimated.
        var estimatedMarginPercent = await EstimatedCost.LoadMarginPercentAsync(_settingsProvider, cancellationToken);

        var atCostMarkup = atCost?.EmployeeId is null
            ? 0m
            : await AtCostWithdrawal.EmployeeSaleSettingsKeys.LoadMarkupAsync(_settingsProvider, cancellationToken);

        var activePromotionsByProduct = await _context.Promotions.AsNoTracking()
            .Where(p => productIds.Contains(p.ProductId) && p.StartAtUtc <= nowUtc && p.EndAtUtc >= nowUtc)
            .Join(_context.PromotionBranches.AsNoTracking().Where(pb => pb.BranchId == command.BranchId && pb.IsActive),
                p => p.Id, pb => pb.PromotionId,
                (p, pb) => new { p.ProductId, PromotionId = p.Id, p.Title, p.BundleQuantity, p.BundlePrice, p.MaxQuantityPerInvoice, p.CreatedAtUtc })
            .OrderBy(x => x.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var promotionByProduct = activePromotionsByProduct
            .GroupBy(x => x.ProductId)
            .ToDictionary(g => g.Key, g => g.First());

        // OFFLINE PROMOTION (29/9/2026): سطر من الكاشير (فيه CatalogVersion) بيتسعّر بقرار الكاشير نفسه - العرض
        // اللي هو طبّقه (PromotionId)، أو ولا عرض. الكاشير بيحسب العرض محليًا حسب ساعته (أوفلاين كمان)، والزبون دفع
        // على هالأساس - لو السيرفر قرّر لحاله (عرض بلّش/خلص بين البيع ووصوله)، الدفعة ما بتطابق الفاتورة والبيعة
        // بتعلق بالطابور (كان هاد بالزبط الخلل: الكاشير ما كان يطبّق العروض، والسيرفر يطبّقها → 422).
        // مش سعر من العميل (§3.6): العرض لازم يكون عرض حقيقي لنفس المنتج ومربوط بالفرع، والحساب بتعريفه على
        // السيرفر. عرض مش شغّال لحظة الوصول (خلص، أو انوقف بالفرع) بينقبل بس بيتعلّم للمراجعة (§1.6).
        var claimedPromotionIds = command.Items
            .Where(i => i.CatalogVersion is not null && i.PromotionId is not null)
            .Select(i => i.PromotionId!.Value)
            .Distinct()
            .ToList();
        var claimedPromotions = claimedPromotionIds.Count == 0
            ? new Dictionary<Guid, ClaimedPromotion>()
            : await (from p in _context.Promotions.AsNoTracking()
                     join pb in _context.PromotionBranches.AsNoTracking() on p.Id equals pb.PromotionId
                     where claimedPromotionIds.Contains(p.Id) && pb.BranchId == command.BranchId
                     select new ClaimedPromotion(p.Id, p.ProductId, p.Title, p.BundleQuantity, p.BundlePrice, p.MaxQuantityPerInvoice,
                         pb.IsActive && p.StartAtUtc <= nowUtc && p.EndAtUtc >= nowUtc))
                .ToDictionaryAsync(p => p.PromotionId, cancellationToken);

        var reviewFlags = new List<string>();
        if (saleTime.ReviewFlag is { } saleTimeFlag)
        {
            reviewFlags.Add(saleTimeFlag);
        }

        var offlinePriceFlaggedProducts = new HashSet<Guid>();
        var resolvedLines = new List<ResolvedSaleLine>();

        foreach (var item in command.Items)
        {
            if (!products.TryGetValue(item.ProductId, out var product))
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.NotFound("Sale.ProductNotFound", "في صنف بالفاتورة مش موجود."));
            }

            var stoppedWhileOut = goodsAlreadyOut
                && (product.Status != Domain.Catalog.ProductStatus.Active
                    || productBranches.TryGetValue(item.ProductId, out var outBranch) && !outBranch.IsAvailableForSale);
            if (stoppedWhileOut)
            {
                reviewFlags.Add($"الصنف '{product.Name}' انوقف بيعه والطلب مع السائق - انسجّل لأن البضاعة طلعت.");
            }

            if (!stoppedWhileOut && product.Status != Domain.Catalog.ProductStatus.Active)
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.BusinessRule("Sale.ProductNotActive", $"الصنف '{product.Name}' موقوف وما بينباع."));
            }

            if (!units.TryGetValue(item.ProductUnitId, out var unit))
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.NotFound("Sale.UnitNotFound", "في وحدة بالفاتورة مش موجودة."));
            }

            if (unit.ProductId != item.ProductId)
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.Validation("Sale.UnitProductMismatch", $"الوحدة المختارة مش تابعة للصنف '{product.Name}'."));
            }

            if (!productBranches.TryGetValue(item.ProductId, out var productBranch))
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.BusinessRule(
                        "Sale.ProductNotPricedAtBranch",
                        $"الصنف '{product.Name}' ما إله سعر بهالفرع. اربطه بالفرع وحدد سعره من دليل الأصناف."));
            }

            if (!stoppedWhileOut && !productBranch.IsAvailableForSale)
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.BusinessRule("Sale.ProductNotAvailableAtBranch", $"الصنف '{product.Name}' مش متاح للبيع بهالفرع."));
            }

            if (product.IsBatchTracked && item.ProductBatchId is null)
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.Validation("Sale.BatchRequired", $"الصنف '{product.Name}' متتبَّع بالدفعات: لازم تحدد الدفعة."));
            }

            if (!product.IsBatchTracked && item.ProductBatchId is not null)
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.Validation("Sale.BatchNotApplicable", $"الصنف '{product.Name}' مش متتبَّع بالدفعات، فما بينحدد إله دفعة."));
            }

            // Price derived server-side. See the PRICING ASSUMPTION and OFFLINE PRICE notes.
            var baseSellingPrice = productBranch.SellingPrice;
            if (atCost is null && item.CatalogVersion is { } itemCatalogVersion
                && PriceAtCatalogVersion(appliedPriceChanges, productBranch.Id, itemCatalogVersion) is { } offlinePrice
                && offlinePrice != productBranch.SellingPrice)
            {
                baseSellingPrice = offlinePrice;
                if (offlinePriceFlaggedProducts.Add(item.ProductId))
                {
                    reviewFlags.Add(
                        $"المنتج '{product.Name}' انباع بسعر نسخة الكاشير الأوفلاين ({offlinePrice:0.000}) " +
                        $"بدل السعر الحالي ({productBranch.SellingPrice:0.000}) - بيع قبل ما توصله الأسعار الجديدة.");
                }
            }

            var unitPrice = baseSellingPrice * unit.ConversionFactorToBase;

            // تكلفة الوحدة وقت البيع - راجع تعليق PROFIT ASSUMPTION فوق.
            decimal? unitCostSnapshotBaseUnit = item.ProductBatchId is { } batchId
                ? (batchUnitCosts.TryGetValue(batchId, out var batchCost) ? batchCost : null)
                : (weightedAverageCosts.TryGetValue(item.ProductId, out var avgCost) ? avgCost : null);

            // صنف بلا تكلفة معروفة: تكلفة تقديرية من سعر البيع بدل الاستبعاد (قرار صاحب المشروع 27/10/2026)، ومعلَّمة. السحب بسعر
            // التكلفة (atCost) ما بياخد تقدير أبدًا - بيضل مرفوض تحت.
            var isCostEstimated = false;
            if (unitCostSnapshotBaseUnit is null && atCost is null)
            {
                unitCostSnapshotBaseUnit = EstimatedCost.FromSellingPrice(baseSellingPrice, estimatedMarginPercent);
                isCostEstimated = unitCostSnapshotBaseUnit is not null;
            }

            decimal? unitCostSnapshot = unitCostSnapshotBaseUnit is { } costBaseUnit
                ? costBaseUnit * unit.ConversionFactorToBase
                : null;

            if (atCost is not null)
            {
                // السعر = التكلفة، والتكلفة المسجّلة = نفس الرقم بالضبط - ربح هالسطر صفر بالكشف (لموظف: ربحه بس النسبة المزادة).
                if (unitCostSnapshotBaseUnit is not { } atCostBase)
                {
                    return Result.Failure<CompleteSaleResponse>(
                        Error.BusinessRule(
                            "Sale.AtCostNoCostHistory",
                            $"المنتج '{product.Name}' ما إله تكلفة معروفة (ما في فاتورة شراء مستلمة إله) - ما بينفع ينسحب بسعر التكلفة."));
                }

                unitPrice = SaleUnitCosts.AtCostUnitPrice(atCostBase, unit.ConversionFactorToBase, atCostMarkup);
                unitCostSnapshot = SaleUnitCosts.AtCostUnitPrice(atCostBase, unit.ConversionFactorToBase);
            }

            var grossLineTotal = unitPrice * item.Quantity;

            // عرض الكمية (Promotion) - راجع تعليق PROMOTION ASSUMPTION فوق.
            // هذا حساب سعر تلقائي (زي سعر ProductBranch نفسه)، مش خصم يدوي
            // من الكاشير - ما يمر على PosPolicy إطلاقًا (معتمَد مسبقًا من
            // الأدمن وقت إنشاء العرض، لا قرار لحظي من الكاشير يحتاج مراجعة).
            decimal promotionAmount = 0m;
            Guid? promotionId = null;
            string? promotionTitleSnapshot = null;

            if (atCost is null && item.CatalogVersion is not null)
            {
                // سطر من الكاشير - OFFLINE PROMOTION فوق.
                if (item.PromotionId is { } claimedId)
                {
                    if (!claimedPromotions.TryGetValue(claimedId, out var claimed) || claimed.ProductId != item.ProductId)
                    {
                        return Result.Failure<CompleteSaleResponse>(Error.BusinessRule("Sale.PromotionInvalid",
                            $"العرض المطبّق على '{product.Name}' مش عرض لهالمنتج بهالفرع."));
                    }

                    var claimedOutcome = PromotionPricingCalculator.Calculate(
                        item.Quantity * unit.ConversionFactorToBase, baseSellingPrice, claimed.BundleQuantity, claimed.BundlePrice, claimed.MaxQuantityPerInvoice);
                    if (claimedOutcome.PromotionAmount > 0)
                    {
                        promotionAmount = claimedOutcome.PromotionAmount;
                        promotionId = claimed.PromotionId;
                        promotionTitleSnapshot = claimed.Title;
                        if (!claimed.IsActiveNow)
                        {
                            reviewFlags.Add(
                                $"'{product.Name}' انباع بعرض \"{claimed.Title}\" من الكاشير، والعرض مش شغّال لحظة وصول البيعة " +
                                "(خلص أو انوقف بالفرع) - غالبًا بيع أوفلاين قبل ما يوصله التغيير.");
                        }
                    }
                }
            }
            else if (atCost is null && promotionByProduct.TryGetValue(item.ProductId, out var promo))
            {
                var outcome = PromotionPricingCalculator.Calculate(
                    item.Quantity * unit.ConversionFactorToBase, baseSellingPrice, promo.BundleQuantity, promo.BundlePrice, promo.MaxQuantityPerInvoice);

                if (outcome.PromotionAmount > 0)
                {
                    promotionAmount = outcome.PromotionAmount;
                    promotionId = promo.PromotionId;
                    promotionTitleSnapshot = promo.Title;
                }
            }

            var netLineTotalAfterPromotion = grossLineTotal - promotionAmount;

            if (item.ManualDiscountAmount > 0)
            {
                if (item.ManualDiscountAmount > netLineTotalAfterPromotion)
                {
                    return Result.Failure<CompleteSaleResponse>(
                        Error.BusinessRule("Sale.DiscountExceedsLineTotal", $"الخصم على '{product.Name}' أكبر من مجموع السطر."));
                }

                // POLICY GATE — the first place IPosPolicyService actually
                // runs in anger. Decided instantly from cached settings; a
                // denial is a final answer, never a wait-for-manager state
                // (Architecture Review §13/§16.7).
                var decision = await _posPolicyService.EvaluateAsync(
                    PosOperation.ManualDiscount, item.ManualDiscountAmount, netLineTotalAfterPromotion, cancellationToken);

                if (!decision.IsAllowed)
                {
                    return Result.Failure<CompleteSaleResponse>(
                        Error.Forbidden("Sale.ManualDiscountDenied", decision.Reason ?? "Manual discount is not permitted."));
                }

                if (decision.RequiresReview && decision.Reason is not null)
                {
                    reviewFlags.Add(decision.Reason);
                }
            }

            resolvedLines.Add(new ResolvedSaleLine(
                item.ProductId,
                item.ProductUnitId,
                item.ProductBatchId,
                item.Quantity,
                item.Quantity * unit.ConversionFactorToBase,
                unitPrice,
                item.ManualDiscountAmount,
                promotionAmount,
                promotionId,
                promotionTitleSnapshot,
                unitCostSnapshot,
                isCostEstimated));
        }

        // --- 4. Totals, then the payment-completeness rule ---
        command = command with { InvoiceLevelDiscountAmount = MoneyInputPolicy.Round(command.InvoiceLevelDiscountAmount) };
        var itemsTotal = resolvedLines.Sum(l => l.LineTotal);
        // الكوبون على الباقي بعد أي خصم فاتورة يدوي (ما بيتجاوزه أبدًا)؛ صفر لأي بيع عادي.
        var couponAmount = coupon is null ? 0m : coupon.DiscountFor(Math.Max(0m, itemsTotal - command.InvoiceLevelDiscountAmount));
        if (coupon is not null)
        {
            coupon.AppliedAmount = couponAmount;
        }

        var invoiceTotal = itemsTotal - command.InvoiceLevelDiscountAmount - couponAmount;

        if (command.InvoiceLevelDiscountAmount > 0)
        {
            var decision = await _posPolicyService.EvaluateAsync(
                PosOperation.ManualDiscount, command.InvoiceLevelDiscountAmount, itemsTotal, cancellationToken);

            if (!decision.IsAllowed)
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.Forbidden("Sale.ManualDiscountDenied", decision.Reason ?? "Manual discount is not permitted."));
            }

            if (decision.RequiresReview && decision.Reason is not null)
            {
                reviewFlags.Add(decision.Reason);
            }
        }

        if (invoiceTotal < 0)
        {
            return Result.Failure<CompleteSaleResponse>(
                Error.BusinessRule("Sale.NegativeTotal", "الخصومات أكبر من مجموع الفاتورة."));
        }

        // كاشير بنسخة أقدم (أو بيعة أوفلاين بالطابور) بيبعت المجموع بلا تقريب الأسطر - نفس البيعة بالضبط، فبتتسكّر على مجموع
        // الفاتورة المقرّب بدل ما تعلق. أي فرق تاني بيضل ينرفض تحت.
        var unroundedTotal = resolvedLines.Sum(l => l.UnroundedLineTotal) - command.InvoiceLevelDiscountAmount - couponAmount;
        var payments = SettlePayments(command.Payments, unroundedTotal, invoiceTotal);
        var paymentsTotal = payments.Sum(p => p.Amount);

        // Overpayment is never allowed — Change given to the customer is a
        // till concern, not an invoice one (the invoice records what the
        // sale was worth and what was applied to it), and SaleInvoice.AddPayment
        // would reject it anyway; caught here explicitly for a clearer error.
        if (paymentsTotal > invoiceTotal)
        {
            return Result.Failure<CompleteSaleResponse>(
                Error.BusinessRule(
                    "Sale.PaymentsExceedTotal",
                    $"المدفوع {paymentsTotal:0.000} أكبر من مجموع الفاتورة {invoiceTotal:0.000}."));
        }

        // "بيع بالدين" (طلب صاحب المشروع الصريح 22/9/2026): تسوية ناقصة
        // مسموحة بس لو AllowCreditSale=true صراحة **و** زبون معروف
        // (CustomerId) - ما في طريقة نلاحق دين بلا هوية زبون. الباقي دين
        // متابَع ديناميكيًا عبر GetCustomerDebtsQuery، ويُسدَّد لاحقًا عبر
        // RecordSaleInvoicePaymentCommand. غير هيك: تسوية كاملة إلزامية زي قبل.
        if (paymentsTotal < invoiceTotal && atCost is { DeductFromShare: false })
        {
            return Result.Failure<CompleteSaleResponse>(
                Error.BusinessRule(
                    "Sale.PaymentsDoNotSettleTotal",
                    $"المدفوع {paymentsTotal:0.000} أقل من قيمة السحب بسعر التكلفة {invoiceTotal:0.000}."));
        }

        // "اخصمها مني": بلا أي دفع، المبلغ كله بيضل مفتوح على الفاتورة (دين على الشريك).
        if (paymentsTotal < invoiceTotal && atCost is null)
        {
            if (command.AllowCreditSale && command.CustomerId is null)
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.BusinessRule(
                        "Sale.CreditSaleRequiresCustomer",
                        "البيع بالدين يحتاج زبون مسجَّل."));
            }

            if (!command.AllowCreditSale)
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.BusinessRule(
                        "Sale.PaymentsDoNotSettleTotal",
                        $"المدفوع {paymentsTotal:0.000} ما بيساوي مجموع الفاتورة {invoiceTotal:0.000}."));
            }
        }

        // --- 5. Payment methods must exist and be active ---
        var paymentMethodIds = payments.Select(p => p.PaymentMethodId).Distinct().ToList();
        var paymentMethods = await _context.PaymentMethods.AsNoTracking()
            .Where(pm => paymentMethodIds.Contains(pm.Id))
            .Select(pm => new { pm.Id, pm.Name, pm.IsActive, pm.AffectsCashDrawer, pm.RequiresExternalReference })
            .ToDictionaryAsync(pm => pm.Id, cancellationToken);

        foreach (var payment in payments)
        {
            if (!paymentMethods.TryGetValue(payment.PaymentMethodId, out var method))
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.NotFound("Sale.PaymentMethodNotFound", "طريقة الدفع مش موجودة."));
            }

            // Deactivated methods disappear from the cashier's choices but
            // historical invoices keep showing them (§16.11) — this check
            // governs NEW payments only.
            if (!method.IsActive)
            {
                return Result.Failure<CompleteSaleResponse>(
                    Error.BusinessRule("Sale.PaymentMethodInactive", $"طريقة الدفع '{method.Name}' موقوفة."));
            }

        }

        // فيزا/كليك بلا رقم مرجع: البيعة صارت والزبون دفع (شاشة الكاشير ما فيها خانة للرقم أصلًا، فكل بيعة فيزا كانت تنرفض وتعلق بالطابور).
        // بتنقبل، والمرجع بينكتب "غير مسجّل" عشان يبين بالمطابقة.
        payments = payments
            .Select(p => paymentMethods[p.PaymentMethodId].RequiresExternalReference && string.IsNullOrWhiteSpace(p.ExternalReference)
                ? p with { ExternalReference = MissingExternalReference }
                : p)
            .ToList();

        // --- 6. حجز رقم الفاتورة (يلتزم بشكل مستقل عن باقي المعاملة، §4) ---
        var invoiceNumber = await _documentNumberGenerator.GetNextNumberAsync(
            command.BranchId, DocumentType.SaleInvoice, cancellationToken);

        var actorUserId = _currentUser.UserId ?? User.SystemUserId;
        if (command.SoldByUserId is { } seller && seller != actorUserId
            && await _context.UserBranches.AsNoTracking().AnyAsync(ub => ub.UserId == seller && ub.BranchId == command.BranchId, cancellationToken))
        {
            actorUserId = seller;
        }

        // قراءة إعداد "السماح بالمخزون السالب" مرة وحدة قبل بداية المعاملة.
        // القرار: البيع ما يتوقف أبدًا بسبب نقص المخزون بالنظام (البضاعة
        // ممكن تكون وصلت فعليًا والفاتورة لسه ما دخلت)، إلا لو الأدمن طفّى
        // هذا الإعداد صراحة.
        var allowNegativeStock = await _settingsProvider.GetBoolAsync(
            InventorySettingsKeys.AllowNegativeStock, defaultValue: true, cancellationToken);

        // --- 7. الجزء الذري: كل هذا بمعاملة قاعدة بيانات واحدة ---
        var result = await _transactionalExecutor.ExecuteAsync<CompleteSaleResponse>(async ct =>
        {
            // نخصم المخزون أول شي — هو العملية الأكثر احتمالًا للفشل، وفشلها
            // قبل أي إضافات بيخلي التراجع (rollback) رخيص وسريع.
            // ترتيب قفل ثابت (صنف ← دفعة): بيعتين متزامنتين بنفس الصنفين بترتيب مختلف بالسلة (A: س،ص — B: ص،س) كانتا تتقفلان
            // ببعض (deadlock) فتنهار الضحية بـ500 بعد 6 إعادات أوتوماتيكية - انمسكت بعاصفة 8 كاشيرات (22/10/2026).
            foreach (var line in resolvedLines.OrderBy(l => l.ProductId).ThenBy(l => l.ProductBatchId))
            {
                var outcome = await _stockOperations.TryDecreaseAsync(
                    line.ProductId, command.BranchId, line.ProductBatchId, line.QuantityBase,
                    allowNegativeStock, ct);

                switch (outcome)
                {
                    case StockDecrementOutcome.Succeeded:
                        // المسار الطبيعي — ما في شي إضافي مطلوب.
                        break;

                    case StockDecrementOutcome.SucceededWentNegative:
                        // البيع كمل عادي، بس نعلّمه للمراجعة الإدارية لاحقًا —
                        // نفس فلسفة الخصم اليدوي المرتفع: نسمح، بس نخلّيه
                        // مرئي، بلا ما نوقف الكاشير أو نطلب موافقة فورية.
                        reviewFlags.Add(
                            $"المنتج '{products[line.ProductId].Name}' بيع برصيد سالب بالمخزون (الكمية بالنظام غير كافية).");
                        break;

                    case StockDecrementOutcome.Failed:
                        // هذا بيصير بس لو إعداد AllowNegativeStock مطفي —
                        // رجعنا للسلوك الأصلي (المنع الافتراضي).
                        var productName = products[line.ProductId].Name;
                        return Result.Failure<CompleteSaleResponse>(
                            Error.BusinessRule(
                                "Sale.InsufficientStock",
                                $"المخزون غير كافٍ للمنتج '{productName}' بهذا الفرع."));

                    default:
                        throw new InvalidOperationException($"قيمة StockDecrementOutcome غير متوقعة: {outcome}");
                }
            }

            // وقت الحركات بعد أقفال المخزون: بيعة استنّت قفل أكتر من مهلة التقفيل كانت بتنختم بوقت قديم وما بتنحسب بأي وردية.
            var occurredAtUtc = _dateTimeProvider.UtcNow;

            var invoice = new SaleInvoice(
                command.BranchId, invoiceNumber, command.ClientRequestId,
                linkedCustomerId, customerName, customerPhone);

            invoice.SetSaleTime(saleTime.SaleTimeUtc, occurredAtUtc);
            if (actorUserId != (_currentUser.UserId ?? User.SystemUserId))
            {
                invoice.SetSoldBy(actorUserId);
            }

            if (atCost is not null)
            {
                invoice.MarkAsAtCostWithdrawal(atCost.DeductFromShare, atCost.EmployeeId);
            }

            var movements = new List<StockMovement>();

            foreach (var line in resolvedLines)
            {
                // DiscountId is null: an ad-hoc checkout discount, which is
                // precisely how the manual-discount report identifies it
                // (§13.6) — the absence of a rule reference IS the signal.
                var invoiceItem = invoice.AddItem(
                    line.ProductId, line.ProductUnitId, line.Quantity,
                    line.UnitPrice, line.ManualDiscountAmount, discountId: null,
                    line.PromotionAmount, line.PromotionId, line.PromotionTitleSnapshot,
                    line.UnitCostSnapshot, line.IsCostEstimated);

                movements.Add(new StockMovement(
                    line.ProductId,
                    command.BranchId,
                    line.ProductUnitId,
                    line.ProductBatchId,
                    line.QuantityBase,
                    MovementType.SaleOut,
                    reason: null,
                    occurredAtUtc,
                    actorUserId,
                    StockMovementReferenceType.SaleInvoiceItem,
                    invoiceItem.Id));
            }

            if (command.InvoiceLevelDiscountAmount + couponAmount > 0)
            {
                invoice.ApplyInvoiceLevelDiscount(discountId: null, command.InvoiceLevelDiscountAmount + couponAmount);
            }

            var cashMovements = new List<CashDrawerLog>();

            foreach (var paymentDto in payments)
            {
                // AddPayment enforces the over-payment invariant in-memory
                // (TotalPaidAmount + amount <= TotalAmount). For a sale built
                // in one shot like this, that is sufficient and authoritative
                // — the invoice does not exist concurrently anywhere else
                // yet. The raw conditional UPDATE guard described in §16.8
                // becomes the operative one when payments are added to an
                // already-persisted invoice, which is a later use case.
                var payment = invoice.AddPayment(
                    paymentDto.PaymentMethodId,
                    paymentDto.Amount,
                    actorUserId,
                    command.BranchId,
                    paymentDto.ExternalReference,
                    paymentDto.ClientRequestId);

                // Cash impact is decided by the payment method's BEHAVIOUR
                // flag, never by its name or code (§16.2).
                if (paymentMethods[paymentDto.PaymentMethodId].AffectsCashDrawer)
                {
                    cashMovements.Add(new CashDrawerLog(
                        command.BranchId,
                        CashDrawerMovementType.SaleCashIn,
                        paymentDto.Amount,
                        // References the specific payment, not the invoice —
                        // this is what makes the audit chain
                        // SaleInvoice → SaleInvoicePayment → CashDrawerLog
                        // precise rather than stopping at the header (§16.6).
                        CashDrawerReferenceType.SaleInvoicePayment,
                        payment.Id,
                        actorUserId,
                        occurredAtUtc));
                }
            }

            _context.SaleInvoices.Add(invoice);
            _context.StockMovements.AddRange(movements);
            _context.CashDrawerLogs.AddRange(cashMovements);

            if (command.PreparedOrderId is { } preparedOrderId)
            {
                var preparedOrder = await _context.SuspendedSales
                    .FirstOrDefaultAsync(o => o.Id == preparedOrderId && o.Status == SuspendedSaleStatus.Open, ct);
                preparedOrder?.Complete(invoice.Id, occurredAtUtc);
            }

            await _context.SaveChangesAsync(ct);

            var response = new CompleteSaleResponse(
                invoice.Id, invoice.InvoiceNumber, invoice.TotalAmount, invoice.TotalPaidAmount,
                WasReplay: false, reviewFlags);
            if (afterSaved is not null && await afterSaved(response, ct) is { IsFailure: true } rejected)
            {
                return Result.Failure<CompleteSaleResponse>(rejected.Error!);
            }

            return Result.Success(response);
        }, cancellationToken);

        // === إرسال تنبيه بعد التزام المعاملة فعليًا، لا أثناءها ===
        // بالضبط حسب التحذير الموثَّق بـNotificationDispatcher — لو أرسلنا
        // من جوّا الـdelegate فوق وصار rollback بعدها لسبب لاحق، كان رح
        // يوصل تنبيه حقيقي عن بيعة ما التزمت فعليًا بقاعدة البيانات.
        if (result.IsSuccess && result.Value.ReviewFlags.Count > 0)
        {
            var flagsText = string.Join("\n- ", result.Value.ReviewFlags);
            await _notificationDispatcher.NotifyAsync(
                $"مراجعة مطلوبة — فاتورة {result.Value.InvoiceNumber}",
                $"- {flagsText}",
                cancellationToken,
                link: $"/sales?search={Uri.EscapeDataString(result.Value.InvoiceNumber)}");
        }

        // بيعة أوفلاين وصلت متأخرة ووقتها الفعلي بشهر نزل كشفه = الكشف ما شملها، فبينعلّم قديم (ثغرة #6). مش لبيع بوقت الوصول
        // (ما بينزل كشف لشهر لسا ما خلص)، ولا لإعادة إرسال نفس البيعة.
        // (فرق دقيقتين تحت = بيع أونلاين عادي، ما بنكلّف كل بيعة استعلام كشوف).
        if (result.IsSuccess && !result.Value.WasReplay && command.OccurredAtUtc is not null
            && saleTime.SaleTimeUtc < _dateTimeProvider.UtcNow.AddMinutes(-2))
        {
            await PartnerStatementStaleness.MarkLateSaleAsync(
                _context, _notificationDispatcher, _dateTimeProvider.UtcNow, command.BranchId, saleTime.SaleTimeUtc,
                result.Value.InvoiceNumber, result.Value.TotalAmount, cancellationToken);
        }

        return result;
    }

    public const string MissingExternalReference = "غير مسجّل";

    private static IReadOnlyList<CompleteSalePaymentDto> SettlePayments(
        IReadOnlyList<CompleteSalePaymentDto> payments, decimal unroundedTotal, decimal invoiceTotal)
    {
        var sent = payments.Sum(p => p.Amount);
        var rounded = payments.Select(p => p with { Amount = MoneyInputPolicy.Round(p.Amount) }).ToList();
        if (rounded.Count > 0 && (sent == unroundedTotal || sent == MoneyInputPolicy.Round(unroundedTotal)))
        {
            var largest = rounded.IndexOf(rounded.MaxBy(p => p.Amount)!);
            rounded[largest] = rounded[largest] with { Amount = rounded[largest].Amount + invoiceTotal - rounded.Sum(p => p.Amount) };
        }

        return rounded.Where(p => p.Amount > 0).ToList();
    }

    private sealed record AppliedPriceChange(Guid ProductBranchId, long Version, decimal PreviousPrice, decimal RequestedPrice);

    /// <summary>
    /// السعر اللي كان عند نسخة كتالوج معيّنة: السعر الجديد لآخر تغيير ≤ النسخة، أو (لو ما في)
    /// السعر القديم لأول تغيير بعدها. null = ما في أي تغيير بعد النسخة، يعني سعرها هو الحالي.
    /// </summary>
    private static decimal? PriceAtCatalogVersion(List<AppliedPriceChange> changes, Guid productBranchId, long catalogVersion)
    {
        var forBranch = changes.Where(c => c.ProductBranchId == productBranchId).ToList();
        var firstUnseen = forBranch.Where(c => c.Version > catalogVersion).MinBy(c => c.Version);
        if (firstUnseen is null)
        {
            return null;
        }

        var lastSeen = forBranch.Where(c => c.Version <= catalogVersion).MaxBy(c => c.Version);
        return lastSeen?.RequestedPrice ?? firstUnseen.PreviousPrice;
    }

    private sealed record ClaimedPromotion(
        Guid PromotionId, Guid ProductId, string Title, int BundleQuantity, decimal BundlePrice, decimal? MaxQuantityPerInvoice, bool IsActiveNow);

    private sealed record ResolvedSaleLine(
        Guid ProductId,
        Guid ProductUnitId,
        Guid? ProductBatchId,
        decimal Quantity,
        decimal QuantityBase,
        decimal UnitPrice,
        decimal ManualDiscountAmount,
        decimal PromotionAmount,
        Guid? PromotionId,
        string? PromotionTitleSnapshot,
        decimal? UnitCostSnapshot,
        bool IsCostEstimated = false)
    {
        public decimal LineTotal => SaleInvoiceItem.LineTotalOf(Quantity, UnitPrice, ManualDiscountAmount, PromotionAmount);
        public decimal UnroundedLineTotal => (UnitPrice * Quantity) - ManualDiscountAmount - PromotionAmount;
    }
}

/// <summary>خصم كوبون طلب (راجع HandleOrderWithCouponAsync) - AppliedAmount = الخصم الفعلي اللي انطبق.</summary>
public sealed class CouponSaleDiscount
{
    public CouponSaleDiscount(Func<decimal, decimal> discountFor)
    {
        DiscountFor = discountFor;
    }

    public Func<decimal, decimal> DiscountFor { get; }

    public decimal AppliedAmount { get; internal set; }
}
