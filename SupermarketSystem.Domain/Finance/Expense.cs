using SupermarketSystem.Domain.Common;

namespace SupermarketSystem.Domain.Finance;

/// <summary>
/// راتب مُعتبَر نفس فئة الإيجار/الكهرباء/الماء تصميميًا (دفعة دورية
/// بتاريخ استحقاق) - التمييز بينهم بالتصنيف فقط، لا ببنية مختلفة
/// (طلب صاحب المشروع صراحة: "اعتبرهم موظف، لن نختلف عن المسميات").
/// </summary>
public enum ExpenseCategory
{
    Rent = 1,
    Electricity = 2,
    Water = 3,
    Salary = 4,
    Other = 5
}

/// <summary>
/// مصروف تشغيلي لفرع معيّن - سجل تاريخي بحت (بلا تعديل/حذف، نفس فلسفة
/// CashDrawerLog: أي تصحيح لاحق يصير بمصروف جديد لا بتعديل القديم).
///
/// PeriodYear/PeriodMonth منفصلان عمدًا عن PaymentDateUtc: مثال صاحب
/// المشروع بالذات - إيجار يُدفَع اليوم لشهر قادم، فالفترة (Period)
/// تكون الشهر القادم، لا شهر الدفع الفعلي - عشان كشف أرباح شهر الدفع
/// نفسه ما يتأثر بمصروف يخص شهر تاني.
/// </summary>
public class Expense : Entity, IBranchOwned
{
    public Guid BranchId { get; private set; }
    public ExpenseCategory Category { get; private set; }
    public decimal Amount { get; private set; }
    public DateTime PaymentDateUtc { get; private set; }
    public int PeriodYear { get; private set; }
    public int PeriodMonth { get; private set; }
    public string? Notes { get; private set; }
    public Guid RecordedByUserId { get; private set; }

    /// <summary>
    /// نوع المصروف اللي بيعرّفه صاحب المحل (29/9/2026) - تنظيف، صيانة، أو أي إشي. Category القديم بيضل للتوافق
    /// (الأنواع الستة المبذورة إلها Category مقابل، والأنواع الجديدة = Other). null = سجل قديم قبل الـMigration.
    /// </summary>
    public Guid? ExpenseTypeId { get; private set; }

    /// <summary>انصرف من كاش الصندوق - بينكتب PayOut بـCashDrawerLog فبينقص المتوقع بالتقفيل (ما بيطلع عجز وهمي).</summary>
    public bool PaidFromDrawer { get; private set; }

    /// <summary>مصروف راتب انعمل تلقائيًا من صرف راتب موظف (EmployeePayment) - الصندوق بيتأثر من الصرف نفسه، مش من هون.</summary>
    public Guid? EmployeePaymentId { get; private set; }

    private Expense() { } // EF Core

    public Expense(
        Guid branchId, Guid expenseTypeId, ExpenseCategory category, decimal amount, DateTime paymentDateUtc,
        int periodYear, int periodMonth, string? notes, Guid recordedByUserId, bool paidFromDrawer, Guid? employeePaymentId = null, Guid? id = null)
        : this(branchId, category, amount, paymentDateUtc, periodYear, periodMonth, notes, recordedByUserId, id)
    {
        ExpenseTypeId = expenseTypeId;
        PaidFromDrawer = paidFromDrawer;
        EmployeePaymentId = employeePaymentId;
    }

    public Expense(
        Guid branchId, ExpenseCategory category, decimal amount, DateTime paymentDateUtc,
        int periodYear, int periodMonth, string? notes, Guid recordedByUserId, Guid? id = null)
        : base(id ?? Guid.NewGuid())
    {
        if (amount <= 0)
        {
            throw new DomainException("مبلغ المصروف لازم يكون أكبر من صفر.");
        }

        if (periodMonth is < 1 or > 12)
        {
            throw new DomainException("الشهر لازم يكون بين 1 و12.");
        }

        BranchId = branchId;
        Category = category;
        Amount = amount;
        PaymentDateUtc = paymentDateUtc;
        PeriodYear = periodYear;
        PeriodMonth = periodMonth;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        RecordedByUserId = recordedByUserId;
    }
}
