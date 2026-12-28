using System.Text;
using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Domain.Notifications;

namespace SupermarketSystem.Application.Common.Notifications;

public static class AlertDigestSettingsKeys
{
    /// <summary>كل كم دقيقة بينبعت ملخّص التنبيهات غير الخطيرة على القنوات الخارجية (تلغرام). 0 = كل تنبيه لحاله فورًا، زي قبل.</summary>
    public const string DigestIntervalMinutes = "Notifications.DigestIntervalMinutes";
    public const decimal DefaultDigestIntervalMinutes = 30m;

    /// <summary>بعد كم دقيقة بنذكّر بتنبيه خطير ما انقرأ. مرة وحدة لكل تنبيه. 0 = بلا تذكير.</summary>
    public const string CriticalReminderMinutes = "Notifications.CriticalReminderMinutes";
    public const decimal DefaultCriticalReminderMinutes = 60m;
}

/// <summary>
/// الخطير بيوصل لحاله وفورًا (NotificationDispatcher)، والباقي بيستنى هون بحالة Pending وبيطلع بملخّص واحد (28/12/2026): بعد انقطاع نت
/// كانوا مئات الرسائل، وتنبيه السرقة بيضيع بينهم. وكمان تذكير بالخطير اللي ما انقرأ.
/// فشل الإرسال (ما في نت) = بيضل Pending وبنجرّب الدورة الجاية، لحد <see cref="GiveUpAfter"/>.
/// </summary>
public sealed class AlertDigest
{
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);
    private const int MaxTitlesPerKind = 3;
    private const int FullMessagesUpTo = 3;
    private const int MaxBodyLength = 1800;

    private readonly IApplicationDbContext _context;
    private readonly IEnumerable<INotificationSender> _senders;
    private readonly ISettingsProvider _settings;
    private readonly IDateTimeProvider _clock;

    public AlertDigest(IApplicationDbContext context, IEnumerable<INotificationSender> senders, ISettingsProvider settings, IDateTimeProvider clock)
    {
        _context = context;
        _senders = senders;
        _settings = settings;
        _clock = clock;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var sender in _senders)
        {
            if (!await sender.IsConfiguredAsync(cancellationToken))
            {
                continue;
            }

            await SendDigestAsync(sender, cancellationToken);
            await RemindCriticalAsync(sender, cancellationToken);
        }
    }

    private async Task SendDigestAsync(INotificationSender sender, CancellationToken cancellationToken)
    {
        var minutes = await _settings.GetDecimalAsync(
            AlertDigestSettingsKeys.DigestIntervalMinutes, AlertDigestSettingsKeys.DefaultDigestIntervalMinutes, cancellationToken);
        var now = _clock.UtcNow;
        var waiting = await _context.Notifications
            .Where(n => n.Channel == sender.Channel && n.Status == NotificationStatus.Pending)
            .OrderBy(n => n.CreatedAtUtc).ThenBy(n => n.Id)
            .ToListAsync(cancellationToken);
        if (waiting.Count == 0 || waiting[0].CreatedAtUtc > now.AddMinutes(-(double)minutes))
        {
            return;
        }

        var (success, error) = await TrySendAsync(
            sender, waiting.Count == 1 ? waiting[0].Title : $"📋 ملخّص: {waiting.Count} تنبيه", BuildBody(waiting), cancellationToken);
        foreach (var notification in waiting)
        {
            if (success || notification.CreatedAtUtc < now - GiveUpAfter)
            {
                Record(notification, now, success, error);
            }
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>صف InApp عليه محاولة إرسال = انبعت تذكيره. (بلا التذكير، صفوف InApp ما إلها محاولات أبدًا).</summary>
    private async Task RemindCriticalAsync(INotificationSender sender, CancellationToken cancellationToken)
    {
        var minutes = await _settings.GetDecimalAsync(
            AlertDigestSettingsKeys.CriticalReminderMinutes, AlertDigestSettingsKeys.DefaultCriticalReminderMinutes, cancellationToken);
        if (minutes <= 0)
        {
            return;
        }

        var now = _clock.UtcNow;
        var dueBefore = now.AddMinutes(-(double)minutes);
        var notOlderThan = dueBefore - GiveUpAfter;
        var unread = await _context.Notifications
            .Where(n => n.Channel == NotificationChannel.InApp && n.Severity == NotificationSeverity.Critical && n.Status != NotificationStatus.Read
                        && n.CreatedAtUtc <= dueBefore && n.CreatedAtUtc > notOlderThan && !n.DeliveryAttempts.Any())
            .OrderBy(n => n.CreatedAtUtc).ThenBy(n => n.Id)
            .ToListAsync(cancellationToken);
        if (unread.Count == 0)
        {
            return;
        }

        var (success, _) = await TrySendAsync(
            sender, unread.Count == 1 ? "🔴 تذكير — تنبيه خطير ما انقرأ" : $"🔴 تذكير — {unread.Count} تنبيهات خطيرة ما انقرأت",
            Trim(string.Join("\n", unread.Select(n => $"- {n.Title}")) + "\nعلّمها مقروءة من لوحة التنبيهات بعد ما تراجعها."), cancellationToken);
        if (!success)
        {
            return;
        }

        foreach (var notification in unread)
        {
            Record(notification, now, true, null);
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>إضافة صريحة: مفتاح السجل بينولد بالكود، فـEF بيحسبه تعديل لصف مش موجود لو انضاف لتنبيه محمّل من القاعدة.</summary>
    private void Record(Notification notification, DateTime now, bool success, string? error) =>
        _context.NotificationLogs.Add(notification.RecordDeliveryAttempt(now, success, error is { Length: > 1000 } ? error[..1000] : error));

    private static async Task<(bool Success, string? Error)> TrySendAsync(INotificationSender sender, string title, string body, CancellationToken cancellationToken)
    {
        try
        {
            return await sender.SendAsync(title, body, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>كم واحد: نصهم كامل. كتار: عدد لكل نوع (النوع = العنوان قبل " — ") وأول كم عنوان، والتفاصيل بلوحة التنبيهات.</summary>
    internal static string BuildBody(IReadOnlyList<Notification> alerts)
    {
        if (alerts.Count == 1)
        {
            return alerts[0].Message;
        }

        if (alerts.Count <= FullMessagesUpTo && alerts.Sum(a => a.Title.Length + a.Message.Length) < MaxBodyLength)
        {
            return string.Join("\n\n", alerts.Select(a => $"🔸 {a.Title}\n{a.Message}"));
        }

        var body = new StringBuilder();
        foreach (var kind in alerts.GroupBy(a => KindOf(a.Title)).OrderByDescending(g => g.Count()))
        {
            body.Append("🔸 ").Append(kind.Key).Append(": ").Append(kind.Count()).Append('\n');
            foreach (var detail in kind.Select(a => DetailOf(a.Title)).Where(d => d.Length > 0).Take(MaxTitlesPerKind))
            {
                body.Append("   - ").Append(detail).Append('\n');
            }

            if (kind.Count() > MaxTitlesPerKind)
            {
                body.Append("   - و").Append(kind.Count() - MaxTitlesPerKind).Append(" غيرهم\n");
            }
        }

        return Trim(body.Append("التفاصيل بلوحة التنبيهات.").ToString());
    }

    private const string Separator = " — ";
    private static string KindOf(string title) => title.IndexOf(Separator, StringComparison.Ordinal) is var i and > 0 ? title[..i] : title;
    private static string DetailOf(string title) => title.IndexOf(Separator, StringComparison.Ordinal) is var i and > 0 ? title[(i + Separator.Length)..] : "";
    private static string Trim(string text) => text.Length <= MaxBodyLength ? text : text[..MaxBodyLength] + "…";
}
