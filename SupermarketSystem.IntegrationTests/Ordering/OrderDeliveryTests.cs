using SupermarketSystem.Domain.Ordering;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Domain.Sales;
using SupermarketSystem.IntegrationTests.Common;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Ordering;

/// <summary>"طلع مع السائق" (28/12/2026): الفكة، والمبلغ المتثبّت، والكاش اللي بيدخل الصندوق بس لما الكاشير يستلمه. كله HTTP.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class OrderDeliveryTests : IntegrationTestBase
{
    private static readonly Guid Cash = TestDataBuilder.CashPaymentMethodId, Visa = TestDataBuilder.VisaPaymentMethodId;
    private Guid _product, _unit, _productBranch, _driver;
    private HttpClient _admin = null!, _cashier = null!, _driverClient = null!;

    public OrderDeliveryTests(DatabaseFixture fixture) : base(fixture) { }

    private async Task SetupAsync()
    {
        using var scope = CreateScope();
        var db = CreateDbContext(scope);
        await TestDataBuilder.EnsureDocumentSequencesProvisionedAsync(db, Fixture.TestBranchId);
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, "صنف توصيل");
        await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, 10m);
        await TestDataBuilder.SetStockAsync(db, product.Id, Fixture.TestBranchId, 500m);
        (_product, _unit) = (product.Id, unit.Id);
        _productBranch = (await db.ProductBranches.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.ProductId == product.Id)).Id;
        _admin = await CreateAuthenticatedClientAsync();
        (_, _cashier) = await UserAsync(UsersTestDataHelper.CashierRoleId, "delivery.cashier");
        (_driver, _driverClient) = await UserAsync(UsersTestDataHelper.DriverRoleId, "delivery.driver");
        // 50 كاش بالصندوق عشان في منين تطلع الفكة.
        await JsonAsync(await _cashier.PostAsJsonAsync("/api/v1/sales", new
        {
            branchId = Fixture.TestBranchId, clientRequestId = Guid.NewGuid(), invoiceLevelDiscountAmount = 0,
            items = new[] { new { productId = _product, productUnitId = _unit, quantity = 5, manualDiscountAmount = 0 } },
            payments = new[] { new { paymentMethodId = Cash, amount = 50, clientRequestId = Guid.NewGuid() } }
        }));
    }

    private async Task<(Guid Id, HttpClient Client)> UserAsync(Guid role, string prefix)
    {
        var (id, name) = await UsersTestDataHelper.CreateUserWithRoleReturningUsernameAsync(Fixture.Factory.Services, Fixture.TestBranchId, role, prefix);
        return (id, await LoginHelper.LoginAsAsync(Fixture, name, UsersTestDataHelper.DefaultPassword, "Cashier"));
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    /// <summary>طلب مقبول بـ20 د.أ.</summary>
    private async Task<Guid> OrderAsync(string phone, string? coupon = null)
    {
        var (customer, _) = await OrderingTestDataHelper.CustomerClientAsync(Fixture, phone);
        var id = (await JsonAsync(await customer.PostAsJsonAsync("/api/v1/orders", new
        {
            branchId = Fixture.TestBranchId, items = new[] { new { productId = _product, productUnitId = _unit, quantity = 2 } }, couponCode = coupon
        }))).GetProperty("orderId").GetGuid();
        await JsonAsync(await _cashier.PostAsync($"/api/v1/orders/{id}/accept", null));
        return id;
    }

    private Task<HttpResponseMessage> DispatchAsync(Guid order, decimal change, Guid? driver = null, string? name = null, Guid? key = null) =>
        _cashier.PostAsJsonAsync($"/api/v1/orders/{order}/dispatch", new { driverId = driver, driverName = name, changeFloat = change, clientRequestId = key ?? Guid.NewGuid() });

    private Task<HttpResponseMessage> SettleAsync(Guid order, Guid method, decimal amount, decimal? received) =>
        _cashier.PostAsJsonAsync($"/api/v1/orders/{order}/complete", new
        {
            payments = new[] { new { paymentMethodId = method, amount, externalReference = (string?)null } }, clientRequestId = order, receivedCash = received
        });

    private Task<HttpResponseMessage> ReturnAsync(Guid order, decimal received) =>
        _cashier.PostAsJsonAsync($"/api/v1/orders/{order}/return-delivery", new { receivedCash = received });

    /// <summary>تقفيل بالمبلغ اللي بإيد الكاشير فعلًا: لازم يطلع مطابق.</summary>
    private async Task CloseBalancedAsync(decimal counted)
    {
        var closing = await JsonAsync(await _admin.PostAsJsonAsync("/api/v1/cash-closings", new
        {
            branchId = Fixture.TestBranchId, businessDate = DateOnly.FromDateTime(DateTime.UtcNow), countedCash = counted,
            countedDetails = Array.Empty<object>(), clientRequestId = Guid.NewGuid()
        }));
        Assert.Equal(0m, closing.GetProperty("variance").GetDecimal());
    }

    private async Task<List<Notification>> AlertsAsync(string prefix)
    {
        using var scope = CreateScope();
        return await CreateDbContext(scope).Notifications.AsNoTracking()
            .Where(n => n.Channel == NotificationChannel.InApp && n.Title.StartsWith(prefix)).OrderBy(n => n.CreatedAtUtc).ToListAsync();
    }

    private async Task<(List<SaleInvoice> Invoices, decimal Stock)> StateAsync(Guid order)
    {
        using var scope = CreateScope();
        var db = CreateDbContext(scope);
        return (await db.SaleInvoices.IgnoreQueryFilters().AsNoTracking().Where(s => s.ClientRequestId == order).ToListAsync(),
            await db.Stocks.IgnoreQueryFilters().AsNoTracking().Where(s => s.ProductId == _product).SumAsync(s => s.QuantityOnHand));
    }

    [Fact]
    public async Task الفكة_والنقص_والسداد_والتقفيل_والسائق_برّا_مطابق_والسعر_متثبّت()
    {
        await SetupAsync();
        var order = await OrderAsync("0794000001");
        var key = Guid.NewGuid();
        var dispatched = await JsonAsync(await DispatchAsync(order, 10m, _driver, key: key));
        Assert.Equal(20m, dispatched.GetProperty("amountDue").GetDecimal());
        // الرد ضاع: نفس الطلعة، مش فكة تانية.
        Assert.Equal(dispatched.GetProperty("id").GetGuid(), (await JsonAsync(await DispatchAsync(order, 10m, _driver, key: key))).GetProperty("id").GetGuid());

        // السعر ارتفع والسائق بالطريق: هو قبض 20.
        await JsonAsync(await _admin.PostAsJsonAsync($"/api/v1/products/{_product}/branches/{_productBranch}/price-change-requests", new { requestedPrice = 12m }));
        using (var scope = CreateScope())
        {
            Assert.Equal(12m, (await CreateDbContext(scope).ProductBranches.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == _productBranch)).SellingPrice);
        }

        var mine = (await JsonAsync(await _driverClient.GetAsync("/api/v1/driver/my-deliveries")))[0];
        Assert.Equal((20m, 30m), (mine.GetProperty("estimatedTotal").GetDecimal(), mine.GetProperty("cashToHandOver").GetDecimal()));
        await JsonAsync(await _driverClient.PostAsJsonAsync($"/api/v1/driver/deliveries/{order}/complete", new { paymentMethodId = Cash, amountCollected = 20m, clientRequestId = Guid.NewGuid() }));
        var during = await StateAsync(order);
        Assert.Empty(during.Invoices);
        Assert.Equal(495m, during.Stock);

        // تقفيل والمصاري بجيبة السائق: 50 - 10 فكة، بلا عجز على الكاشير.
        await CloseBalancedAsync(40m);
        Assert.Contains("طلبات لسا مع السائق", Assert.Single(await AlertsAsync("رقابة وردية")).Message);

        var row = (await JsonAsync(await _cashier.GetAsync($"/api/v1/orders?branchId={Fixture.TestBranchId}"))).GetProperty("items")[0];
        Assert.Equal(20m, row.GetProperty("estimatedTotal").GetDecimal());
        Assert.Equal(Cash, row.GetProperty("delivery").GetProperty("reportedPaymentMethodId").GetGuid());
        Assert.Equal(HttpStatusCode.BadRequest, (await SettleAsync(order, Cash, 20m, 31m)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SettleAsync(order, Cash, 24m, null)).StatusCode);

        // المطلوب 30، سلّم 25.
        await JsonAsync(await SettleAsync(order, Cash, 20m, 25m));
        await JsonAsync(await SettleAsync(order, Cash, 20m, 25m));
        var after = await StateAsync(order);
        var invoice = Assert.Single(after.Invoices);
        Assert.Equal((20m, 20m), (invoice.TotalAmount, invoice.TotalPaidAmount));
        Assert.Equal(493m, after.Stock);
        var alert = Assert.Single(await AlertsAsync("سائق سلّم ناقص"));
        Assert.Equal(NotificationSeverity.Critical, alert.Severity);
        Assert.Contains("5.000", alert.Title);
        await CloseBalancedAsync(25m);

        var shortage = Assert.Single((await JsonAsync(await _cashier.GetAsync($"/api/v1/orders/driver-shortages?branchId={Fixture.TestBranchId}"))).EnumerateArray());
        Assert.Equal(5m, shortage.GetProperty("remaining").GetDecimal());
        var repay = $"/api/v1/orders/driver-shortages/{shortage.GetProperty("deliveryId").GetGuid()}/repay";
        Assert.Equal(HttpStatusCode.BadRequest, (await _cashier.PostAsJsonAsync(repay, new { amount = 6m, remaining = 5m })).StatusCode);
        await JsonAsync(await _cashier.PostAsJsonAsync(repay, new { amount = 3m, remaining = 5m }));
        Assert.Equal(HttpStatusCode.Conflict, (await _cashier.PostAsJsonAsync(repay, new { amount = 3m, remaining = 5m })).StatusCode);
        await JsonAsync(await _cashier.PostAsJsonAsync(repay, new { amount = 2m, remaining = 2m }));
        Assert.Empty((await JsonAsync(await _cashier.GetAsync("/api/v1/orders/driver-shortages"))).EnumerateArray());
        await CloseBalancedAsync(5m);
    }

    [Fact]
    public async Task تعديل_الكوبون_وإيقاف_الصنف_والسائق_بالطريق_ما_بيعلّقوا_الطلب()
    {
        await SetupAsync();
        using (var scope = CreateScope())
        {
            var db = CreateDbContext(scope);
            db.Coupons.Add(new Coupon("ROAD10", "خصم الطريق", CouponDiscountType.Percent, 10m, null, 0m,
                DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddDays(7), null, 5, null));
            await db.SaveChangesAsync();
        }

        var order = await OrderAsync("0794000021", "ROAD10");
        Assert.Equal(18m, (await JsonAsync(await DispatchAsync(order, 0m, _driver))).GetProperty("amountDue").GetDecimal());

        using (var scope = CreateScope())
        {
            var db = CreateDbContext(scope);
            await db.Coupons.Where(c => c.Code == "ROAD10").ExecuteUpdateAsync(s => s.SetProperty(c => c.Value, 5m));
            await db.ProductBranches.IgnoreQueryFilters().Where(p => p.Id == _productBranch).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsAvailableForSale, false));
        }

        var settled = await JsonAsync(await SettleAsync(order, Cash, 18m, 18m));
        Assert.Contains(settled.GetProperty("reviewFlags").EnumerateArray(), f => f.GetString()!.Contains("انوقف بيعه"));
        var invoice = Assert.Single((await StateAsync(order)).Invoices);
        Assert.Equal((18m, 18m, 2m), (invoice.TotalAmount, invoice.TotalPaidAmount, invoice.DiscountAmountSnapshot));
    }

    [Fact]
    public async Task طلب_أكبر_من_أي_دفعة_لحالها_بيتسكّر_والمنتهية_ما_بتنختار()
    {
        await SetupAsync();
        using (var scope = CreateScope())
        {
            var db = CreateDbContext(scope);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, "صنف دفعات توصيل", isBatchTracked: true);
            await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, 10m);
            foreach (var (number, days, stock) in new[] { ("OLD", -3, 9m), ("A", 5, 1m), ("B", 30, 1.5m) })
            {
                var batch = await TestDataBuilder.CreateBatchAsync(db, product.Id, Fixture.TestBranchId, number, 1m, today.AddDays(days));
                await TestDataBuilder.SetStockAsync(db, product.Id, Fixture.TestBranchId, stock, batch.Id);
            }
            (_product, _unit) = (product.Id, unit.Id);
        }

        // في دفعة منتهية بتكفي لحالها، وهي بآخر الدور بس أحسن من ما يعلق الطلب.
        var order = await OrderAsync("0794000022");
        await JsonAsync(await SettleAsync(order, Cash, 20m, null));
        Assert.Equal(9.5m, (await StateAsync(order)).Stock);

        // بلا المنتهية: 1 + 1.5 والطلب 2 = من الأكبر، والمجموع مضبوط.
        using (var scope = CreateScope())
        {
            var db = CreateDbContext(scope);
            await db.Stocks.IgnoreQueryFilters().Where(s => s.ProductId == _product && s.QuantityOnHand > 5m).ExecuteUpdateAsync(s => s.SetProperty(x => x.QuantityOnHand, 0m));
        }
        var second = await OrderAsync("0794000023");
        await JsonAsync(await SettleAsync(second, Cash, 20m, null));
        Assert.Equal(0.5m, (await StateAsync(second)).Stock);
    }

    [Fact]
    public async Task رجع_بلا_تسليم_وطلع_مع_واحد_من_برّا_والدفع_كليك_بيرجّع_الفكة_بس()
    {
        await SetupAsync();
        var order = await OrderAsync("0794000002");
        Assert.Equal(HttpStatusCode.BadRequest, (await DispatchAsync(order, 5m)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await DispatchAsync(order, -1m, _driver)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ReturnAsync(order, 0m)).StatusCode);
        await JsonAsync(await DispatchAsync(order, 5m, _driver));

        // وهو برّا: لا طلعة تانية، ولا رفض، ولا تغيير سائق.
        Assert.Equal(HttpStatusCode.Conflict, (await DispatchAsync(order, 5m, name: "غيره")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _cashier.PostAsJsonAsync($"/api/v1/orders/{order}/reject", new { reason = "س" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _cashier.PostAsJsonAsync($"/api/v1/orders/{order}/assign-driver", new { driverId = _driver })).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await ReturnAsync(order, 6m)).StatusCode);
        Assert.Equal(1m, (await JsonAsync(await ReturnAsync(order, 4m))).GetProperty("shortage").GetDecimal());
        Assert.True((await JsonAsync(await ReturnAsync(order, 4m))).GetProperty("wasReplay").GetBoolean());
        Assert.Empty((await JsonAsync(await _driverClient.GetAsync("/api/v1/driver/my-deliveries"))).EnumerateArray());
        await CloseBalancedAsync(49m);

        await JsonAsync(await DispatchAsync(order, 7m, name: "  تكسي أبو خالد "));
        var row = (await JsonAsync(await _cashier.GetAsync("/api/v1/orders"))).GetProperty("items")[0];
        Assert.Equal("تكسي أبو خالد", row.GetProperty("driverName").GetString());
        // دفع فيزا: بيرجّع الفكة بس، ونسيان المبلغ = كامل.
        await JsonAsync(await SettleAsync(order, Visa, 20m, null));
        Assert.Equal(20m, Assert.Single((await StateAsync(order)).Invoices).TotalPaidAmount);
        await CloseBalancedAsync(0m);
        Assert.Single(await AlertsAsync("سائق سلّم ناقص"));
    }

    [Fact]
    public async Task سباق_طلعتين_واستلام_ورجوع_نتيجة_وحدة_والصندوق_مطابق()
    {
        await SetupAsync();
        var drawer = 50m;
        for (var i = 0; i < 6; i++)
        {
            var order = await OrderAsync($"079400010{i}");
            var outs = await Task.WhenAll(DispatchAsync(order, 3m, _driver), DispatchAsync(order, 3m, name: "برّاني"));
            Assert.Single(outs, r => r.IsSuccessStatusCode);

            var settle = SettleAsync(order, Cash, 20m, 23m);
            var back = ReturnAsync(order, 3m);
            await Task.WhenAll(settle, back);
            Assert.All(new[] { settle.Result, back.Result }, r => Assert.True((int)r.StatusCode < 500, r.StatusCode.ToString()));
            Assert.True(settle.Result.IsSuccessStatusCode || back.Result.IsSuccessStatusCode);
            // رجع أول والاستلام بعده = بيعة عادية بالمحل بـ20، والفكة رجعت: بالحالتين الصندوق +20.
            if (settle.Result.IsSuccessStatusCode)
            {
                drawer += 20m;
            }

            Assert.Equal(settle.Result.IsSuccessStatusCode ? 1 : 0, (await StateAsync(order)).Invoices.Count);
        }

        await CloseBalancedAsync(drawer);
    }
}
