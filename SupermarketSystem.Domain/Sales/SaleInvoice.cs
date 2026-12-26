using SupermarketSystem.Domain.Common;
using SupermarketSystem.Domain.Payments;

namespace SupermarketSystem.Domain.Sales;

/// <summary>
/// Valid transitions (Architecture Review §13.1): Completed -> Voided
/// (only while TotalReturnedAmount is zero), Completed -> PartiallyReturned,
/// Completed/PartiallyReturned -> FullyReturned. No transition leaves
/// Voided or FullyReturned. There is no persisted Draft state — per the
/// "operational continuity" principle, a SaleInvoice is created directly as
/// Completed; the in-progress cart phase is SuspendedSale, not a Draft
/// SaleInvoice row.
/// </summary>
public enum SaleInvoiceStatus
{
    Completed = 1,
    Voided = 2,
    PartiallyReturned = 3,
    FullyReturned = 4
}

public enum VoidReason
{
    CashierError = 1,
    CustomerCancelled = 2,
    SystemError = 3,
    Other = 4
}

/// <summary>
/// Aggregate root, branch-owned, transaction-owned. Once created (always as
/// Completed — see SaleInvoiceStatus remarks), its financial content is
/// permanently fixed (Architecture Review §15): Items' Quantity /
/// UnitPriceSnapshot / DiscountSnapshot / LineTotal, TotalAmount, and every
/// Payment row never change. The only things that change afterward are the
/// explicitly enumerated fields below (Status, Voided*, TotalReturnedAmount,
/// TotalPaidAmount, and SaleInvoiceItem.QuantityReturned) — each one a
/// projection of an immutable event elsewhere (a return completing, a void
/// being recorded), never a direct edit. InvoiceNumber is reserved via
/// BranchDocumentSequence (DocumentType.SaleInvoice) — never MAX+1, never a
/// global IDENTITY (Architecture Review §4).
/// </summary>
public class SaleInvoice : AuditableEntity, IBranchOwned, IHasRowVersion
{
    public Guid BranchId { get; private set; }
    public string InvoiceNumber { get; private set; } = null!;

    /// <summary>
    /// Client-generated idempotency key, unique-indexed (Architecture Review
    /// §16). This is what makes a double-clicked "complete sale" button or a
    /// network-retried request resolve to ONE invoice instead of two.
    ///
    /// Note this is a separate guarantee from SaleInvoicePayment.ClientRequestId:
    /// that one prevents a duplicate *payment* line, this one prevents a
    /// duplicate *sale*. A sale with no payments at all (fully discounted,
    /// or an account sale) would otherwise have no idempotency protection.
    /// </summary>
    public Guid ClientRequestId { get; private set; }

    public Guid? CustomerId { get; private set; }
    public string? CustomerNameSnapshot { get; private set; }
    public string? CustomerPhoneSnapshot { get; private set; }
    public SaleInvoiceStatus Status { get; private set; }
    public decimal TotalAmount { get; private set; }

    /// <summary>Optional whole-order discount rule reference, for traceability only (SetNull on delete) — §13.6.</summary>
    public Guid? DiscountId { get; private set; }
    public decimal DiscountAmountSnapshot { get; private set; }

    /// <summary>Guarded running counter — see §16.8. Never derived-and-displayed only; it's the subject of the over-payment atomicity guard.</summary>
    public decimal TotalPaidAmount { get; private set; }

    /// <summary>Guarded running counter, mirrors TotalPaidAmount — see §13.2.</summary>
    public decimal TotalReturnedAmount { get; private set; }

    /// <summary>المصاري اللي رجعت فعليًا للزبون بالإرجاعات (أقل من TotalReturnedAmount لو جزء منها نقّص دينه).</summary>
    public decimal TotalRefundedAmount { get; private set; }

    /// <summary>
    /// الباقي على الفاتورة: صافيها بعد المرتجع ناقص صافي المدفوع بعد المسترجع. الإرجاع بينقّص الدين لحاله (قرار صاحب المشروع 23/12/2026).
    /// الاستعلامات (GetCustomerDebts، LookupCreditCustomer، PartnerLedger، EmployeeBalances) بتكتب نفس المعادلة.
    /// </summary>
    public decimal RemainingDebt => Status == SaleInvoiceStatus.Voided
        ? 0m
        : Math.Max(0m, TotalAmount - TotalReturnedAmount - TotalPaidAmount + TotalRefundedAmount);

    public DateTime? VoidedAtUtc { get; private set; }
    public Guid? VoidedByUserId { get; private set; }
    public VoidReason? VoidReason { get; private set; }
    public string? VoidNotes { get; private set; }

    /// <summary>
    /// علامة "راجعتها" الإدارية — نفس نمط ReturnInvoice.ReviewedAtUtc
    /// بالضبط. تُضاف *بعد* اكتمال العملية (هون: الإلغاء) بوقت، ولا تغيّر
    /// أي شي مالي ولا حالة الفاتورة نفسها. الفاتورة تضل ظاهرة كملغاة
    /// للأبد؛ هذي بس معلومة إضافية إن صاحب المحل شافها وراجعها (راجع
    /// GetPendingReviewsQuery - صفحة المراجعات).
    /// </summary>
    public DateTime? ReviewedAtUtc { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }

    /// <summary>
    /// سحب بضاعة لصاحب المحل/شريك بسعر التكلفة (28/9/2026) - كل سطر سعره = UnitCostSnapshot،
    /// فربح هالفاتورة صفر بالكشف تلقائيًا. الشخص = CreatedByUserId (هو اللي سجّلها من حسابه).
    /// </summary>
    public bool IsAtCostWithdrawal { get; private set; }

    /// <summary>
    /// "اخصمها مني": بلا دفع، المبلغ المتبقي (TotalAmount - TotalPaidAmount) دين على الشريك لحد ما
    /// تنبني وحدة الشركاء وينخصم من نصيبه. false = دفع حقها (كاش/طريقة دفع عادية).
    /// </summary>
    public bool IsDeductedFromShare { get; private set; }

    /// <summary>بيع لموظف (23/12/2026). مع IsDeductedFromShare = بينخصم من راتبه (داخل بـEmployeeBalances)، مش من نصيب شريك.</summary>
    public Guid? EmployeeId { get; private set; }

    /// <summary>
    /// وقت وصول البيعة للسيرفر (بند 22). CreatedAtUtc = وقت البيع الفعلي عند الكاشير (الأوفلاين بيختمه بساعة موثوقة)؛
    /// الاثنين نفس الشي لبيعة أونلاين عادية. null = فاتورة قديمة (قبل هالعمود، CreatedAtUtc كان وقت الوصول).
    /// </summary>
    public DateTime? ReceivedAtUtc { get; private set; }

    // غير مخزَّن: وقت البيع اللي لازم يختمه SetCreationAudit بدل وقت الحفظ (راجع SetSaleTime).
    private DateTime? _saleTimeOverrideUtc;
    private Guid? _soldByOverride;

    public byte[]? RowVersion { get; private set; }

    private readonly List<SaleInvoiceItem> _items = new();
    public IReadOnlyCollection<SaleInvoiceItem> Items => _items.AsReadOnly();

    private readonly List<SaleInvoicePayment> _payments = new();
    public IReadOnlyCollection<SaleInvoicePayment> Payments => _payments.AsReadOnly();

    private SaleInvoice() { } // EF Core

    /// <summary>
    /// بند 22: بيعة أوفلاين وصلت متأخرة - CreatedAtUtc (اللي كل التقارير والشهر والوردية بتعتمد عليه) = وقت البيع الفعلي،
    /// مش وقت الحفظ. بتنادى قبل الحفظ؛ SetCreationAudit (من الـinterceptor) هو اللي بيطبّقه. وقت الوصول بيتحفظ بـReceivedAtUtc.
    /// </summary>
    public void SetSaleTime(DateTime saleTimeUtc, DateTime receivedAtUtc)
    {
        _saleTimeOverrideUtc = saleTimeUtc;
        ReceivedAtUtc = receivedAtUtc;
    }

    /// <summary>بيعة من طابور الأوفلاين بعتها كاشير تاني: CreatedByUserId = اللي باعها. مين بعتها فعلًا بيضل بسجل التدقيق (AuditLog).</summary>
    public void SetSoldBy(Guid userId) => _soldByOverride = userId;

    public override void SetCreationAudit(DateTime utcNow, Guid? userId)
    {
        base.SetCreationAudit(_saleTimeOverrideUtc ?? utcNow, _soldByOverride ?? userId);
        ReceivedAtUtc ??= utcNow;
    }

    public SaleInvoice(Guid branchId, string invoiceNumber, Guid clientRequestId, Guid? customerId, string? customerNameSnapshot, string? customerPhoneSnapshot)
    {
        if (clientRequestId == Guid.Empty)
        {
            throw new DomainException("رقم العملية ناقص. حدّث الصفحة وجرّب مرة تانية.");
        }

        BranchId = branchId;
        InvoiceNumber = invoiceNumber;
        ClientRequestId = clientRequestId;
        CustomerId = customerId;
        CustomerNameSnapshot = customerNameSnapshot;
        CustomerPhoneSnapshot = customerPhoneSnapshot;
        Status = SaleInvoiceStatus.Completed;
        TotalAmount = 0;
        TotalPaidAmount = 0;
        TotalReturnedAmount = 0;
    }

    public SaleInvoiceItem AddItem(
        Guid productId, Guid productUnitId, decimal quantity, decimal unitPriceSnapshot, decimal discountSnapshot, Guid? discountId,
        decimal promotionAmount = 0m, Guid? promotionId = null, string? promotionTitleSnapshot = null, decimal? unitCostSnapshot = null,
        bool isCostEstimated = false)
    {
        var item = new SaleInvoiceItem(
            Id, productId, productUnitId, quantity, unitPriceSnapshot, discountSnapshot, discountId,
            promotionAmount, promotionId, promotionTitleSnapshot, unitCostSnapshot, isCostEstimated);
        _items.Add(item);
        TotalAmount += item.LineTotal;
        return item;
    }

    /// <summary>
    /// صافي كل سطر = حصته من اللي على الزبون فعلًا: LineTotal (بعد خصم السطر والعرض) موزّع عليه خصم الفاتورة والكوبون
    /// بالتناسب. التوزيع تراكمي، فمجموع الصوافي = TotalAmount بالضبط بلا فرق تقريب.
    /// </summary>
    public IReadOnlyDictionary<Guid, decimal> NetLineTotals()
    {
        var subtotal = _items.Sum(i => i.LineTotal);
        if (subtotal == TotalAmount || subtotal <= 0)
        {
            return _items.ToDictionary(i => i.Id, i => i.LineTotal);
        }

        var result = new Dictionary<Guid, decimal>();
        decimal cumulative = 0, allocated = 0;
        var ordered = _items.OrderBy(i => i.Id).ToList();
        for (var index = 0; index < ordered.Count; index++)
        {
            cumulative += ordered[index].LineTotal;
            var upToHere = index == ordered.Count - 1 ? TotalAmount : RoundMoney(cumulative * TotalAmount / subtotal);
            result[ordered[index].Id] = upToHere - allocated;
            allocated = upToHere;
        }

        return result;
    }

    /// <summary>
    /// قيمة إرجاع كمية من سطر = الفرق بين قيمة (المرجَّع بعد هالعملية) و(المرجَّع قبلها) من صافي السطر - فالإرجاع على دفعات
    /// مجموعه بيساوي المدفوع بالضبط. الشاشات (الويب والكاشير) بتحسب بنفس المعادلة.
    /// </summary>
    public static decimal ReturnValue(decimal netLineTotal, decimal quantity, decimal alreadyReturned, decimal returning)
    {
        decimal ValueOf(decimal returned) => returned >= quantity ? netLineTotal : RoundMoney(netLineTotal * returned / quantity);
        return ValueOf(alreadyReturned + returning) - ValueOf(alreadyReturned);
    }

    private static decimal RoundMoney(decimal value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);

    public void MarkAsAtCostWithdrawal(bool deductFromShare, Guid? employeeId = null)
    {
        EmployeeId = employeeId;
        IsAtCostWithdrawal = true;
        IsDeductedFromShare = deductFromShare;
    }

    public void ApplyInvoiceLevelDiscount(Guid? discountId, decimal discountAmountSnapshot)
    {
        DiscountId = discountId;
        DiscountAmountSnapshot = discountAmountSnapshot;
        TotalAmount -= discountAmountSnapshot;
    }

    /// <summary>
    /// In-memory guard for the common single-transaction "build the whole
    /// invoice graph, then save once" path. For payments added incrementally
    /// against an already-persisted invoice, Infrastructure additionally
    /// enforces this with a raw atomic conditional UPDATE
    /// (TotalPaidAmount + @amount &lt;= TotalAmount) — see §16.8 — which is
    /// what actually protects against concurrent double-submission; this
    /// method is defense in depth, not the sole enforcement point.
    /// </summary>
    public SaleInvoicePayment AddPayment(Guid paymentMethodId, decimal amount, Guid userId, Guid branchId, string? externalReference, Guid clientRequestId)
    {
        if (TotalPaidAmount - TotalRefundedAmount + amount > TotalAmount - TotalReturnedAmount)
        {
            throw new DomainException("المبلغ أكبر من الباقي على الفاتورة.");
        }

        var payment = new SaleInvoicePayment(Id, paymentMethodId, amount, userId, branchId, externalReference, clientRequestId);
        _payments.Add(payment);
        TotalPaidAmount += amount;
        return payment;
    }

    /// <summary>
    /// Called by the return-completion workflow after a ReturnInvoice for
    /// this sale has been recorded — transitions Status and increments
    /// TotalReturnedAmount together. The per-item QuantityReturned guard
    /// (SaleInvoiceItem.RecordReturn) is applied per line before this is
    /// called for the header total.
    /// </summary>
    public void RegisterReturn(decimal returnedAmount, decimal refundedAmount, bool allItemsFullyReturned)
    {
        if (Status is SaleInvoiceStatus.Voided or SaleInvoiceStatus.FullyReturned)
        {
            throw new DomainException("ما بصير إرجاع على هالفاتورة (ملغاة أو مرتجعة بالكامل).");
        }

        TotalReturnedAmount += returnedAmount;
        TotalRefundedAmount += refundedAmount;
        Status = allItemsFullyReturned ? SaleInvoiceStatus.FullyReturned : SaleInvoiceStatus.PartiallyReturned;
    }

    /// <summary>
    /// Void permitted only from Completed with zero returns recorded yet —
    /// flagged assumption, Architecture Review §13.1.
    /// </summary>
    /// <summary>
    /// يعكس دفعة مكتملة *وينقص العدّاد بنفس العملية* — مقصود يكون على
    /// مستوى الـaggregate لا على SaleInvoicePayment مباشرة.
    ///
    /// السبب: الثابت الموثّق بالتصميم (§16.8) هو
    /// "مجموع الدفعات المكتملة == TotalPaidAmount". لو استدعى أي كود
    /// payment.Reverse() لحاله (وهي public)، الدفعة بتصير Reversed بينما
    /// TotalPaidAmount بيضل على قيمته القديمة — كسر صامت للثابت، ما بيبان
    /// إلا بتقرير غلط بعدين. هذا الميثود بيضمن إنه ما في طريقة تعكس دفعة
    /// بلا ما تحدّث العدّاد، لأنه الاثنين هون بنفس المكان.
    /// </summary>
    public void ReversePayment(Guid paymentId, Guid reversedByUserId, DateTime reversedAtUtc, string reason)
    {
        var payment = _payments.FirstOrDefault(p => p.Id == paymentId)
            ?? throw new DomainException("الدفعة مش لهالفاتورة.");

        payment.Reverse(reversedByUserId, reversedAtUtc, reason);
        TotalPaidAmount -= payment.Amount;
    }

    public void Void(Guid voidedByUserId, DateTime voidedAtUtc, VoidReason reason, string? notes)
    {
        if (Status != SaleInvoiceStatus.Completed)
        {
            throw new DomainException("الإلغاء لفاتورة مكتملة بلا أي إرجاع بس.");
        }

        if (TotalReturnedAmount > 0)
        {
            throw new DomainException("فاتورة عليها إرجاع ما بتنلغى - كمّل إرجاع الباقي.");
        }

        Status = SaleInvoiceStatus.Voided;
        VoidedAtUtc = voidedAtUtc;
        VoidedByUserId = voidedByUserId;
        VoidReason = reason;
        VoidNotes = notes;
    }

    /// <summary>
    /// تُستدعى مرة وحدة فقط — إعادة وضع العلامة على فاتورة مُراجَعة أصلًا
    /// بترفض، عشان تاريخ/منفِّذ المراجعة الأصلي ما ينكتب فوقه بالغلط
    /// (نفس نمط ReturnInvoice.MarkReviewed بالضبط).
    /// </summary>
    public void MarkReviewed(Guid reviewedByUserId, DateTime reviewedAtUtc)
    {
        if (ReviewedAtUtc is not null)
        {
            throw new DomainException("الفاتورة هاي انراجعت من قبل.");
        }

        ReviewedByUserId = reviewedByUserId;
        ReviewedAtUtc = reviewedAtUtc;
    }
}

/// <summary>
/// Child of the SaleInvoice aggregate. Quantity / UnitPriceSnapshot /
/// DiscountSnapshot / LineTotal never change after creation.
/// QuantityReturned is the one controlled mutable field — a running counter
/// mirroring how Stock relates to StockMovement (§13.2) — enforced via the
/// same atomic-conditional-update technique as the stock decrement when
/// applied concurrently (Infrastructure concern); the method below is the
/// in-memory-safe equivalent for single-transaction paths.
/// </summary>
public class SaleInvoiceItem : Entity
{
    public Guid SaleInvoiceId { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid ProductUnitId { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal UnitPriceSnapshot { get; private set; }
    public decimal DiscountSnapshot { get; private set; }

    /// <summary>مبلغ التوفير من عرض كمية (Promotion) تلقائي - منفصل كليًا عن DiscountSnapshot (خصم يدوي من الكاشير). صفر لو ما في عرض انطبق على هذا السطر.</summary>
    public decimal PromotionAmount { get; private set; }

    /// <summary>Traceability فقط (SetNull on delete) - نفس مبدأ DiscountId بالضبط. راجع Promotion.cs.</summary>
    public Guid? PromotionId { get; private set; }

    /// <summary>Snapshot لعنوان العرض وقت البيع - يضل ثابت للأبد حتى لو العرض الحي اتحذف أو انتهت مدته لاحقًا.</summary>
    public string? PromotionTitleSnapshot { get; private set; }

    /// <summary>
    /// تكلفة الوحدة وقت البيع بالضبط (Snapshot، زي UnitPriceSnapshot) -
    /// أساس حساب الربح الحقيقي (GetMonthlyProfitStatement). null يعني
    /// "التكلفة غير معروفة وقتها" (منتج ما اشتُري له فاتورة شراء أصلًا
    /// قبل هالبيع) - تقارير الربح تستثني هالسطر من حساب التكلفة صراحة
    /// وتُظهره منفصلًا كـ"تكلفة غير معروفة"، بدل افتراض تكلفة صفر (كان
    /// رح يضخّم الربح بشكل مضلِّل). راجع تعليق PROFIT ASSUMPTION بـCompleteSaleCommand.
    /// </summary>
    public decimal? UnitCostSnapshot { get; private set; }

    /// <summary>
    /// true = UnitCostSnapshot تقدير (سعر البيع × (1 − هامش الإعدادات)) مش تكلفة شراء فعلية - الصنف ما كان إله تاريخ شراء وقت البيع
    /// (27/10/2026). مجمَّد مع التكلفة: تغيير الهامش لاحقًا ما بيغيّر بيعات قديمة. كشف الربح بيعدّها ويحذّر منها.
    /// </summary>
    public bool IsCostEstimated { get; private set; }

    public decimal LineTotal { get; private set; }
    public Guid? DiscountId { get; private set; }
    public decimal QuantityReturned { get; private set; }

    private SaleInvoiceItem() { } // EF Core

    internal SaleInvoiceItem(
        Guid saleInvoiceId, Guid productId, Guid productUnitId, decimal quantity, decimal unitPriceSnapshot, decimal discountSnapshot, Guid? discountId,
        decimal promotionAmount = 0m, Guid? promotionId = null, string? promotionTitleSnapshot = null, decimal? unitCostSnapshot = null,
        bool isCostEstimated = false)
    {
        if (quantity <= 0)
        {
            throw new DomainException("كمية البيع لازم تكون أكبر من صفر.");
        }

        if (promotionAmount < 0)
        {
            throw new DomainException("خصم العرض ما بصير يكون سالب.");
        }

        if (unitCostSnapshot is < 0)
        {
            throw new DomainException("تكلفة الوحدة ما بصير تكون سالبة.");
        }

        SaleInvoiceId = saleInvoiceId;
        ProductId = productId;
        ProductUnitId = productUnitId;
        Quantity = quantity;
        UnitPriceSnapshot = unitPriceSnapshot;
        DiscountSnapshot = discountSnapshot;
        DiscountId = discountId;
        PromotionAmount = promotionAmount;
        PromotionId = promotionId;
        PromotionTitleSnapshot = promotionTitleSnapshot;
        UnitCostSnapshot = unitCostSnapshot;
        IsCostEstimated = isCostEstimated && unitCostSnapshot is not null;
        LineTotal = LineTotalOf(quantity, unitPriceSnapshot, discountSnapshot, promotionAmount);
        QuantityReturned = 0;
    }

    /// <summary>
    /// مجموع السطر مقرّب للفلس (3 خانات): وزن بكسور (0.333 كغ × 1.337 = 0.445221) ما بينقبض، فكانت الفاتورة تنحفظ بكسور فلس والدفعة
    /// العادية (0.445) تنرفض أو يضل دين ما بيتسكّر. نفس التقريب بالكاشير (CartLine) والويب وتطبيق الزبون.
    /// </summary>
    public static decimal LineTotalOf(decimal quantity, decimal unitPrice, decimal discount, decimal promotionAmount) =>
        Math.Round((quantity * unitPrice) - discount - promotionAmount, 3, MidpointRounding.AwayFromZero);

    public void RecordReturn(decimal returnQuantity)
    {
        if (QuantityReturned + returnQuantity > Quantity)
        {
            throw new DomainException("الكمية أكبر من الباقي للإرجاع.");
        }

        QuantityReturned += returnQuantity;
    }
}
