using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.Notifications;

namespace SupermarketSystem.Application.Notifications.MarkNotificationsRead;

// =====================================================================================
// لوحة التنبيهات الموحّدة (28/9/2026): تعليم كمقروء + أعداد غير المقروء لكل درجة. التنبيهات عامة (TargetUserId
// null = لكل الإدارة)، فالقراءة مشتركة - أي واحد من الإدارة بيعلّم، بتنعلّم عند الكل (محل صغير، إدارة وحدة).
// مين علّم بينحفظ (ReadByUserId، 28/10/2026) وبيبين بلوحة التنبيهات - تسكير تنبيه سرقة ما بيصير بصمت.
// =====================================================================================

public sealed record MarkNotificationReadCommand(Guid NotificationId);

/// <summary>MaxSeverity: تعليم الكل لحد درجة معيّنة (مثلًا "علّم المعلومات كلها مقروءة") - null = الكل.</summary>
public sealed record MarkAllNotificationsReadCommand(NotificationSeverity? MaxSeverity);

public sealed record NotificationSummaryDto(int UnreadCritical, int UnreadWarning, int UnreadInfo)
{
    public int UnreadTotal => UnreadCritical + UnreadWarning + UnreadInfo;
}

public sealed class MarkNotificationReadHandler
{
    private readonly IApplicationDbContext _context;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ICurrentUserContext _currentUser;

    public MarkNotificationReadHandler(IApplicationDbContext context, IDateTimeProvider dateTimeProvider, ICurrentUserContext currentUser)
    {
        _context = context;
        _dateTimeProvider = dateTimeProvider;
        _currentUser = currentUser;
    }

    public async Task<Result> HandleAsync(MarkNotificationReadCommand command, CancellationToken cancellationToken)
    {
        var notification = await _context.Notifications
            .FirstOrDefaultAsync(n => n.Id == command.NotificationId && n.Channel == NotificationChannel.InApp, cancellationToken);
        if (notification is null)
        {
            return Result.Failure(Error.NotFound("Notification.NotFound", "التنبيه مش موجود."));
        }

        if (notification.Status != NotificationStatus.Read)
        {
            notification.MarkRead(_dateTimeProvider.UtcNow, _currentUser.UserId);
            await _context.SaveChangesAsync(cancellationToken);
        }

        return Result.Success();
    }
}

/// <summary>مجموعة تنبيهات من نفس النوع بكبسة ("مراجعة مطلوبة: 40"). بالأرقام بالضبط: تنبيه ما شافه حدا ما بينعلّم مقروء.</summary>
public sealed record MarkNotificationsReadCommand(IReadOnlyList<Guid> NotificationIds);

public sealed class MarkNotificationsReadHandler
{
    public const int MaxIds = 500;

    private readonly IApplicationDbContext _context;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ICurrentUserContext _currentUser;

    public MarkNotificationsReadHandler(IApplicationDbContext context, IDateTimeProvider dateTimeProvider, ICurrentUserContext currentUser)
    {
        _context = context;
        _dateTimeProvider = dateTimeProvider;
        _currentUser = currentUser;
    }

    public async Task<Result<int>> HandleAsync(MarkNotificationsReadCommand command, CancellationToken cancellationToken)
    {
        if (command.NotificationIds is null || command.NotificationIds.Count is 0 or > MaxIds)
        {
            return Result.Failure<int>(Error.Validation("Notification.IdsInvalid", $"اختار من تنبيه واحد لحد {MaxIds}."));
        }

        var ids = command.NotificationIds.Distinct().ToList();
        var rows = await _context.Notifications
            .Where(n => ids.Contains(n.Id) && n.Channel == NotificationChannel.InApp && n.Status != NotificationStatus.Read)
            .ToListAsync(cancellationToken);
        foreach (var notification in rows)
        {
            notification.MarkRead(_dateTimeProvider.UtcNow, _currentUser.UserId);
        }

        await _context.SaveChangesAsync(cancellationToken);
        return Result.Success(rows.Count);
    }
}

public sealed class MarkAllNotificationsReadHandler
{
    private readonly IApplicationDbContext _context;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ICurrentUserContext _currentUser;

    public MarkAllNotificationsReadHandler(IApplicationDbContext context, IDateTimeProvider dateTimeProvider, ICurrentUserContext currentUser)
    {
        _context = context;
        _dateTimeProvider = dateTimeProvider;
        _currentUser = currentUser;
    }

    public async Task<int> HandleAsync(MarkAllNotificationsReadCommand command, CancellationToken cancellationToken)
    {
        var unread = _context.Notifications
            .Where(n => n.Channel == NotificationChannel.InApp && n.Status != NotificationStatus.Read);
        if (command.MaxSeverity is { } max)
        {
            unread = unread.Where(n => n.Severity <= max);
        }

        var rows = await unread.ToListAsync(cancellationToken);
        var now = _dateTimeProvider.UtcNow;
        foreach (var notification in rows)
        {
            notification.MarkRead(now, _currentUser.UserId);
        }

        await _context.SaveChangesAsync(cancellationToken);
        return rows.Count;
    }
}

public sealed class GetNotificationSummaryHandler
{
    private readonly IApplicationDbContext _context;

    public GetNotificationSummaryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<NotificationSummaryDto> HandleAsync(CancellationToken cancellationToken)
    {
        var counts = await _context.Notifications.AsNoTracking()
            .Where(n => n.Channel == NotificationChannel.InApp && n.Status != NotificationStatus.Read)
            .GroupBy(n => n.Severity)
            .Select(g => new { Severity = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        int Of(NotificationSeverity severity) => counts.FirstOrDefault(c => c.Severity == severity)?.Count ?? 0;
        return new NotificationSummaryDto(Of(NotificationSeverity.Critical), Of(NotificationSeverity.Warning), Of(NotificationSeverity.Info));
    }
}
