using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;

namespace SupermarketSystem.Application.Ordering.GetOrderById;

/// <summary>
/// ForCustomerId = مسار الزبون (صاحب التوكن): بلا مرشِّح الفرع (ما إله فرع) بس طلباته هو حصرًا. null = شاشة الكاشير، ومرشِّح الفرع
/// لازم يضل شغّال فيها (كاشير فرع ما بيشوف طلب فرع تاني).
/// </summary>
public sealed record GetOrderByIdQuery(Guid OrderId, Guid? ForCustomerId = null);

public sealed record OrderItemDetailDto(
    Guid ProductId, string ProductName, Guid ProductUnitId, string UnitName, decimal Quantity, decimal EstimatedUnitPrice);

public sealed record OrderDetailDto(
    Guid Id,
    Guid CustomerId,
    string CustomerName,
    string? CustomerPhone,
    Guid BranchId,
    int Status,
    string? DeliveryNote,
    decimal? DeliveryLatitude,
    decimal? DeliveryLongitude,
    string? RejectionReason,
    Guid? ResultingSaleInvoiceId,
    IReadOnlyList<OrderItemDetailDto> Items,
    DateTime CreatedAtUtc,
    DateTime? DecidedAtUtc,
    int? Rating,
    string? RatingComment,
    string? CouponCode = null,
    decimal CouponDiscount = 0m,
    // المجموع بعد عروض الكمية وقبل الكوبون - ممكن يكون أقل من مجموع الأسطر.
    decimal EstimatedTotal = 0m,
    // للموظفين بس، الزبون ما بيشوف الفكة.
    Deliveries.OrderDeliveryDto? Delivery = null);

public sealed class GetOrderByIdHandler
{
    private readonly IApplicationDbContext _context;
    private readonly IDateTimeProvider _dateTimeProvider;

    public GetOrderByIdHandler(IApplicationDbContext context, IDateTimeProvider dateTimeProvider)
    {
        _dateTimeProvider = dateTimeProvider;
        _context = context;
    }

    public async Task<Result<OrderDetailDto>> HandleAsync(GetOrderByIdQuery query, CancellationToken cancellationToken)
    {
        // Include(Items) إلزامي هون: order.Items تُقرأ لاحقًا بكود C# عادي
        // (plain LINQ-to-Objects) بعد التجسيد، لا داخل استعلام EF مترجَم -
        // بدونها المجموعة تضل فاضية دائمًا (خلاف GetPendingOrders/GetCustomerOrders
        // اللي بيستخدموا order.Items.Sum/Count داخل IQueryable نفسه، فبيترجم
        // لـSQL صحيح بلا حاجة Include).
        var ordersQuery = _context.Orders.AsNoTracking();
        if (query.ForCustomerId is { } customerId)
        {
            ordersQuery = ordersQuery.IgnoreQueryFilters().Where(o => o.CustomerId == customerId);
        }

        var order = await ordersQuery
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == query.OrderId, cancellationToken);

        if (order is null)
        {
            return Result.Failure<OrderDetailDto>(Error.NotFound("Order.NotFound", $"الطلب '{query.OrderId}' غير موجود."));
        }

        var customer = await _context.Customers.AsNoTracking()
            .Where(c => c.Id == order.CustomerId)
            .Select(c => new { c.FullName, c.Phone })
            .FirstAsync(cancellationToken);

        var productIds = order.Items.Select(i => i.ProductId).Distinct().ToList();
        var productNames = await _context.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken);

        var unitIds = order.Items.Select(i => i.ProductUnitId).Distinct().ToList();
        var unitNames = await _context.ProductUnits.AsNoTracking()
            .Where(u => unitIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.UnitName, cancellationToken);

        var items = order.Items
            .Select(i => new OrderItemDetailDto(
                i.ProductId,
                productNames.GetValueOrDefault(i.ProductId, "—"),
                i.ProductUnitId,
                unitNames.GetValueOrDefault(i.ProductUnitId, "—"),
                i.Quantity,
                i.EstimatedUnitPrice))
            .ToList();

        // كوبون الطلب (29/9/2026): الخصم الفعلي بعد التسليم، وإلا التقديري (الكوبون المرجوع مع الرفض ما بيبين).
        var coupon = await (
            from r in _context.CouponRedemptions.AsNoTracking()
            join c in _context.Coupons.AsNoTracking() on r.CouponId equals c.Id
            where r.OrderId == order.Id && r.Status != Domain.Ordering.CouponRedemptionStatus.Released
            select new { c.Code })
            .FirstOrDefaultAsync(cancellationToken);
        var amount = (await OrderAmounts.LoadAsync(_context, new[] { order.Id }, _dateTimeProvider.UtcNow, cancellationToken))[order.Id];

        return Result.Success(new OrderDetailDto(
            order.Id,
            order.CustomerId,
            customer.FullName,
            customer.Phone,
            order.BranchId,
            (int)order.Status,
            order.DeliveryNote,
            order.DeliveryLatitude,
            order.DeliveryLongitude,
            order.RejectionReason,
            order.ResultingSaleInvoiceId,
            items,
            order.CreatedAtUtc,
            order.DecidedAtUtc,
            order.Rating,
            order.RatingComment,
            coupon?.Code,
            amount.CouponDiscount,
            amount.Total,
            query.ForCustomerId is null && await Deliveries.DeliveryCash.OpenAsync(_context, order.Id, cancellationToken) is { } delivery
                ? Deliveries.OrderDeliveryDto.From(delivery)
                : null));
    }
}
