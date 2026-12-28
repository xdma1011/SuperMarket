using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Pagination;
using SupermarketSystem.Domain.Ordering;

namespace SupermarketSystem.Application.Ordering.GetPendingOrders;

public sealed record GetPendingOrdersQuery(PagedRequest Paging, Guid? BranchId, OrderStatus? Status);

public sealed record OrderListItemDto(
    Guid Id,
    Guid CustomerId,
    string CustomerName,
    string? CustomerPhone,
    Guid BranchId,
    int Status,
    string? DeliveryNote,
    decimal EstimatedTotal,
    int ItemCount,
    DateTime CreatedAtUtc,
    Guid? DriverId,
    string? DriverName,
    string? CouponCode = null,
    decimal EstimatedCouponDiscount = 0m,
    // مع سائق هلق (28/12/2026). null = بالمحل، أو طلع من صفحة قديمة بإسناد بس.
    Deliveries.OrderDeliveryDto? Delivery = null);

/// <summary>كوبون كل طلب بالقائمة (29/9/2026) - الخصم الفعلي بعد التسليم أو التقديري قبله؛ المرجوع مع الرفض ما بيبين.</summary>
internal static class OrderCouponInfo
{
    public static async Task<List<OrderListItemDto>> AttachAsync(
        IApplicationDbContext context, List<OrderListItemDto> items, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var orderIds = items.Select(i => i.Id).ToList();
        if (orderIds.Count == 0)
        {
            return items;
        }

        var coupons = await (
            from r in context.CouponRedemptions.AsNoTracking()
            join c in context.Coupons.AsNoTracking() on r.CouponId equals c.Id
            where orderIds.Contains(r.OrderId) && r.Status != CouponRedemptionStatus.Released
            select new { r.OrderId, c.Code })
            .ToDictionaryAsync(x => x.OrderId, cancellationToken);
        var amounts = await OrderAmounts.LoadAsync(context, orderIds, nowUtc, cancellationToken);

        return items
            .Select(i => i with
            {
                EstimatedTotal = amounts.TryGetValue(i.Id, out var amount) ? amount.Total : i.EstimatedTotal,
                EstimatedCouponDiscount = amount?.CouponDiscount ?? 0m,
                CouponCode = coupons.TryGetValue(i.Id, out var c) ? c.Code : null
            })
            .ToList();
    }
}

public sealed class GetPendingOrdersHandler
{
    private readonly IApplicationDbContext _context;
    private readonly IDateTimeProvider _dateTimeProvider;

    public GetPendingOrdersHandler(IApplicationDbContext context, IDateTimeProvider dateTimeProvider)
    {
        _dateTimeProvider = dateTimeProvider;
        _context = context;
    }

    public async Task<PagedResult<OrderListItemDto>> HandleAsync(GetPendingOrdersQuery query, CancellationToken cancellationToken)
    {
        var paging = query.Paging.Normalized();

        var orders = _context.Orders.AsNoTracking().AsQueryable();

        if (query.BranchId is { } branchId)
        {
            orders = orders.Where(o => o.BranchId == branchId);
        }

        orders = query.Status is { } status
            ? orders.Where(o => o.Status == status)
            : orders.Where(o => o.Status == OrderStatus.Pending || o.Status == OrderStatus.Accepted);

        orders = orders.OrderByDescending(o => o.CreatedAtUtc).ThenByDescending(o => o.Id);

        var totalCount = await orders.CountAsync(cancellationToken);

        var page = orders.Skip(paging.Skip).Take(paging.PageSize);

        var items = await (
            from order in page
            join customer in _context.Customers.AsNoTracking() on order.CustomerId equals customer.Id
            join driver in _context.Users.AsNoTracking() on order.DriverId equals driver.Id into driverJoin
            from driver in driverJoin.DefaultIfEmpty()
            select new OrderListItemDto(
                order.Id,
                order.CustomerId,
                customer.FullName,
                customer.Phone,
                order.BranchId,
                (int)order.Status,
                order.DeliveryNote,
                order.Items.Sum(i => i.Quantity * i.EstimatedUnitPrice),
                order.Items.Count,
                order.CreatedAtUtc,
                order.DriverId,
                driver == null ? null : driver.FullName))
            .ToListAsync(cancellationToken);
        items = await OrderCouponInfo.AttachAsync(_context, items, _dateTimeProvider.UtcNow, cancellationToken);
        var ids = items.Select(i => i.Id).ToList();
        var deliveries = (await _context.OrderDeliveries.AsNoTracking()
                .Where(d => ids.Contains(d.OrderId) && d.Status == OrderDeliveryStatus.Out).ToListAsync(cancellationToken))
            .ToDictionary(d => d.OrderId, Deliveries.OrderDeliveryDto.From);
        items = items.Select(i => deliveries.TryGetValue(i.Id, out var d) ? i with { Delivery = d, DriverName = d.DriverName } : i).ToList();

        return new PagedResult<OrderListItemDto>(items, totalCount, paging.PageNumber, paging.PageSize);
    }
}
