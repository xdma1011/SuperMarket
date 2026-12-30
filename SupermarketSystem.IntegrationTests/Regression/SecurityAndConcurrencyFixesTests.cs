using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Customers.RedeemLoyaltyPoints;
using SupermarketSystem.Application.Employees;
using SupermarketSystem.Application.Ordering.Coupons;
using SupermarketSystem.Application.Ordering.GetMyDeliveries;
using SupermarketSystem.Application.Partners;
using SupermarketSystem.Application.System.UpdateSecretSetting;
using SupermarketSystem.Domain.Customers;
using SupermarketSystem.Domain.Employees;
using SupermarketSystem.Domain.Identity;
using SupermarketSystem.Domain.Ordering;
using SupermarketSystem.Domain.Partners;
using SupermarketSystem.IntegrationTests.Common;
using SupermarketSystem.IntegrationTests.Ordering;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Regression;

/// <summary>أغلاط أمان وتزامن انلقت بفحص 23/12/2026 - اختبار لكل إصلاح.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class SecurityAndConcurrencyFixesTests : IntegrationTestBase
{
    public SecurityAndConcurrencyFixesTests(DatabaseFixture fixture) : base(fixture) { }

    private const int Parallel = 5;

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    private async Task<(Guid UserId, string Username)> CashierAsync() => await UsersTestDataHelper.CreateUserWithRoleReturningUsernameAsync(
        Fixture.Factory.Services, Fixture.TestBranchId, UsersTestDataHelper.CashierRoleId, "fix.cashier");

    private async Task<HttpResponseMessage> PlaceOrderAsync(string phone, object body)
    {
        var (customer, _) = await OrderingTestDataHelper.CustomerClientAsync(Fixture, phone);
        return await customer.PostAsJsonAsync("/api/v1/orders", body);
    }

    private object OrderBody(Guid productId, Guid unitId, string? couponCode = null) => new
    {
        customerName = (string?)null, branchId = Fixture.TestBranchId, deliveryNote = (string?)null,
        deliveryLatitude = (decimal?)null, deliveryLongitude = (decimal?)null,
        items = new[] { new { productId, productUnitId = unitId, quantity = 1m } }, couponCode
    };

    // ===== الطلبات =====

    [Fact]
    public async Task تسليم_نفس_الطلب_من_أكتر_من_جهاز_بنفس_اللحظة_فاتورة_وحدة()
    {
        var (productId, unitId, price) = await OrderingTestDataHelper.CreateSellableProductAsync(Fixture.Factory.Services, Fixture.TestBranchId);
        var admin = await CreateAuthenticatedClientAsync();
        using (var scope = CreateScope())
        {
            await TestDataBuilder.EnsureDocumentSequencesProvisionedAsync(CreateDbContext(scope), Fixture.TestBranchId);
        }

        var orderId = (await JsonAsync(await PlaceOrderAsync("0795550001", OrderBody(productId, unitId)))).GetProperty("orderId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/orders/{orderId}/accept", null)).StatusCode);

        var responses = await Task.WhenAll(Enumerable.Range(0, Parallel).Select(_ => admin.PostAsJsonAsync($"/api/v1/orders/{orderId}/complete", new
        {
            Payments = new[] { new { PaymentMethodId = TestDataBuilder.CashPaymentMethodId, Amount = price, ExternalReference = (string?)null } },
            ClientRequestId = Guid.NewGuid()
        })));

        Assert.Contains(responses, r => r.IsSuccessStatusCode);
        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);

        using var check = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(check, Fixture);
        var db = CreateDbContext(check);
        Assert.Equal(1, await db.SaleInvoices.CountAsync());
        Assert.Equal(OrderStatus.Completed, await db.Orders.Where(o => o.Id == orderId).Select(o => o.Status).SingleAsync());
    }

    [Fact]
    public async Task طلب_كرتونة_بكوبون_سعره_التقديري_ومبلغ_السائق_والفاتورة_نفس_الرقم()
    {
        Guid productId, cartonId;
        using (var scope = CreateScope())
        {
            await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
            var db = CreateDbContext(scope);
            var (product, _) = await TestDataBuilder.CreateActiveProductAsync(db, "صنف كرتونة", isBatchTracked: true);
            await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, 1m);
            var carton = product.AddUnit("كرتونة", 12m, isBaseUnit: false);
            db.ProductUnits.Add(carton);
            await db.SaveChangesAsync();
            // الأقرب انتهاء فيها حبتين بس - ما بتكفي كرتونة
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var small = await TestDataBuilder.CreateBatchAsync(db, product.Id, Fixture.TestBranchId, "SMALL", 0.5m, today.AddDays(5));
            var big = await TestDataBuilder.CreateBatchAsync(db, product.Id, Fixture.TestBranchId, "BIG", 0.5m, today.AddDays(50));
            await TestDataBuilder.SetStockAsync(db, product.Id, Fixture.TestBranchId, 2m, small.Id);
            await TestDataBuilder.SetStockAsync(db, product.Id, Fixture.TestBranchId, 24m, big.Id);
            (productId, cartonId) = (product.Id, carton.Id);
        }

        var admin = await CreateAuthenticatedClientAsync();
        await JsonAsync(await admin.PostAsJsonAsync("/api/v1/coupons", new
        {
            code = "CARTON-1", title = "دينار", discountType = (int)CouponDiscountType.FixedAmount, value = 1m, maxDiscountAmount = (decimal?)null,
            minOrderAmount = 10m, startAtUtc = DateTime.UtcNow.AddHours(-1), endAtUtc = DateTime.UtcNow.AddDays(1), customerId = (Guid?)null,
            maxUsesPerCustomer = 1, maxTotalUses = (int?)null
        }));
        var placed = await JsonAsync(await PlaceOrderAsync("0795556001", OrderBody(productId, cartonId, "CARTON-1")));
        Assert.Equal(12m, placed.GetProperty("estimatedTotal").GetDecimal());
        var orderId = placed.GetProperty("orderId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/orders/{orderId}/accept", null)).StatusCode);

        decimal toCollect;
        using (var scope = CreateScope())
        {
            await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
            await CreateDbContext(scope).Orders.Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s.SetProperty(o => o.DriverId, Fixture.AdminUserId));
            var deliveries = await scope.ServiceProvider.GetRequiredService<GetMyDeliveriesHandler>().HandleAsync(CancellationToken.None);
            toCollect = Assert.Single(deliveries).EstimatedTotal;
        }

        Assert.Equal(11m, toCollect);
        var completed = await JsonAsync(await admin.PostAsJsonAsync($"/api/v1/orders/{orderId}/complete", new
        {
            Payments = new[] { new { PaymentMethodId = TestDataBuilder.CashPaymentMethodId, Amount = toCollect, ExternalReference = (string?)null } },
            ClientRequestId = Guid.NewGuid()
        }));
        Assert.Equal(11m, completed.GetProperty("totalAmount").GetDecimal());

        using var check = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(check, Fixture);
        var left = await CreateDbContext(check).Stocks.AsNoTracking().Where(s => s.ProductId == productId)
            .OrderBy(s => s.QuantityOnHand).Select(s => s.QuantityOnHand).ToListAsync();
        Assert.Equal(new[] { 2m, 12m }, left);
    }

    [Fact]
    public async Task كوبون_لاستعمال_واحد_ما_بينحجز_مرتين_بطلبات_متزامنة()
    {
        var (productId, unitId, _) = await OrderingTestDataHelper.CreateSellableProductAsync(Fixture.Factory.Services, Fixture.TestBranchId);
        var admin = await CreateAuthenticatedClientAsync();
        await JsonAsync(await admin.PostAsJsonAsync("/api/v1/coupons", new
        {
            code = "ONCE-ONLY", title = "مرة وحدة", discountType = (int)CouponDiscountType.FixedAmount, value = 0.5m, maxDiscountAmount = (decimal?)null,
            minOrderAmount = 0m, startAtUtc = DateTime.UtcNow.AddHours(-1), endAtUtc = DateTime.UtcNow.AddDays(1), customerId = (Guid?)null,
            maxUsesPerCustomer = 1, maxTotalUses = 1
        }));

        var responses = await Task.WhenAll(Enumerable.Range(0, Parallel).Select(i =>
            PlaceOrderAsync($"079555100{i}", OrderBody(productId, unitId, "ONCE-ONLY"))));

        Assert.Equal(1, responses.Count(r => r.IsSuccessStatusCode));
        using var check = CreateScope();
        Assert.Equal(1, await CreateDbContext(check).CouponRedemptions.CountAsync());
    }

    [Fact]
    public async Task استبدال_نقاط_متزامن_ما_بينزّل_الرصيد_تحت_الصفر()
    {
        Guid customerId;
        using (var scope = CreateScope())
        {
            var db = CreateDbContext(scope);
            customerId = (await TestDataBuilder.CreateCustomerAsync(db, "زبون نقاط", "0795552000")).Id;
            db.CustomerLoyaltyPointsEntries.Add(new CustomerLoyaltyPointsEntry(customerId, 100, LoyaltyPointsReason.EarnedFromOrder, null, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var results = await Task.WhenAll(Enumerable.Range(0, Parallel).Select(async _ =>
        {
            using var scope = CreateScope();
            return await scope.ServiceProvider.GetRequiredService<RedeemLoyaltyPointsHandler>()
                .HandleAsync(new RedeemLoyaltyPointsCommand(customerId, 60), CancellationToken.None);
        }));

        Assert.Equal(1, results.Count(r => r.IsSuccess));
        using var check = CreateScope();
        Assert.Equal(40, await CreateDbContext(check).CustomerLoyaltyPointsEntries.Where(e => e.CustomerId == customerId).SumAsync(e => e.Points));
    }

    [Fact]
    public async Task خصم_نفس_السلفة_من_راتبين_متزامنين_بيمشي_مرة_وحدة()
    {
        Guid employeeId;
        async Task<bool> PayAsync(EmployeePaymentType type, decimal amount, decimal deducted)
        {
            using var scope = CreateScope();
            await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
            var result = await scope.ServiceProvider.GetRequiredService<RecordEmployeePaymentHandler>().HandleAsync(new RecordEmployeePaymentCommand(
                employeeId, type, amount, deducted, 2026, 11, false, null, null, Guid.NewGuid()), CancellationToken.None);
            return result.IsSuccess;
        }

        using (var scope = CreateScope())
        {
            await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
            var employee = new Employee(Fixture.TestBranchId, "موظف سلفة", null, 300m, null);
            var db = CreateDbContext(scope);
            db.Employees.Add(employee);
            await db.SaveChangesAsync();
            employeeId = employee.Id;
        }

        Assert.True(await PayAsync(EmployeePaymentType.Advance, 100m, 0m));
        var results = await Task.WhenAll(Enumerable.Range(0, Parallel).Select(_ => PayAsync(EmployeePaymentType.Salary, 300m, 100m)));
        Assert.Equal(1, results.Count(ok => ok));
    }

    [Fact]
    public async Task موظف_إله_بقية_بيقبض_راتبه_بلا_خصم_والخصم_بيضل_مرفوض()
    {
        using var scope = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
        var db = CreateDbContext(scope);
        var employee = new Employee(Fixture.TestBranchId, "موظف إله بقية", null, 300m, null);
        db.Employees.Add(employee);
        // انخصم منه 5 حق بضاعة وبعدها رجّعها: رصيده -5
        db.EmployeePayments.Add(EmployeePayment.Salary(employee.Id, Fixture.TestBranchId, 300m, 5m, 2026, 10, false, DateTime.UtcNow.AddDays(-1), null, User.SystemUserId, Guid.NewGuid()));
        await db.SaveChangesAsync();

        Task<Result<RecordEmployeePaymentResponse>> PayAsync(decimal deducted) => scope.ServiceProvider.GetRequiredService<RecordEmployeePaymentHandler>().HandleAsync(
            new RecordEmployeePaymentCommand(employee.Id, EmployeePaymentType.Salary, 300m, deducted, 2026, 11, false, null, null, Guid.NewGuid()), CancellationToken.None);

        Assert.True((await PayAsync(1m)).IsFailure);
        var paid = await PayAsync(0m);
        Assert.True(paid.IsSuccess, paid.Error?.Message);
        Assert.Equal(-5m, paid.Value.OutstandingAdvance);
    }

    // ===== كود الشريك =====

    private static string Sha(string value) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private async Task<(HttpClient Cashier, Guid ChallengeId)> OtpAsync()
    {
        Guid challengeId;
        using (var scope = CreateScope())
        {
            await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
            await TestDataBuilder.SetSettingAsync(scope, PartnerVerificationSettingsKeys.TelegramOtpEnabled, true);
            var db = CreateDbContext(scope);
            var partner = new Partner(Fixture.TestBranchId, "شريك الكود", PartnerType.Capital, null, null, null);
            db.Partners.Add(partner);
            var challenge = new PartnerOtpChallenge(
                Fixture.TestBranchId, partner.Id, Sha("123456"), 5m, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(5), Fixture.AdminUserId);
            db.PartnerOtpChallenges.Add(challenge);
            await db.SaveChangesAsync();
            challengeId = challenge.Id;
        }

        var (_, name) = await CashierAsync();
        return (await LoginHelper.LoginAsAsync(Fixture, name, UsersTestDataHelper.DefaultPassword, appType: "Cashier"), challengeId);
    }

    private Task<HttpResponseMessage> WithdrawAsync(HttpClient cashier, Guid challengeId, string code) =>
        cashier.PostAsJsonAsync("/api/v1/partner-withdrawals/verified", new
        {
            branchId = Fixture.TestBranchId, username = (string?)null, password = (string?)null, amount = 5m, notes = (string?)null,
            clientRequestId = Guid.NewGuid(), otpChallengeId = challengeId, otpCode = code, barcode = (string?)null
        });

    [Fact]
    public async Task كود_الشريك_بيمشي_لسحب_واحد_حتى_لو_انبعت_متزامن()
    {
        var (cashier, challengeId) = await OtpAsync();
        var responses = await Task.WhenAll(Enumerable.Range(0, Parallel).Select(_ => WithdrawAsync(cashier, challengeId, "123456")));

        Assert.Equal(1, responses.Count(r => r.IsSuccessStatusCode));
        Assert.All(responses.Where(r => !r.IsSuccessStatusCode), r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        using var check = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(check, Fixture);
        Assert.Equal(1, await CreateDbContext(check).PartnerWithdrawals.CountAsync());
    }

    [Fact]
    public async Task تخمين_متزامن_بيحرق_كود_الشريك()
    {
        var (cashier, challengeId) = await OtpAsync();
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => WithdrawAsync(cashier, challengeId, $"00000{i}")));
        Assert.Equal(HttpStatusCode.Forbidden, (await WithdrawAsync(cashier, challengeId, "123456")).StatusCode);
    }

    // ===== الجلسات وكلمات السر =====

    private async Task<(HttpClient Client, string Refresh)> SessionAsync(string username, string password)
    {
        var json = await JsonAsync(await LoginHelper.LoginRawAsync(Fixture, username, password, "Cashier", Fixture.TestBranchId));
        var client = Fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", json.GetProperty("accessToken").GetString());
        return (client, json.GetProperty("refreshToken").GetString()!);
    }

    private async Task<HttpStatusCode> RefreshAsync(string refreshToken) =>
        (await CreateAnonymousClient().PostAsJsonAsync("/api/v1/auth/refresh", new { RefreshToken = refreshToken })).StatusCode;

    [Fact]
    public async Task موظف_انتقل_لفرع_تاني_جلسته_على_الفرع_القديم_بتوقف()
    {
        var (userId, username) = await CashierAsync();
        var (client, refresh) = await SessionAsync(username, UsersTestDataHelper.DefaultPassword);
        Guid otherBranch;
        using (var scope = CreateScope())
        {
            otherBranch = (await TestDataBuilder.CreateBranchAsync(CreateDbContext(scope), "فرع انتقال", "FIXMOV")).Id;
        }

        var admin = await CreateAuthenticatedClientAsync();
        var moved = await admin.PutAsJsonAsync($"/api/v1/users/{userId}", new
        {
            fullName = "كاشير منقول", email = $"{Guid.NewGuid():N}@test.local", roleId = UsersTestDataHelper.CashierRoleId, branchId = otherBranch, isActive = true
        });
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/my-permissions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await RefreshAsync(refresh));
    }

    [Fact]
    public async Task ربط_الفرع_انشال_من_ورا_التجديد_ما_بيعطي_توكن_بالفرع_القديم()
    {
        var (userId, username) = await CashierAsync();
        var (_, refresh) = await SessionAsync(username, UsersTestDataHelper.DefaultPassword);
        using (var scope = CreateScope())
        {
            await CreateDbContext(scope).UserBranches.Where(ub => ub.UserId == userId).ExecuteDeleteAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, await RefreshAsync(refresh));
    }

    [Fact]
    public async Task تغيير_كلمة_السر_بده_الحالية_وبيلغي_الجلسات_التانية_بس()
    {
        const string newPassword = "New_P@ss_456";
        var (_, username) = await CashierAsync();
        var (mine, myRefresh) = await SessionAsync(username, UsersTestDataHelper.DefaultPassword);
        // نفس الحساب مفتوح بتطبيق تاني (جلسة لكل نوع تطبيق)
        var otherLogin = await JsonAsync(await LoginHelper.LoginRawAsync(Fixture, username, UsersTestDataHelper.DefaultPassword, "Admin", Fixture.TestBranchId));
        var otherRefresh = otherLogin.GetProperty("refreshToken").GetString()!;

        var wrong = await mine.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "غلط", newPassword });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var tooShort = await mine.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = UsersTestDataHelper.DefaultPassword, newPassword = "123" });
        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);

        var changed = await mine.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = UsersTestDataHelper.DefaultPassword, newPassword });
        Assert.True(changed.IsSuccessStatusCode, await changed.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await mine.GetAsync("/api/v1/auth/my-permissions")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await RefreshAsync(myRefresh));
        Assert.Equal(HttpStatusCode.Forbidden, await RefreshAsync(otherRefresh));
        Assert.False((await LoginHelper.LoginRawAsync(Fixture, username, UsersTestDataHelper.DefaultPassword, "Cashier", Fixture.TestBranchId)).IsSuccessStatusCode);
        Assert.True((await LoginHelper.LoginRawAsync(Fixture, username, newPassword, "Cashier", Fixture.TestBranchId)).IsSuccessStatusCode);
    }

    [Fact]
    public async Task الأدمن_بيحط_كلمة_سر_جديدة_وجلسات_الموظف_بتنلغى_والكاشير_ممنوع()
    {
        var (userId, username) = await CashierAsync();
        var (cashier, _) = await SessionAsync(username, UsersTestDataHelper.DefaultPassword);
        var forbidden = await cashier.PostAsJsonAsync($"/api/v1/users/{Fixture.AdminUserId}/reset-password", new { newPassword = "Hacked_123" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var admin = await CreateAuthenticatedClientAsync();
        var reset = await admin.PostAsJsonAsync($"/api/v1/users/{userId}/reset-password", new { newPassword = "Reset_P@ss_1" });
        Assert.True(reset.IsSuccessStatusCode, await reset.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await cashier.GetAsync("/api/v1/auth/my-permissions")).StatusCode);
        Assert.True((await LoginHelper.LoginRawAsync(Fixture, username, "Reset_P@ss_1", "Cashier", Fixture.TestBranchId)).IsSuccessStatusCode);
    }

    // ===== تلغرام =====

    private const string Secret = "fix-webhook-secret";

    private async Task SetWebhookSecretAsync(string value)
    {
        using var scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<UpdateSecretSettingHandler>()
            .HandleAsync(new UpdateSecretSettingCommand("Telegram.WebhookSecret", value), CancellationToken.None);
    }

    private static object Contact(long chatId, long fromId, long? contactUserId, string phone) => new
    {
        message = new { chat = new { id = chatId }, from = new { id = fromId }, contact = new { phone_number = phone, user_id = contactUserId } }
    };

    [Fact]
    public async Task رسالة_تلغرام_بلا_سر_مضبوط_ما_بتربط_وبسر_صح_بتربط_رقم_المرسل_نفسه_بس()
    {
        var client = CreateAnonymousClient();
        await SetWebhookSecretAsync("");
        Assert.False((await client.PostAsJsonAsync("/api/v1/telegram/webhook", Contact(77, 77, 77, "962795553001"))).IsSuccessStatusCode);

        await SetWebhookSecretAsync(Secret);
        try
        {
            client.DefaultRequestHeaders.Add("X-Telegram-Bot-Api-Secret-Token", Secret);
            // جهة اتصال شخص تاني (رقم الشريك مثلًا) مبعوتة من محادثة غريب
            Assert.True((await client.PostAsJsonAsync("/api/v1/telegram/webhook", Contact(77, 77, 88, "962795553002"))).IsSuccessStatusCode);
            Assert.True((await client.PostAsJsonAsync("/api/v1/telegram/webhook", Contact(77, 77, null, "962795553003"))).IsSuccessStatusCode);
            // رقمه هو
            Assert.True((await client.PostAsJsonAsync("/api/v1/telegram/webhook", Contact(77, 77, 77, "962795553004"))).IsSuccessStatusCode);
        }
        finally
        {
            await SetWebhookSecretAsync(""); // الكاش عمره عمر التشغيلة
        }

        using var scope = CreateScope();
        var link = Assert.Single(await CreateDbContext(scope).TelegramChatLinks.AsNoTracking().ToListAsync());
        Assert.EndsWith("795553004", link.Phone);
    }

    // ===== البيعة باسم اللي باعها، وقائمة الفروع =====

    [Fact]
    public async Task بيعة_من_الطابور_بعتها_كاشير_تاني_بتضل_باسم_البائع_وغريب_عن_الفرع_ما_بينقبل()
    {
        var (productId, unitId, price) = await OrderingTestDataHelper.CreateSellableProductAsync(Fixture.Factory.Services, Fixture.TestBranchId);
        using (var scope = CreateScope())
        {
            await TestDataBuilder.EnsureDocumentSequencesProvisionedAsync(CreateDbContext(scope), Fixture.TestBranchId);
        }

        var (sellerId, _) = await CashierAsync();
        var (senderId, senderName) = await CashierAsync();
        var sender = await LoginHelper.LoginAsAsync(Fixture, senderName, UsersTestDataHelper.DefaultPassword, appType: "Cashier");

        async Task<Guid> SellAsync(Guid soldBy)
        {
            var json = await JsonAsync(await sender.PostAsJsonAsync("/api/v1/sales", new
            {
                branchId = Fixture.TestBranchId, clientRequestId = Guid.NewGuid(), customerId = (Guid?)null, invoiceLevelDiscountAmount = 0m,
                items = new[] { new { productId, productUnitId = unitId, quantity = 1m, manualDiscountAmount = 0m, productBatchId = (Guid?)null } },
                payments = new[] { new { paymentMethodId = TestDataBuilder.CashPaymentMethodId, amount = price, externalReference = (string?)null, clientRequestId = Guid.NewGuid() } },
                soldByUserId = soldBy
            }));
            using var scope = CreateScope();
            await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
            var saleId = json.GetProperty("saleInvoiceId").GetGuid();
            return await CreateDbContext(scope).SaleInvoices.Where(s => s.Id == saleId).Select(s => s.CreatedByUserId!.Value).SingleAsync();
        }

        Assert.Equal(sellerId, await SellAsync(sellerId));
        Assert.Equal(senderId, await SellAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task قائمة_الفروع_لأي_موظف_والتعديل_للي_معه_صلاحية_بس()
    {
        var (_, name) = await CashierAsync();
        var cashier = await LoginHelper.LoginAsAsync(Fixture, name, UsersTestDataHelper.DefaultPassword, appType: "Cashier");
        Assert.Equal(HttpStatusCode.OK, (await cashier.GetAsync("/api/v1/branches")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.PostAsJsonAsync("/api/v1/branches", new { name = "x", code = "XX1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateAnonymousClient().GetAsync("/api/v1/branches")).StatusCode);
    }
}
