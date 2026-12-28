using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Notifications.MarkNotificationsRead;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.IntegrationTests.Common;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Notifications;

/// <summary>الخطير فورًا، والباقي بملخّص واحد، وتذكير بالخطير اللي ما انقرأ (28/12/2026).</summary>
[Collection(DatabaseCollection.Name)]
public sealed class AlertDigestTests : IntegrationTestBase
{
    public AlertDigestTests(DatabaseFixture fixture) : base(fixture) { }

    private sealed class Clock : IDateTimeProvider
    {
        public DateTime UtcNow { get; set; } = DateTime.UtcNow;
    }

    private sealed class Phone : INotificationSender
    {
        public bool Online = true, Configured = true;
        public List<(string Title, string Body)> Received { get; } = new();
        public NotificationChannel Channel => NotificationChannel.Telegram;
        public Task<bool> IsConfiguredAsync(CancellationToken cancellationToken) => Task.FromResult(Configured);

        public Task<(bool Success, string? ErrorMessage)> SendAsync(string title, string message, CancellationToken cancellationToken)
        {
            if (!Online)
            {
                throw new HttpRequestException("no network");
            }

            Received.Add((title, message));
            return Task.FromResult<(bool, string?)>((true, null));
        }
    }

    private static NotificationDispatcher Dispatcher(IServiceScope scope, Phone phone, Clock clock) => new(
        scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), new INotificationSender[] { phone }, clock,
        scope.ServiceProvider.GetRequiredService<ISettingsProvider>(), NullLogger<NotificationDispatcher>.Instance);

    private async Task RunAsync(Phone phone, Clock clock)
    {
        using var scope = CreateScope();
        await new AlertDigest(
            scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), new INotificationSender[] { phone },
            scope.ServiceProvider.GetRequiredService<ISettingsProvider>(), clock).RunAsync(CancellationToken.None);
    }

    [Fact]
    public async Task مئات_التنبيهات_بعد_انقطاع_بتوصل_رسالة_وحدة_والخطير_فورًا_ومقطوع_النت_ما_بيضيّعها()
    {
        var phone = new Phone();
        var clock = new Clock();
        using (var scope = CreateScope())
        {
            var dispatcher = Dispatcher(scope, phone, clock);
            for (var i = 0; i < 200; i++)
            {
                await dispatcher.NotifyAsync($"مراجعة مطلوبة — فاتورة SI-{i}", "سعر قديم", CancellationToken.None);
            }

            await dispatcher.NotifyAsync("ملخّص أسبوعي", "بلا إشي", CancellationToken.None, NotificationSeverity.Info);
            await dispatcher.NotifyAsync("تقفيل صندوق — عجز 50.000", "كاشير", CancellationToken.None, NotificationSeverity.Critical);
        }

        Assert.Equal("🔴 خطير — تقفيل صندوق — عجز 50.000", Assert.Single(phone.Received).Title);

        await RunAsync(phone, clock); // لسا ما مرّ وقت الملخّص
        Assert.Single(phone.Received);

        clock.UtcNow = DateTime.UtcNow.AddMinutes(31);
        phone.Online = false;
        await RunAsync(phone, clock);
        phone.Online = true;
        await RunAsync(phone, clock);
        await RunAsync(phone, clock); // ما بينعاد
        Assert.Equal(2, phone.Received.Count);
        var (title, body) = phone.Received[1];
        Assert.Equal("📋 ملخّص: 201 تنبيه", title);
        Assert.Contains("مراجعة مطلوبة: 200", body);
        Assert.Contains("SI-0", body);
        Assert.Contains("و197 غيرهم", body);
        Assert.Contains("ملخّص أسبوعي: 1", body);

        using var check = CreateScope();
        Assert.Equal(202, await CreateDbContext(check).Notifications.CountAsync(n => n.Channel == NotificationChannel.Telegram && n.Status == NotificationStatus.Sent));
        Assert.Equal(202, await CreateDbContext(check).Notifications.CountAsync(n => n.Channel == NotificationChannel.InApp && n.Status == NotificationStatus.Pending));
    }

    [Fact]
    public async Task تنبيه_واحد_بالملخّص_بيوصل_بنصه_الكامل_وقناة_غير_مفعّلة_ما_بتخزّن_إشي_يستنى()
    {
        var phone = new Phone();
        var clock = new Clock();
        using (var scope = CreateScope())
        {
            await Dispatcher(scope, phone, clock).NotifyAsync("إرجاع — RI-1", "رز 3", CancellationToken.None);
            await Dispatcher(scope, new Phone { Configured = false }, clock).NotifyAsync("إلغاء — SI-2", "بلا قناة", CancellationToken.None);
        }

        clock.UtcNow = DateTime.UtcNow.AddMinutes(31);
        await RunAsync(phone, clock);
        Assert.Equal(("إرجاع — RI-1", "رز 3"), Assert.Single(phone.Received));
    }

    [Fact]
    public async Task خطير_ما_انقرأ_بيذكّر_مرة_وحدة_والمقروء_لأ()
    {
        var phone = new Phone();
        var clock = new Clock();
        Guid seen;
        using (var scope = CreateScope())
        {
            await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
            var dispatcher = Dispatcher(scope, phone, clock);
            await dispatcher.NotifyAsync("تقفيل صندوق — عجز 1", "أ", CancellationToken.None, NotificationSeverity.Critical);
            await dispatcher.NotifyAsync("قفل حساب — kash", "ب", CancellationToken.None, NotificationSeverity.Critical);
            seen = await CreateDbContext(scope).Notifications.Where(n => n.Channel == NotificationChannel.InApp && n.Title.StartsWith("تقفيل")).Select(n => n.Id).SingleAsync();
            var marked = await scope.ServiceProvider.GetRequiredService<MarkNotificationsReadHandler>()
                .HandleAsync(new MarkNotificationsReadCommand(new[] { seen, Guid.NewGuid() }), CancellationToken.None);
            Assert.Equal(1, marked.Value);
        }

        phone.Received.Clear();
        clock.UtcNow = DateTime.UtcNow.AddMinutes(59);
        await RunAsync(phone, clock);
        Assert.Empty(phone.Received);

        clock.UtcNow = DateTime.UtcNow.AddMinutes(61);
        phone.Online = false;
        await RunAsync(phone, clock);
        phone.Online = true;
        await RunAsync(phone, clock);
        await RunAsync(phone, clock);
        var reminder = Assert.Single(phone.Received);
        Assert.Contains("تذكير", reminder.Title);
        Assert.Contains("قفل حساب — kash", reminder.Body);
        Assert.DoesNotContain("عجز", reminder.Body);

        // بيضل "غير مقروء" بلوحة التنبيهات بعد التذكير.
        using var check = CreateScope();
        var summary = await check.ServiceProvider.GetRequiredService<GetNotificationSummaryHandler>().HandleAsync(CancellationToken.None);
        Assert.Equal(1, summary.UnreadCritical);
    }

    [Fact]
    public async Task تعليم_مجموعة_فاضية_أو_فوق_الحد_مرفوض()
    {
        using var scope = CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<MarkNotificationsReadHandler>();
        Assert.True((await handler.HandleAsync(new MarkNotificationsReadCommand(Array.Empty<Guid>()), CancellationToken.None)).IsFailure);
        Assert.True((await handler.HandleAsync(new MarkNotificationsReadCommand(null!), CancellationToken.None)).IsFailure);
        Assert.True((await handler.HandleAsync(new MarkNotificationsReadCommand(Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToList()), CancellationToken.None)).IsFailure);
    }
}
