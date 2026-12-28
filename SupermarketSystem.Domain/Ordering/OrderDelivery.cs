using SupermarketSystem.Domain.Common;

namespace SupermarketSystem.Domain.Ordering;

public enum OrderDeliveryStatus
{
    Out = 1,
    Settled = 2,
    Returned = 3
}

/// <summary>
/// طلعة سائق بطلب (28/12/2026): مين أخده، وكم فكة طلعت معه من الصندوق، وكم لازم يرجّع. الطلب بيضل Accepted لحد ما الكاشير يستلم المصاري
/// بإيده - وقتها بس بتطلع الفاتورة وبيدخل الكاش للصندوق.
/// المبلغ متثبّت لحظة الطلعة (السائق قبض على أساسه): <see cref="CatalogVersion"/> و<see cref="AppliedPromotions"/> بيرجّعوا الفاتورة لنفس السعر.
/// ما دفع كامل = <see cref="Shortage"/> دين عليه، بينسدّ بـ<see cref="RepaidAmount"/>. المبلغ والفكة ما بيتعدّلوا أبدًا.
/// </summary>
public class OrderDelivery : Entity, IBranchOwned
{
    public const int MaxDriverNameLength = 100;
    public const decimal MaxChangeFloat = 1000m;

    public Guid OrderId { get; private set; }
    public Guid BranchId { get; private set; }

    /// <summary>null = سائق من برّا بلا حساب، اسمه بس.</summary>
    public Guid? DriverId { get; private set; }
    public string DriverName { get; private set; } = null!;
    public decimal ChangeFloat { get; private set; }

    public decimal GoodsTotal { get; private set; }
    public decimal CouponDiscount { get; private set; }
    public long CatalogVersion { get; private set; }

    /// <summary>JSON: صنف ← العرض اللي كان عليه لحظة الطلعة.</summary>
    public string? AppliedPromotions { get; private set; }

    public Guid DispatchedByUserId { get; private set; }
    public DateTime DispatchedAtUtc { get; private set; }
    public OrderDeliveryStatus Status { get; private set; }

    /// <summary>السائق كبس "سلّمته" من صفحته. إعلام بس، بلا أثر مالي.</summary>
    public DateTime? ReportedAtUtc { get; private set; }
    public Guid? ReportedPaymentMethodId { get; private set; }

    public Guid? ClosedByUserId { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public decimal ExpectedCash { get; private set; }
    public decimal ReceivedCash { get; private set; }
    public decimal RepaidAmount { get; private set; }
    public Guid ClientRequestId { get; private set; }

    public decimal AmountDue => GoodsTotal - CouponDiscount;
    public decimal Shortage => ExpectedCash - ReceivedCash;

    private OrderDelivery() { } // EF Core

    public OrderDelivery(
        Guid orderId, Guid branchId, Guid? driverId, string driverName, decimal changeFloat, decimal goodsTotal, decimal couponDiscount,
        long catalogVersion, string? appliedPromotions, Guid dispatchedByUserId, DateTime dispatchedAtUtc, Guid clientRequestId)
    {
        if (string.IsNullOrWhiteSpace(driverName))
        {
            throw new DomainException("اكتب اسم السائق.");
        }

        if (changeFloat is < 0 or > MaxChangeFloat)
        {
            throw new DomainException($"الفكة لازم تكون بين 0 و{MaxChangeFloat:0}.");
        }

        OrderId = orderId;
        BranchId = branchId;
        DriverId = driverId;
        DriverName = driverName.Trim();
        ChangeFloat = changeFloat;
        GoodsTotal = goodsTotal;
        CouponDiscount = couponDiscount;
        CatalogVersion = catalogVersion;
        AppliedPromotions = appliedPromotions;
        DispatchedByUserId = dispatchedByUserId;
        DispatchedAtUtc = dispatchedAtUtc;
        ClientRequestId = clientRequestId;
        Status = OrderDeliveryStatus.Out;
    }

    public void Report(Guid paymentMethodId, DateTime atUtc)
    {
        EnsureOut();
        ReportedPaymentMethodId = paymentMethodId;
        ReportedAtUtc = atUtc;
    }

    public void Settle(Guid userId, DateTime atUtc, decimal expectedCash, decimal receivedCash) =>
        Close(OrderDeliveryStatus.Settled, userId, atUtc, expectedCash, receivedCash);

    /// <summary>الزبون ما استلم: بيرجّع الفكة بس.</summary>
    public void Return(Guid userId, DateTime atUtc, decimal receivedCash) =>
        Close(OrderDeliveryStatus.Returned, userId, atUtc, ChangeFloat, receivedCash);

    private void Close(OrderDeliveryStatus status, Guid userId, DateTime atUtc, decimal expectedCash, decimal receivedCash)
    {
        EnsureOut();
        if (receivedCash < 0 || receivedCash > expectedCash)
        {
            throw new DomainException($"المطلوب من السائق {expectedCash:0.000} د.أ. ما بينكتب أكثر منه ولا أقل من صفر.");
        }

        Status = status;
        ClosedByUserId = userId;
        ClosedAtUtc = atUtc;
        ExpectedCash = expectedCash;
        ReceivedCash = receivedCash;
    }

    private void EnsureOut()
    {
        if (Status != OrderDeliveryStatus.Out)
        {
            throw new DomainException("هالطلعة تسكّرت من قبل. حدّث الصفحة.");
        }
    }
}
