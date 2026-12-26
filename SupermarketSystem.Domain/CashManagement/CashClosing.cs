using SupermarketSystem.Domain.Common;

namespace SupermarketSystem.Domain.CashManagement;

/// <summary>
/// Aggregate root, branch-owned. The expected-vs-counted-cash reconciliation
/// record for a shift/day — the backstop that catches whatever a
/// payment-level guard couldn't (Architecture Review §16.12 scenario 12).
/// Finalized/immutable once created — reconciled against CashDrawerLog
/// entries since the last closing, which is a read-only aggregation
/// (CashDrawerLog itself is never mutated).
/// </summary>
public class CashClosing : AuditableEntity, IBranchOwned, IHasRowVersion
{
    public Guid BranchId { get; private set; }
    public Guid UserId { get; private set; }

    /// <summary>
    /// The branch's business day/shift this closing covers — supplied
    /// explicitly by the caller (who knows the branch's shift boundaries),
    /// not derived from ClosedAtUtc. This, not ClosedAtUtc, is what "one
    /// closing per branch per business day" is actually enforced against
    /// (see the unique index in Infrastructure) — an exact timestamp can
    /// never collide with another, so it cannot express that rule.
    /// </summary>
    public DateOnly BusinessDate { get; private set; }

    /// <summary>
    /// رقم الوردية ضمن نفس اليوم التجاري - افتراضيًا 1 (يوم بوردية وحدة،
    /// السلوك التاريخي قبل 21/9/2026). "واحد بس لكل (فرع، يوم، وردية)"
    /// هو القيد الفريد الفعلي الآن، لا (فرع، يوم) وحدها - طلب صاحب المشروع
    /// الصريح: تسليم/استلام صندوق منفصل بين وردية صباح ومساء بنفس اليوم.
    /// "المتوقع" (ExpectedCash) يبقى محسوبًا زمنيًا (منذ آخر تقفيل فعليًا
    /// بـClosedAtUtc، بلا علاقة برقم الوردية) - رقم الوردية بس تسمية/قيد
    /// تفرّد، لا حد فاصل زمني بحد ذاته.
    /// </summary>
    public int ShiftNumber { get; private set; }

    public DateTime ClosedAtUtc { get; private set; }
    public decimal ExpectedCash { get; private set; }
    public decimal CountedCash { get; private set; }
    public decimal Variance => CountedCash - ExpectedCash;

    /// <summary>
    /// بيعات كانت لسه بطابور الكاشير (أوفلاين/عالقة) لحظة التقفيل - عدد وقيمة (بند 23، 8/10/2026). معلومة من الكاشير للتفسير فقط:
    /// بيعة بالطابور = مصاري بالدرج ما انحسبت بالمتوقع بعد، فبتطلع "زيادة" بهالتقفيل و"عجز" بالوردية الجاية. 0 = ما في أو سجل قديم.
    /// </summary>
    public int PendingSalesCount { get; private set; }
    public decimal PendingSalesAmount { get; private set; }
    public byte[]? RowVersion { get; private set; }

    private readonly List<CashClosingDetail> _details = new();
    public IReadOnlyCollection<CashClosingDetail> Details => _details.AsReadOnly();

    private CashClosing() { } // EF Core

    public CashClosing(
        Guid branchId, Guid userId, DateOnly businessDate, DateTime closedAtUtc, decimal expectedCash, decimal countedCash,
        int shiftNumber = 1, int pendingSalesCount = 0, decimal pendingSalesAmount = 0m, Guid? id = null)
        : base(id ?? Guid.NewGuid())
    {
        if (shiftNumber < 1)
        {
            throw new DomainException("رقم الوردية لازم يكون 1 أو أكتر.");
        }

        BranchId = branchId;
        UserId = userId;
        BusinessDate = businessDate;
        ShiftNumber = shiftNumber;
        ClosedAtUtc = closedAtUtc;
        ExpectedCash = expectedCash;
        CountedCash = countedCash;
        PendingSalesCount = Math.Max(0, pendingSalesCount);
        PendingSalesAmount = Math.Max(0m, pendingSalesAmount);
    }

    public CashClosingDetail AddDetail(Guid paymentMethodId, decimal expectedAmount, decimal? countedAmount)
    {
        var detail = new CashClosingDetail(Id, paymentMethodId, expectedAmount, countedAmount);
        _details.Add(detail);
        return detail;
    }
}

/// <summary>
/// Child of the CashClosing aggregate — breakdown by payment method.
/// CountedAmount is meaningful for Cash (physical count); for Visa/CliQ it
/// is left null in Phase 1 (no terminal/bank integration yet) and populated
/// later once reconciliation exists (Architecture Review §16.15).
/// </summary>
public class CashClosingDetail : Entity
{
    public Guid CashClosingId { get; private set; }
    public Guid PaymentMethodId { get; private set; }
    public decimal ExpectedAmount { get; private set; }
    public decimal? CountedAmount { get; private set; }

    private CashClosingDetail() { } // EF Core

    internal CashClosingDetail(Guid cashClosingId, Guid paymentMethodId, decimal expectedAmount, decimal? countedAmount)
    {
        CashClosingId = cashClosingId;
        PaymentMethodId = paymentMethodId;
        ExpectedAmount = expectedAmount;
        CountedAmount = countedAmount;
    }
}
