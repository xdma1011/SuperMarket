using SupermarketSystem.Domain.Common;

namespace SupermarketSystem.Domain.Ordering;

public enum OrderStatus
{
    Pending = 1,
    Accepted = 2,
    Completed = 3,
    Rejected = 4
}

/// <summary>
/// أساس ميزة "التطبيق للزبائن" (نقاش صاحب المشروع، مش مبنية عليه أي
/// شاشة تطبيق لسا - هذا الأساس بالباك إند بس). دورة حياة الطلب مقصودة
/// أربع حالات، مش اتنين:
///
///   Pending → Accepted → Completed
///           ↘ Rejected (بأي لحظة قبل Completed، بسبب إلزامي)
///
/// "Accepted" منفصلة عن "Completed" عمدًا: CompleteSaleCommand (فاتورة
/// البيع الحقيقية) بيتطلب سداد كامل فوري - ما بيسمح بفاتورة "غير
/// مدفوعة بعد". طلبات التوصيل عادة Cash on Delivery (الدفع وقت
/// التسليم)، فمافي مبلغ فعلي نقدر نسجّله كفاتورة حقيقية لحظة "الموافقة"
/// - بس لحظة "الإكمال" (لما الكاش يترجع فعليًا) مننشئ SaleInvoice حقيقية
/// (بإعادة استخدام CompleteSaleHandler نفسه، صفر تكرار منطق مخزون/دفع).
/// "Accepted" لسا مفيدة: بتعلّم الكاشير إنه التزم يجهّز الطلب.
///
/// لا تعديل على الأصناف بعد الإنشاء (قرار صاحب المشروع - تعديل أصناف
/// بيبطّئ العملية، فرق السعر/التوفر البسيط واقع مقبول، حل الحالات
/// الاستثنائية = رفض الطلب كامل بسبب واضح).
/// </summary>
public class Order : AuditableEntity, IBranchOwned
{
    public Guid CustomerId { get; private set; }
    public Guid BranchId { get; private set; }
    public OrderStatus Status { get; private set; }

    public string? DeliveryNote { get; private set; }
    public decimal? DeliveryLatitude { get; private set; }
    public decimal? DeliveryLongitude { get; private set; }

    public Guid? DecidedByUserId { get; private set; }
    public DateTime? DecidedAtUtc { get; private set; }
    public string? RejectionReason { get; private set; }

    /// <summary>السائق المسؤول عن توصيل الطلب - يُسند بعد القبول، ويُستخدم لحصر صفحة السائق على طلباته هو فقط (راجع CompleteDeliveryHandler).</summary>
    public Guid? DriverId { get; private set; }
    public DateTime? DriverAssignedAtUtc { get; private set; }

    public Guid? ResultingSaleInvoiceId { get; private set; }

    public int? Rating { get; private set; }
    public string? RatingComment { get; private set; }

    private readonly List<OrderItem> _items = new();
    public IReadOnlyCollection<OrderItem> Items => _items.AsReadOnly();

    private Order() { } // EF Core

    public Order(Guid customerId, Guid branchId, string? deliveryNote, decimal? deliveryLatitude, decimal? deliveryLongitude, Guid? id = null)
    {
        if (id is { } requestedId && requestedId != Guid.Empty)
        {
            Id = requestedId;
        }

        CustomerId = customerId;
        BranchId = branchId;
        DeliveryNote = deliveryNote;
        DeliveryLatitude = deliveryLatitude;
        DeliveryLongitude = deliveryLongitude;
        Status = OrderStatus.Pending;
    }

    public OrderItem AddItem(Guid productId, Guid productUnitId, decimal quantity, decimal estimatedUnitPrice)
    {
        if (Status != OrderStatus.Pending)
        {
            throw new DomainException("ما بصير تضيف أصناف لطلب انقبل أو انتهى.");
        }

        var item = new OrderItem(Id, productId, productUnitId, quantity, estimatedUnitPrice);
        _items.Add(item);
        return item;
    }

    public void Accept(Guid decidedByUserId, DateTime decidedAtUtc)
    {
        if (Status != OrderStatus.Pending)
        {
            throw new DomainException("ما بصير تقبل هالطلب - حالته تغيّرت. حدّث الصفحة.");
        }

        Status = OrderStatus.Accepted;
        DecidedByUserId = decidedByUserId;
        DecidedAtUtc = decidedAtUtc;
    }

    public void Reject(Guid decidedByUserId, DateTime decidedAtUtc, string reason)
    {
        if (Status == OrderStatus.Completed || Status == OrderStatus.Rejected)
        {
            throw new DomainException("ما بصير ترفض هالطلب - حالته تغيّرت. حدّث الصفحة.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainException("اكتب سبب الرفض.");
        }

        Status = OrderStatus.Rejected;
        DecidedByUserId = decidedByUserId;
        DecidedAtUtc = decidedAtUtc;
        RejectionReason = reason;
    }

    /// <summary>يُسمح إسناد سائق فقط بعد القبول (Accepted) - قبل هيك الطلب لسا مو مؤكَّد أصلًا، وما في داعي توصيل. يسمح بإعادة الإسناد لسائق آخر ما دام الطلب لسا Accepted (لم يُكمَّل بعد).</summary>
    public void AssignDriver(Guid driverId, DateTime assignedAtUtc)
    {
        if (Status != OrderStatus.Accepted)
        {
            throw new DomainException("السائق بينحط للطلب المقبول بس. حدّث الصفحة.");
        }

        DriverId = driverId;
        DriverAssignedAtUtc = assignedAtUtc;
    }

    public void Complete(Guid resultingSaleInvoiceId)
    {
        if (Status != OrderStatus.Accepted)
        {
            throw new DomainException("ما بصير تسلّم هالطلب - حالته تغيّرت. حدّث الصفحة.");
        }

        Status = OrderStatus.Completed;
        ResultingSaleInvoiceId = resultingSaleInvoiceId;
    }

    public void Rate(int rating, string? comment)
    {
        if (Status != OrderStatus.Completed)
        {
            throw new DomainException("التقييم للطلب المسلَّم بس.");
        }

        if (Rating is not null)
        {
            throw new DomainException("الطلب هاد انقيّم من قبل.");
        }

        if (rating is < 1 or > 5)
        {
            throw new DomainException("التقييم لازم يكون بين 1 و5.");
        }

        Rating = rating;
        RatingComment = comment;
    }
}

public class OrderItem : Entity
{
    public Guid OrderId { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid ProductUnitId { get; private set; }
    public decimal Quantity { get; private set; }

    /// <summary>سعر تقديري لحظة الطلب - عرض للزبون بس، غير مُلزِم. السعر الحقيقي يُحسَم من ProductBranch.SellingPrice لحظة Complete (نفس مبدأ CompleteSaleCommand - لا سعر من طرف العميل أبدًا).</summary>
    public decimal EstimatedUnitPrice { get; private set; }

    private OrderItem() { } // EF Core

    internal OrderItem(Guid orderId, Guid productId, Guid productUnitId, decimal quantity, decimal estimatedUnitPrice)
    {
        if (quantity <= 0)
        {
            throw new DomainException("كمية الصنف لازم تكون أكبر من صفر.");
        }

        OrderId = orderId;
        ProductId = productId;
        ProductUnitId = productUnitId;
        Quantity = quantity;
        EstimatedUnitPrice = estimatedUnitPrice;
    }
}
