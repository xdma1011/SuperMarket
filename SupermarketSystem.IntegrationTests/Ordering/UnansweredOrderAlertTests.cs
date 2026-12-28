using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Ordering.UnansweredOrders;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.IntegrationTests.Common;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Ordering;

/// <summary>طلب زبون بلا رد = تنبيه خطير مرة وحدة (28/12/2026).</summary>
[Collection(DatabaseCollection.Name)]
public sealed class UnansweredOrderAlertTests : IntegrationTestBase
{
    public UnansweredOrderAlertTests(DatabaseFixture fixture) : base(fixture) { }

    private sealed class Clock : IDateTimeProvider
    {
        public DateTime UtcNow { get; init; }
    }

    private async Task<Guid> OrderAsync(string phone)
    {
        var (product, unit, _) = await OrderingTestDataHelper.CreateSellableProductAsync(Fixture.Factory.Services, Fixture.TestBranchId);
        var (client, _) = await OrderingTestDataHelper.CustomerClientAsync(Fixture, phone);
        var response = await client.PostAsJsonAsync("/api/v1/orders", new
        {
            CustomerName = "أبو علي", BranchId = Fixture.TestBranchId, Items = new[] { new { ProductId = product, ProductUnitId = unit, Quantity = 1m } }
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("orderId").GetGuid();
    }

    /// <summary>بلا مستخدم، زي الخدمة الخلفية بالضبط.</summary>
    private async Task<List<Notification>> RunAsync(int minutesLater)
    {
        using var scope = CreateScope();
        var services = scope.ServiceProvider;
        await new UnansweredOrderAlert(
            services.GetRequiredService<IApplicationDbContext>(), services.GetRequiredService<ISettingsProvider>(),
            new Clock { UtcNow = DateTime.UtcNow.AddMinutes(minutesLater) }, services.GetRequiredService<INotificationDispatcher>()).RunAsync(CancellationToken.None);
        return await CreateDbContext(scope).Notifications.AsNoTracking()
            .Where(n => n.Channel == NotificationChannel.InApp && n.Title.StartsWith("طلب زبون بلا رد")).ToListAsync();
    }

    [Fact]
    public async Task بينبّه_بعد_خمس_دقايق_مرة_وحدة_والمقبول_والمرفوض_والقديم_لأ()
    {
        var waiting = await OrderAsync("0791000001");
        var accepted = await OrderAsync("0791000002");
        var rejected = await OrderAsync("0791000003");
        var admin = await CreateAuthenticatedClientAsync();
        Assert.True((await admin.PostAsync($"/api/v1/orders/{accepted}/accept", null)).IsSuccessStatusCode);
        Assert.True((await admin.PostAsJsonAsync($"/api/v1/orders/{rejected}/reject", new { reason = "خلص" })).IsSuccessStatusCode);

        Assert.Empty(await RunAsync(3));
        Assert.Empty(await RunAsync(60 * 25)); // السيرفر كان مطفي يوم كامل
        await RunAsync(6);
        var alert = Assert.Single(await RunAsync(9));
        Assert.Equal(NotificationSeverity.Critical, alert.Severity);
        Assert.Contains(waiting.ToString(), alert.LinkRoute);
        Assert.Contains("0791000001", alert.Message);
    }
}
