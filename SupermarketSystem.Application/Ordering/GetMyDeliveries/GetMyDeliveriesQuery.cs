using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Domain.Ordering;

namespace SupermarketSystem.Application.Ordering.GetMyDeliveries;

public sealed record MyDeliveryDto(
    Guid OrderId,
    string CustomerName,
    string? CustomerPhone,
    string? DeliveryNote,
    decimal? DeliveryLatitude,
    decimal? DeliveryLongitude,
    // المطلوب تحصيله: بعد خصم الكوبون (كان بدونه، فالسائق بيطلب من الزبون أكتر من الفاتورة).
    decimal EstimatedTotal,
    int ItemCount,
    DateTime CreatedAtUtc,
    decimal ChangeFloat = 0m,
    // كبس "سلّمته": ضل يسلّم المصاري للكاشير.
    DateTime? ReportedAtUtc = null,
    decimal CashToHandOver = 0m);

/// <summary>
/// صفحة السائق الوحيدة - طلباته هو فقط، بحالة Accepted (لسا ما وصلت،
/// مو تاريخ قديم). DriverId يجي من ICurrentUserContext.UserId هون داخل
/// الـhandler نفسه - لا من الطلب، وإلا سائق يقدر يشوف طلبات سائق ثاني
/// بس يبدّل رقم بالـURL (نفس نمط AcceptOrderHandler بالضبط).
/// </summary>
public sealed class GetMyDeliveriesHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;

    public GetMyDeliveriesHandler(IApplicationDbContext context, ICurrentUserContext currentUser, IDateTimeProvider dateTimeProvider)
    {
        _dateTimeProvider = dateTimeProvider;
        _context = context;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<MyDeliveryDto>> HandleAsync(CancellationToken cancellationToken)
    {
        var driverId = _currentUser.UserId
            ?? throw new InvalidOperationException("لا يمكن جلب طلبات التوصيل بلا هوية مستخدم مصادَق عليها.");

        var deliveries = await _context.Orders.AsNoTracking()
            .Where(o => o.DriverId == driverId && o.Status == OrderStatus.Accepted)
            .OrderBy(o => o.DriverAssignedAtUtc)
            .Join(_context.Customers.AsNoTracking(), o => o.CustomerId, c => c.Id,
                (o, c) => new { Order = o, CustomerName = c.FullName, CustomerPhone = c.Phone })
            .Select(x => new MyDeliveryDto(
                x.Order.Id,
                x.CustomerName,
                x.CustomerPhone,
                x.Order.DeliveryNote,
                x.Order.DeliveryLatitude,
                x.Order.DeliveryLongitude,
                0m,
                x.Order.Items.Count,
                x.Order.CreatedAtUtc))
            .ToListAsync(cancellationToken);

        // نفس مبلغ الفاتورة اللي رح تطلع (عروض + كوبون)، عشان اللي بيتحصّل من الزبون يطابقها.
        var amounts = await OrderAmounts.LoadAsync(_context, deliveries.Select(d => d.OrderId).ToList(), _dateTimeProvider.UtcNow, cancellationToken);
        var ids = deliveries.Select(d => d.OrderId).ToList();
        var outside = await _context.OrderDeliveries.AsNoTracking()
            .Where(d => ids.Contains(d.OrderId) && d.Status == OrderDeliveryStatus.Out)
            .ToDictionaryAsync(d => d.OrderId, cancellationToken);
        var reportedMethods = outside.Values.Select(d => d.ReportedPaymentMethodId).OfType<Guid>().ToList();
        var cash = await _context.PaymentMethods.AsNoTracking()
            .Where(m => reportedMethods.Contains(m.Id) && m.AffectsCashDrawer).Select(m => m.Id).ToListAsync(cancellationToken);
        return deliveries.Select(d =>
        {
            var due = amounts[d.OrderId].Total - amounts[d.OrderId].CouponDiscount;
            return outside.TryGetValue(d.OrderId, out var o)
                ? d with
                {
                    EstimatedTotal = due, ChangeFloat = o.ChangeFloat, ReportedAtUtc = o.ReportedAtUtc,
                    CashToHandOver = o.ChangeFloat + (o.ReportedPaymentMethodId is { } m && !cash.Contains(m) ? 0m : due)
                }
                : d with { EstimatedTotal = due, CashToHandOver = due };
        }).ToList();
    }
}
