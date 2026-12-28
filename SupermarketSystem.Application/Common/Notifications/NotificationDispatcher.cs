using Microsoft.Extensions.Logging;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Domain.Notifications;

namespace SupermarketSystem.Application.Common.Notifications;

/// <summary>
/// ═══════════════════════════════════════════════════════════════════
/// تحذير استخدام مهم — لازم يُستدعى بعد نجاح commit للعملية الأساسية،
/// لا أثناءها:
/// ═══════════════════════════════════════════════════════════════════
/// هذا الميثود بيحفظ حاله (SaveChangesAsync خاصة فيه) وبيرسل فعليًا عبر
/// تلغرام لو مفعّل — يعني استدعاؤه من *داخل* معاملة عملية بيع/تقفيل
/// صندوق (قبل ما تلتزم) بيخلق خطر حقيقي: رسالة تلغرام حقيقية تنبعث عن
/// شي لسه ممكن ينعكس (rollback) بعدين. يُستدعى فقط بعد ما
/// ITransactionalExecutor.ExecuteAsync يرجع نجاح، لا من جوّا الـdelegate
/// نفسها.
/// ═══════════════════════════════════════════════════════════════════
///
/// TargetUserId = null دايمًا هون — كل تنبيهات هذا النظام حاليًا "عامة"
/// (بلا مستقبل بشري محدد)، لأنه ما في نظام صلاحيات/أدوار فعلي يحدد "مين
/// المدير" (راجع تعليق Notification.TargetUserId بالـDomain). لما توجد
/// مصادقة حقيقية (D11)، هذا الصف بالذات هو اللي رح يتوسّع لدعم استهداف
/// مستخدم/دور محدد.
/// </summary>
public sealed class NotificationDispatcher : INotificationDispatcher
{
    private const int MaxTitleLength = 200;
    private const int MaxMessageLength = 2000;

    private readonly IApplicationDbContext _context;
    private readonly IEnumerable<INotificationSender> _senders;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ISettingsProvider _settingsProvider;
    private readonly ILogger<NotificationDispatcher> _logger;

    public NotificationDispatcher(
        IApplicationDbContext context,
        IEnumerable<INotificationSender> senders,
        IDateTimeProvider dateTimeProvider,
        ISettingsProvider settingsProvider,
        ILogger<NotificationDispatcher> logger)
    {
        _context = context;
        _senders = senders;
        _dateTimeProvider = dateTimeProvider;
        _settingsProvider = settingsProvider;
        _logger = logger;
    }

    public async Task NotifyAsync(
        string title, string message, CancellationToken cancellationToken,
        NotificationSeverity severity = NotificationSeverity.Warning,
        string? link = null)
    {
        try
        {
            // العمودين محدودين (عنوان 200، رسالة 2000) - نص أطول (فاتورة فيها أصناف كتير مثلًا) كان رح يفشّل
            // الحفظ ويضيع التنبيه كله بصمت.
            if (title.Length > MaxTitleLength)
            {
                title = title[..(MaxTitleLength - 1)] + "…";
            }

            if (message.Length > MaxMessageLength)
            {
                message = message[..(MaxMessageLength - 1)] + "…";
            }

            // سجل "داخل النظام" — دايمًا يُنشأ، بغض النظر عن نجاح أي قناة
            // خارجية. هذا هو اللي endpoint الـpolling بيقرأ منه.
            _context.Notifications.Add(new Notification(targetUserId: null, title, message, NotificationChannel.InApp, severity, link));

            // بالقنوات الخارجية (تلغرام) الخطورة بتنكتب بأول العنوان - هناك ما في لون ولا فلتر.
            var externalTitle = severity switch
            {
                NotificationSeverity.Critical => $"🔴 خطير — {title}",
                NotificationSeverity.Warning => $"🟠 {title}",
                _ => title
            };

            // أفضل جهد لكل قناة خارجية مسجَّلة (تلغرام حاليًا). كل قناة
            // بتاخد سجل Notification منفصل خاص فيها — عشان محاولات الإرسال
            // والحالة (نجح/فشل) تنعرض بدقة لكل قناة لحالها.
            foreach (var sender in _senders)
            {
                var channelNotification = new Notification(targetUserId: null, title, message, sender.Channel, severity);
                _context.Notifications.Add(channelNotification);

                // مش خطير = بيستنى الملخّص (AlertDigest) بحالة Pending، بدل رسالة لكل تنبيه.
                if (severity != NotificationSeverity.Critical
                    && await _settingsProvider.GetDecimalAsync(
                        AlertDigestSettingsKeys.DigestIntervalMinutes, AlertDigestSettingsKeys.DefaultDigestIntervalMinutes, cancellationToken) > 0
                    && await sender.IsConfiguredAsync(cancellationToken))
                {
                    continue;
                }

                bool success;
                string? errorMessage;

                try
                {
                    (success, errorMessage) = await sender.SendAsync(externalTitle, message, cancellationToken);
                }
                catch (Exception ex)
                {
                    // فشل الاتصال (شبكة، انتهاء مهلة) لا يستحق ما يوصل
                    // للمستدعي — بس هادئ ويُسجَّل كمحاولة فاشلة.
                    success = false;
                    errorMessage = ex.Message;
                }

                channelNotification.RecordDeliveryAttempt(_dateTimeProvider.UtcNow, success, errorMessage);
            }

            // حفظ خاص بهذا الميثود — مستقل عن أي معاملة استدعته (لازم
            // تكون هي أصلًا التزمت قبل ما نوصل هون، حسب التحذير بالأعلى).
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            // فشل تسجيل الإشعار نفسه ما لازم يفشّل العملية اللي استدعته —
            // هي أصلًا خلصت والتزمت. نسجّل باللوج ونكمل.
            _logger.LogError(ex, "فشل تسجيل/إرسال إشعار: {Title}", title);
        }
    }
}
