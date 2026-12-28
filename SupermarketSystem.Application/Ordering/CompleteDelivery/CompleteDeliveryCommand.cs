using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Ordering.Deliveries;
using SupermarketSystem.Domain.Ordering;

namespace SupermarketSystem.Application.Ordering.CompleteDelivery;

public sealed record CompleteDeliveryCommand(Guid OrderId, Guid PaymentMethodId, decimal AmountCollected, Guid ClientRequestId);

/// <summary>
/// السائق بيقول "سلّمته وقبضت" (28/12/2026). إعلام بس: المصاري لسا معه، فالفاتورة والكاش بينكتبوا لما الكاشير يستلم منه
/// (CompleteOrder). قبل كانت تنحسب بالصندوق وهي بجيبته، وتقفيل بهالوقت بيطلع عجز على الكاشير.
/// </summary>
public sealed class CompleteDeliveryHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly DispatchOrderHandler _dispatch;

    public CompleteDeliveryHandler(IApplicationDbContext context, ICurrentUserContext currentUser, IDateTimeProvider clock, DispatchOrderHandler dispatch)
    {
        _context = context;
        _currentUser = currentUser;
        _clock = clock;
        _dispatch = dispatch;
    }

    public async Task<Result> HandleAsync(CompleteDeliveryCommand command, CancellationToken cancellationToken)
    {
        var driverId = _currentUser.UserId
            ?? throw new InvalidOperationException("لا يمكن إكمال توصيل بلا هوية مستخدم مصادَق عليها.");

        var order = await _context.Orders.AsNoTracking().Where(o => o.Id == command.OrderId)
            .Select(o => new { o.DriverId, o.Status }).FirstOrDefaultAsync(cancellationToken);
        if (order is null)
        {
            return Result.Failure(Error.NotFound("Order.NotFound", $"الطلب '{command.OrderId}' غير موجود."));
        }

        if (order.DriverId != driverId)
        {
            return Result.Failure(Error.Forbidden("Order.NotAssignedToDriver", "هذا الطلب غير مسنَد لك."));
        }

        if (order.Status == OrderStatus.Completed)
        {
            return Result.Success(); // الكاشير استلم منه وسكّره قبل ما يوصل الرد
        }

        if (!await _context.PaymentMethods.AsNoTracking().AnyAsync(m => m.Id == command.PaymentMethodId && m.IsActive, cancellationToken))
        {
            return Result.Failure(Error.Validation("Delivery.PaymentMethodInvalid", "طريقة الدفع غير موجودة أو موقّفة."));
        }

        // انسند إله من اللوحة بلا "طلع مع السائق": طلعة بلا فكة.
        if (await DeliveryCash.OpenAsync(_context, command.OrderId, cancellationToken) is null)
        {
            var dispatched = await _dispatch.HandleAsync(
                new DispatchOrderCommand(command.OrderId, driverId, DriverName: null, ChangeFloat: 0m, command.ClientRequestId), cancellationToken);
            if (dispatched.IsFailure)
            {
                return Result.Failure(dispatched.Error!);
            }
        }

        var delivery = await DeliveryCash.OpenAsync(_context, command.OrderId, cancellationToken);
        if (delivery is null)
        {
            return Result.Failure(Error.Conflict("Delivery.NotOut", "حالة الطلب تغيّرت. حدّث الصفحة."));
        }

        if (command.AmountCollected != delivery.AmountDue)
        {
            return Result.Failure(Error.Validation("Delivery.AmountMismatch", $"المطلوب من الزبون {delivery.AmountDue:0.000} د.أ."));
        }

        delivery.Report(command.PaymentMethodId, _clock.UtcNow);
        await _context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
