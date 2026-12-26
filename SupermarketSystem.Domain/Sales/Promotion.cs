using SupermarketSystem.Domain.Common;

namespace SupermarketSystem.Domain.Sales;

/// <summary>
/// عرض كمية (Bundle) لمنتج معيّن - "N بسعر كذا" (مثلًا 3 قطع بدينار).
/// Product-scoped، مش Branch-owned بحد ذاته - التفعيل الفعلي بفرع معيّن
/// يصير عبر <see cref="PromotionBranch"/> (صف منفصل لكل فرع، بعلامة
/// تفعيل خاصة فيه) - نفس فلسفة Product/ProductBranch بالضبط: تعريف
/// العرض عالمي (اسم، كمية، سعر، فترة صلاحية)، ربطه بفرع خطوة صريحة
/// منفصلة، عشان "ما حدَّدت فرع = بينطبق عالفروع كلها" يصير فعل واضح
/// (إنشاء صف لكل فرع) لا افتراض ضمني، وعشان توقيف العرض بفرع واحد بلا
/// التاني يصير ممكن (تعطيل صف PromotionBranch الواحد بلا حذفه).
///
/// السعر الفعلي المطبَّق وقت البيع يُحفظ Snapshot كامل
/// (SaleInvoiceItem.PromotionAmount + PromotionTitleSnapshot) - حذف أو
/// تعديل أو انتهاء هذا العرض لاحقًا **ما يغيّر أي فاتورة قديمة إطلاقًا**
/// (نفس مبدأ Discount الموثَّق أصلًا بـSalesConfigurations - traceability
/// FK فقط، SetNull on delete).
/// </summary>
public class Promotion : AuditableEntity, IHasRowVersion
{
    public Guid ProductId { get; private set; }
    public string Title { get; private set; } = null!;

    /// <summary>N بـ"N بسعر كذا" - معرَّف بالوحدة الأساسية للمنتج؛ بيع بوحدة أكبر (كرتونة) بينحوَّل للوحدة الأساسية (كمية × معامل) وبينحسب العرض عليها (راجع PROMOTION UNITS بـCompleteSaleCommand).</summary>
    public int BundleQuantity { get; private set; }

    /// <summary>السعر الإجمالي لشراء BundleQuantity حبة دفعة وحدة.</summary>
    public decimal BundlePrice { get; private set; }

    /// <summary>أقصى كمية بسعر العرض بنفس الفاتورة - null يعني بلا حد. أي كمية زيادة تُسعَّر عاديًا تلقائيًا.</summary>
    public decimal? MaxQuantityPerInvoice { get; private set; }

    public DateTime StartAtUtc { get; private set; }
    public DateTime EndAtUtc { get; private set; }
    public byte[]? RowVersion { get; private set; }

    private readonly List<PromotionBranch> _branches = new();
    public IReadOnlyCollection<PromotionBranch> Branches => _branches.AsReadOnly();

    private Promotion() { } // EF Core

    public Promotion(
        Guid productId, string title, int bundleQuantity, decimal bundlePrice,
        decimal? maxQuantityPerInvoice, DateTime startAtUtc, DateTime endAtUtc)
    {
        ValidateDetails(title, bundleQuantity, bundlePrice, maxQuantityPerInvoice, startAtUtc, endAtUtc);

        ProductId = productId;
        Title = title.Trim();
        BundleQuantity = bundleQuantity;
        BundlePrice = bundlePrice;
        MaxQuantityPerInvoice = maxQuantityPerInvoice;
        StartAtUtc = startAtUtc;
        EndAtUtc = endAtUtc;
    }

    public void UpdateDetails(
        string title, int bundleQuantity, decimal bundlePrice,
        decimal? maxQuantityPerInvoice, DateTime startAtUtc, DateTime endAtUtc)
    {
        ValidateDetails(title, bundleQuantity, bundlePrice, maxQuantityPerInvoice, startAtUtc, endAtUtc);

        Title = title.Trim();
        BundleQuantity = bundleQuantity;
        BundlePrice = bundlePrice;
        MaxQuantityPerInvoice = maxQuantityPerInvoice;
        StartAtUtc = startAtUtc;
        EndAtUtc = endAtUtc;
    }

    /// <summary>
    /// تعديل شروط عرض بلّش: العرض القديم بيوقف بشروطه، والشروط الجديدة بعرض جديد بنفس الفروع. الكاشير الأوفلاين بيبعت رقم العرض
    /// اللي باع عليه، فلو تغيّرت شروط نفس العرض بينحسب عليه مبلغ غير اللي دفعه الزبون والبيعة بتنرفض للأبد.
    /// </summary>
    public Promotion ReplaceFromNow(
        string title, int bundleQuantity, decimal bundlePrice, decimal? maxQuantityPerInvoice, DateTime startAtUtc, DateTime endAtUtc, DateTime nowUtc)
    {
        var replacement = new Promotion(
            ProductId, title, bundleQuantity, bundlePrice, maxQuantityPerInvoice, startAtUtc > nowUtc ? startAtUtc : nowUtc, endAtUtc);
        foreach (var branch in _branches)
        {
            var copy = replacement.AddBranch(branch.BranchId);
            if (!branch.IsActive)
            {
                copy.Deactivate();
            }
        }

        if (EndAtUtc > nowUtc)
        {
            EndAtUtc = nowUtc;
        }

        return replacement;
    }

    /// <summary>لو الفرع عنده صف أصلًا (حتى لو مُعطَّل)، ما يُكرَّر - استخدم PromotionBranch.Activate بدل هيك.</summary>
    public PromotionBranch AddBranch(Guid branchId)
    {
        if (_branches.Any(b => b.BranchId == branchId))
        {
            throw new DomainException("العرض مربوط بهالفرع من قبل.");
        }

        var branch = new PromotionBranch(Id, branchId);
        _branches.Add(branch);
        return branch;
    }

    private static void ValidateDetails(
        string title, int bundleQuantity, decimal bundlePrice,
        decimal? maxQuantityPerInvoice, DateTime startAtUtc, DateTime endAtUtc)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new DomainException("اكتب عنوان العرض.");
        }

        if (bundleQuantity <= 0)
        {
            throw new DomainException("كمية العرض لازم تكون أكبر من صفر.");
        }

        if (bundlePrice < 0)
        {
            throw new DomainException("سعر العرض ما بصير يكون سالب.");
        }

        if (maxQuantityPerInvoice is <= 0)
        {
            throw new DomainException("أقصى كمية بالفاتورة لازم تكون أكبر من صفر.");
        }

        if (endAtUtc <= startAtUtc)
        {
            throw new DomainException("تاريخ نهاية العرض لازم يكون بعد بدايته.");
        }
    }
}

/// <summary>
/// Child of the Promotion aggregate. وجود هذا الصف هو ما "يشغّل" العرض
/// فعليًا بهذا الفرع بالذات - نفس فلسفة ProductBranch تمامًا: عرض بلا
/// صف PromotionBranch لأي فرع، ما بينطبق على أي بيع أبدًا. IsActive
/// مستقل لكل فرع - توقيف العرض بفرع واحد بلا حذف الصف، جاهز يترجّع
/// بضغطة وحدة بلا إعادة إدخال بيانات.
/// </summary>
public class PromotionBranch : Entity, IBranchOwned
{
    public Guid PromotionId { get; private set; }
    public Guid BranchId { get; private set; }
    public bool IsActive { get; private set; }

    private PromotionBranch() { } // EF Core

    internal PromotionBranch(Guid promotionId, Guid branchId)
    {
        PromotionId = promotionId;
        BranchId = branchId;
        IsActive = true;
    }

    public void Activate() => IsActive = true;
    public void Deactivate() => IsActive = false;
}
