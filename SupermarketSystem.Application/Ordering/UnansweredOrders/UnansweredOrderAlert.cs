using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Domain.Ordering;

namespace SupermarketSystem.Application.Ordering.UnansweredOrders;

/// <summary>
/// طلب زبون ضل بلا قبول ولا رفض (28/12/2026): كان بيوصل بصمت، والزبون بيستنى وما حدا شايفه. تنبيه خطير مرة وحدة لكل طلب.
/// بينادى كل دقيقة من الخدمة الخلفية (بلا مستخدم، فبلا فلتر فرع).
/// </summary>
public sealed class UnansweredOrderAlert
{
    /// <summary>طلب أقدم من هيك (السيرفر كان مطفي) ما عاد إله معنى ينبّه عليه.</summary>
    private static readonly TimeSpan TooOld = TimeSpan.FromHours(24);

    private readonly IApplicationDbContext _context;
    private readonly ISettingsProvider _settings;
    private readonly IDateTimeProvider _clock;
    private readonly INotificationDispatcher _dispatcher;

    public UnansweredOrderAlert(IApplicationDbContext context, ISettingsProvider settings, IDateTimeProvider clock, INotificationDispatcher dispatcher)
    {
        _context = context;
        _settings = settings;
        _clock = clock;
        _dispatcher = dispatcher;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var minutes = await _settings.GetDecimalAsync(
            OrderingPolicyKeys.UnansweredAlertMinutes, OrderingPolicyKeys.DefaultUnansweredAlertMinutes, cancellationToken);
        if (minutes <= 0)
        {
            return;
        }

        var now = _clock.UtcNow;
        var (before, after) = (now.AddMinutes(-(double)minutes), now - TooOld);
        var waiting = await _context.Orders.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.Status == OrderStatus.Pending && o.CreatedAtUtc <= before && o.CreatedAtUtc > after)
            .OrderBy(o => o.CreatedAtUtc)
            .Join(_context.Customers.IgnoreQueryFilters(), o => o.CustomerId, c => c.Id, (o, c) => new { o.Id, o.BranchId, o.CreatedAtUtc, c.FullName, c.Phone })
            .ToListAsync(cancellationToken);
        if (waiting.Count == 0)
        {
            return;
        }

        // رابط التنبيه فيه رقم الطلب: هو اللي بيقول إذا نبّهنا عليه قبل، بلا عمود جديد.
        var links = waiting.Select(w => Link(w.Id)).ToList();
        var known = await _context.Notifications.AsNoTracking()
            .Where(n => n.Channel == NotificationChannel.InApp && n.LinkRoute != null && links.Contains(n.LinkRoute))
            .Select(n => n.LinkRoute!).ToListAsync(cancellationToken);
        foreach (var order in waiting.Where(w => !known.Contains(Link(w.Id))))
        {
            await _dispatcher.NotifyAsync(
                $"طلب زبون بلا رد — {order.FullName}",
                $"الفرع: {await AlertText.BranchNameAsync(_context, order.BranchId, cancellationToken)}\n" +
                $"الزبون: {order.FullName} ({order.Phone})\nصارله {(int)(now - order.CreatedAtUtc).TotalMinutes} دقيقة بيستنى، وما حدا قبله ولا رفضه.",
                cancellationToken,
                NotificationSeverity.Critical,
                link: Link(order.Id));
        }
    }

    private static string Link(Guid orderId) => $"/orders?order={orderId}";
}
