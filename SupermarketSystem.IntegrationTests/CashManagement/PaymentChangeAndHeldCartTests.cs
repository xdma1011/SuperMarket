using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.IntegrationTests.Common;
using Xunit;

namespace SupermarketSystem.IntegrationTests.CashManagement;

/// <summary>تغيير طريقة الدفع قبل التقفيل، والفواتير المعلّقة بملخّص الوردية (28/12/2026) - كله عبر HTTP بحسابات كاشير فعلية.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class PaymentChangeAndHeldCartTests : IntegrationTestBase
{
    private static readonly Guid Cash = TestDataBuilder.CashPaymentMethodId, Visa = TestDataBuilder.VisaPaymentMethodId;
    private Guid _product, _unit;

    public PaymentChangeAndHeldCartTests(DatabaseFixture fixture) : base(fixture) { }

    private async Task<HttpClient> CashierAsync(string prefix)
    {
        if (_product == Guid.Empty)
        {
            using var scope = CreateScope();
            var db = CreateDbContext(scope);
            await TestDataBuilder.EnsureDocumentSequencesProvisionedAsync(db, Fixture.TestBranchId);
            var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, "صنف نقل");
            await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, 10m);
            await TestDataBuilder.SetStockAsync(db, product.Id, Fixture.TestBranchId, 500m);
            (_product, _unit) = (product.Id, unit.Id);
        }

        var (_, name) = await UsersTestDataHelper.CreateUserWithRoleReturningUsernameAsync(
            Fixture.Factory.Services, Fixture.TestBranchId, UsersTestDataHelper.CashierRoleId, prefix);
        return await LoginHelper.LoginAsAsync(Fixture, name, UsersTestDataHelper.DefaultPassword, "Cashier");
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private async Task<(Guid Invoice, Guid Payment)> SellAsync(HttpClient cashier, Guid method)
    {
        var sale = await JsonAsync(await cashier.PostAsJsonAsync("/api/v1/sales", new
        {
            branchId = Fixture.TestBranchId, clientRequestId = Guid.NewGuid(), invoiceLevelDiscountAmount = 0,
            items = new[] { new { productId = _product, productUnitId = _unit, quantity = 1, manualDiscountAmount = 0 } },
            payments = new[] { new { paymentMethodId = method, amount = 10, clientRequestId = Guid.NewGuid() } }
        }));
        var id = sale.GetProperty("saleInvoiceId").GetGuid();
        return (id, await PaymentAsync(cashier, id));
    }

    private static async Task<Guid> PaymentAsync(HttpClient client, Guid invoice) =>
        Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/sales/{invoice}"))).GetProperty("payments").EnumerateArray()).GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> ChangeAsync(HttpClient client, (Guid Invoice, Guid Payment) sale, Guid to, string? reference = null, Guid? key = null) =>
        client.PostAsJsonAsync($"/api/v1/sales/{sale.Invoice}/payments/{sale.Payment}/change-method",
            new { paymentMethodId = to, externalReference = reference, clientRequestId = key ?? Guid.NewGuid() });

    private async Task<JsonElement> CloseAsync(decimal counted)
    {
        var admin = await CreateAuthenticatedClientAsync();
        return await JsonAsync(await admin.PostAsJsonAsync("/api/v1/cash-closings", new
        {
            branchId = Fixture.TestBranchId, businessDate = DateOnly.FromDateTime(DateTime.UtcNow), countedCash = counted,
            countedDetails = Array.Empty<object>(), clientRequestId = Guid.NewGuid()
        }));
    }

    private async Task<List<Notification>> AlertsAsync(string prefix)
    {
        using var scope = CreateScope();
        return await CreateDbContext(scope).Notifications.AsNoTracking()
            .Where(n => n.Channel == NotificationChannel.InApp && n.Title.StartsWith(prefix)).OrderBy(n => n.CreatedAtUtc).ToListAsync();
    }

    [Fact]
    public async Task كاش_لفيزا_بدّه_رقم_عملية_وبينزّل_المتوقع_وبيوصل_تنبيه_وملخّص_ومرة_وحدة()
    {
        var cashier = await CashierAsync("change.a");
        var sale = await SellAsync(cashier, Cash);
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeAsync(cashier, sale, Visa, "  ")).StatusCode);

        var key = Guid.NewGuid();
        var first = await JsonAsync(await ChangeAsync(cashier, sale, Visa, "REF-1", key));
        var again = await JsonAsync(await ChangeAsync(cashier, sale, Visa, "REF-1", key));
        Assert.True(again.GetProperty("wasReplay").GetBoolean());
        Assert.Equal(first.GetProperty("paymentId").GetGuid(), again.GetProperty("paymentId").GetGuid());
        // الدفعة القديمة انعكست: ما بتنتقل مرة تانية.
        Assert.Equal(HttpStatusCode.NotFound, (await ChangeAsync(cashier, sale, Visa, "REF-2")).StatusCode);

        var detail = await JsonAsync(await cashier.GetAsync($"/api/v1/sales/{sale.Invoice}"));
        Assert.Equal(0m, detail.GetProperty("remainingDebt").GetDecimal());
        Assert.Equal(Visa, Assert.Single(detail.GetProperty("refundableByMethod").EnumerateArray()).GetProperty("paymentMethodId").GetGuid());

        var alert = Assert.Single(await AlertsAsync("نقل دفعة من كاش"));
        Assert.Equal(NotificationSeverity.Warning, alert.Severity);
        Assert.Contains("10.000 من كاش لـفيزا", alert.Message);
        Assert.Contains("REF-1", alert.Message);

        var closing = await CloseAsync(0m);
        Assert.Equal(0m, closing.GetProperty("variance").GetDecimal());
        Assert.Equal(10m, closing.GetProperty("details").EnumerateArray().Single(d => d.GetProperty("paymentMethodId").GetGuid() == Visa).GetProperty("expectedAmount").GetDecimal());
        var watch = Assert.Single(await AlertsAsync("رقابة وردية"));
        Assert.Contains("تغيير طريقة الدفع:", watch.Message);
        Assert.Contains("10.000 كاش ← فيزا", watch.Message);
    }

    [Fact]
    public async Task فيزا_لكاش_بلا_تنبيه_وبيزيد_المطلوب_من_الصندوق_ونفس_رقم_العملية_تنبيه_خطير()
    {
        var cashier = await CashierAsync("change.b");
        await JsonAsync(await ChangeAsync(cashier, await SellAsync(cashier, Visa), Cash));
        Assert.Empty(await AlertsAsync("نقل دفعة من كاش"));

        await JsonAsync(await ChangeAsync(cashier, await SellAsync(cashier, Cash), Visa, "SAME"));
        await JsonAsync(await ChangeAsync(cashier, await SellAsync(cashier, Cash), Visa, "SAME"));
        Assert.Equal(new[] { NotificationSeverity.Warning, NotificationSeverity.Critical }, (await AlertsAsync("نقل دفعة من كاش")).Select(a => a.Severity));
        Assert.Equal(0m, (await CloseAsync(10m)).GetProperty("variance").GetDecimal());
    }

    [Fact]
    public async Task ممنوع_بعد_التقفيل_وعلى_فاتورة_غيره_أو_ملغاة_أو_لنفس_الطريقة()
    {
        var cashier = await CashierAsync("change.c");
        var other = await CashierAsync("change.d");
        var admin = await CreateAuthenticatedClientAsync();
        var sale = await SellAsync(cashier, Cash);
        Assert.Equal(HttpStatusCode.Forbidden, (await ChangeAsync(other, sale, Visa, "X")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeAsync(cashier, sale, Cash)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ChangeAsync(cashier, sale, Guid.NewGuid(), "X")).StatusCode);

        var voided = await SellAsync(cashier, Cash);
        await JsonAsync(await cashier.PostAsJsonAsync($"/api/v1/sales/{voided.Invoice}/void", new { reason = 1 }));
        Assert.False((await ChangeAsync(cashier, voided, Visa, "X")).IsSuccessStatusCode);

        // الإدارة بتغيّر فاتورة غيرها، بس ولا حدا بعد التقفيل.
        await JsonAsync(await ChangeAsync(admin, sale, Visa, "ADMIN"));
        var late = await SellAsync(cashier, Cash);
        await CloseAsync(10m);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ChangeAsync(cashier, late, Visa, "X")).StatusCode);
        admin = await CreateAuthenticatedClientAsync(); // CloseAsync فتح جلسة أدمن جديدة وطيّرت القديمة
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ChangeAsync(admin, late, Visa, "X")).StatusCode);
    }

    [Fact]
    public async Task نقل_نفس_الدفعة_من_جهازين_بنفس_اللحظة_بيصير_مرة_وحدة()
    {
        var cashier = await CashierAsync("change.e");
        var sale = await SellAsync(cashier, Cash);
        var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => ChangeAsync(cashier, sale, Visa, $"R{i}")));
        Assert.Single(replies, r => r.IsSuccessStatusCode);
        Assert.DoesNotContain(replies, r => (int)r.StatusCode >= 500);
        var closing = await CloseAsync(0m);
        Assert.Equal(0m, closing.GetProperty("variance").GetDecimal());
    }

    [Fact]
    public async Task المعلّقة_المحذوفة_والناقصة_والباقية_بتطلع_بملخّص_ورديتها_مرة_وحدة()
    {
        var cashier = await CashierAsync("held.a");
        Task<HttpResponseMessage> Report(Guid cart, string outcome, decimal total, decimal? sold, string items, DateTime at, Guid? branch = null) =>
            cashier.PostAsJsonAsync("/api/v1/cashier-sync/held-carts", new
            {
                cartId = cart, branchId = branch ?? Fixture.TestBranchId, outcome, total, soldTotal = sold, items, note = "أبو أحمد", heldAtUtc = at, occurredAtUtc = at
            });

        var now = DateTime.UtcNow;
        var (deleted, left) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.False((await JsonAsync(await Report(deleted, "Discarded", 24m, null, "زيت ×3", now))).GetProperty("wasReplay").GetBoolean());
        Assert.True((await JsonAsync(await Report(deleted, "Discarded", 24m, null, "زيت ×3", now))).GetProperty("wasReplay").GetBoolean());
        await JsonAsync(await Report(Guid.NewGuid(), "SoldForLess", 20m, 5m, "رز ×4", now));
        await JsonAsync(await Report(left, "LeftAtClosing", 7m, null, "شاي ×1", now));
        await JsonAsync(await Report(left, "LeftAtClosing", 7m, null, "شاي ×1", now.AddSeconds(30))); // التقفيل انعاد
        Assert.Equal(HttpStatusCode.Forbidden, (await Report(Guid.NewGuid(), "Discarded", 1m, null, "x", now, Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Report(Guid.NewGuid(), "Discarded", -1m, null, "x", now)).StatusCode);

        await CloseAsync(0m);
        var watch = Assert.Single(await AlertsAsync("رقابة وردية"));
        Assert.Equal(NotificationSeverity.Warning, watch.Severity);
        Assert.Contains("24.000 (أبو أحمد) - زيت ×3", watch.Message);
        Assert.Contains("كانت 20.000 وانباعت بـ5.000", watch.Message);
        Assert.Equal(2, watch.Message.Split("شاي ×1").Length);
        await CloseAsync(0m);
        Assert.Single(await AlertsAsync("رقابة وردية"));
    }
}
