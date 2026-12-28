using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Inventory.CreateStockTransfer;
using SupermarketSystem.Application.Inventory.ReceiveStockTransfer;
using SupermarketSystem.Application.Ordering.CompleteOrder;
using SupermarketSystem.Application.Ordering.RejectOrder;
using SupermarketSystem.Application.Purchasing.CompletePurchaseInvoice;
using SupermarketSystem.Application.Purchasing.PurchaseInvoiceDrafts;
using SupermarketSystem.Application.Sales.CompleteSale;
using SupermarketSystem.Application.Sales.ProcessReturn;
using SupermarketSystem.Domain.Common;
using SupermarketSystem.Domain.Ordering;
using SupermarketSystem.Domain.Purchasing;
using SupermarketSystem.Domain.Sales;
using SupermarketSystem.Infrastructure.Persistence;
using SupermarketSystem.Infrastructure.Services;
using SupermarketSystem.IntegrationTests.Common;
using SupermarketSystem.IntegrationTests.Ordering;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Regression;

/// <summary>أغلاط مصاري انمسكت بمحاكاة "شرطي المالية" ومراجعتين (23/12/2026) - اختبار لكل إصلاح.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class FinancePoliceTests : IntegrationTestBase
{
    private static readonly Guid Cash = TestDataBuilder.CashPaymentMethodId;
    private static readonly Guid Visa = TestDataBuilder.VisaPaymentMethodId;

    public FinancePoliceTests(DatabaseFixture fixture) : base(fixture) { }

    private async Task<IServiceScope> AdminScopeAsync()
    {
        var scope = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
        return scope;
    }

    private static T Get<T>(IServiceScope scope) where T : notnull => scope.ServiceProvider.GetRequiredService<T>();

    private async Task<(Guid ProductId, Guid UnitId)> ProductAsync(AppDbContext db, decimal price, decimal stock = 100m, Guid? branchId = null)
    {
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, $"صنف {Guid.NewGuid():N}");
        await TestDataBuilder.CreateProductBranchAsync(db, product.Id, branchId ?? Fixture.TestBranchId, price);
        if (stock > 0)
        {
            await TestDataBuilder.SetStockAsync(db, product.Id, branchId ?? Fixture.TestBranchId, stock);
        }

        return (product.Id, unit.Id);
    }

    private static CompleteSaleItemDto Item(Guid productId, Guid unitId, decimal quantity, decimal discount = 0m) =>
        new(productId, unitId, quantity, discount, null);

    private static CompleteSalePaymentDto Pay(Guid method, decimal amount, string? reference = null) => new(method, amount, reference, Guid.NewGuid());

    private Task<Result<CompleteSaleResponse>> TrySellAsync(
        IServiceScope scope, CompleteSaleItemDto[] items, CompleteSalePaymentDto[] payments, decimal invoiceDiscount = 0m, Guid? customerId = null, Guid? branchId = null) =>
        Get<CompleteSaleHandler>(scope).HandleAsync(new CompleteSaleCommand(
            branchId ?? Fixture.TestBranchId, Guid.NewGuid(), customerId, invoiceDiscount, items, payments), CancellationToken.None);

    private static async Task BuyAsync(IServiceScope scope, Guid branchId, Guid productId, Guid unitId, decimal quantity, decimal cost)
    {
        var supplier = await TestDataBuilder.CreateSupplierAsync(Get<AppDbContext>(scope));
        var result = await Get<CompletePurchaseInvoiceHandler>(scope).HandleAsync(new CompletePurchaseInvoiceCommand(
            branchId, supplier.Id, null, new[] { new CompletePurchaseInvoiceItemDto(productId, unitId, quantity, cost, null, null, null) }),
            CancellationToken.None);
        Assert.True(result.IsSuccess, result.Error?.Message);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {body}");
        return string.IsNullOrWhiteSpace(body) ? default : JsonDocument.Parse(body).RootElement;
    }

    private static decimal D(JsonElement e, string name) => e.GetProperty(name).GetDecimal();

    // ===== كسور الفلس =====

    [Theory]
    [InlineData(1.250)]        // الكاشير الجديد: مبلغ مقرّب
    [InlineData(1.24975)]      // كاشير قديم أو بيعة معلّقة بالطابور: مبلغ بكسور فلس
    public async Task بيعة_وزن_بكسر_فلس_بتنقبل_ومجموعها_مبلغ_بينقبض(double paid)
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 4.999m);

        var sale = await TrySellAsync(scope, new[] { Item(productId, unitId, 0.25m) }, new[] { Pay(Cash, (decimal)paid) });

        Assert.True(sale.IsSuccess, sale.Error?.Message);
        var invoice = await db.SaleInvoices.AsNoTracking().Include(s => s.Payments).SingleAsync(s => s.Id == sale.Value.SaleInvoiceId);
        Assert.Equal(1.250m, invoice.TotalAmount);
        Assert.Equal(1.250m, Assert.Single(invoice.Payments).Amount);
    }

    // ===== فيزا بلا رقم مرجع =====

    [Fact]
    public async Task بيعة_فيزا_من_الكاشير_بلا_رقم_مرجع_بتنقبل_وبتنكتب_غير_مسجّل_ومرتجعها_كمان()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 2m);

        var sale = await TrySellAsync(scope, new[] { Item(productId, unitId, 1m) }, new[] { Pay(Visa, 2m) });
        Assert.True(sale.IsSuccess, sale.Error?.Message);
        Assert.Equal("غير مسجّل", (await db.SaleInvoices.AsNoTracking().Include(s => s.Payments)
            .SingleAsync(s => s.Id == sale.Value.SaleInvoiceId)).Payments.Single().ExternalReference);

        var refund = await ReturnAsync(scope, db, sale.Value.SaleInvoiceId, 1m, (Visa, 2m));
        Assert.True(refund.IsSuccess, refund.Error?.Message);
    }

    // ===== الإرجاع =====

    private static async Task<Result<ProcessReturnResponse>> ReturnAsync(
        IServiceScope scope, AppDbContext db, Guid saleId, decimal quantity, params (Guid Method, decimal Amount)[] refunds)
    {
        var itemId = await db.SaleInvoiceItems.AsNoTracking().Where(i => i.SaleInvoiceId == saleId).Select(i => i.Id).SingleAsync();
        return await Get<ProcessReturnHandler>(scope).HandleAsync(new ProcessReturnCommand(
            saleId, Guid.NewGuid(), ReturnReason.WrongItem, null, new[] { new ProcessReturnItemDto(itemId, quantity) },
            refunds.Select(r => new ProcessReturnPaymentDto(r.Method, r.Amount, null, Guid.NewGuid())).ToArray()), CancellationToken.None);
    }

    [Fact]
    public async Task ما_بيترجّع_كاش_أكتر_من_اللي_اندفع_كاش_والتوزيع_على_الطريقتين_بينقبل()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 10m);
        var sale = await TrySellAsync(scope, new[] { Item(productId, unitId, 10m) }, new[] { Pay(Cash, 1m), Pay(Visa, 99m, "V-1") });
        Assert.True(sale.IsSuccess, sale.Error?.Message);

        var allCash = await ReturnAsync(scope, db, sale.Value.SaleInvoiceId, 5m, (Cash, 50m));
        Assert.True(allCash.IsFailure);

        var http = await CreateAuthenticatedClientAsync();
        var methods = (await JsonAsync(await http.GetAsync($"/api/v1/sales/{sale.Value.SaleInvoiceId}"))).GetProperty("refundableByMethod")
            .EnumerateArray().ToDictionary(m => m.GetProperty("paymentMethodId").GetGuid(), m => D(m, "amount"));
        Assert.Equal(1m, methods[Cash]);
        Assert.Equal(99m, methods[Visa]);

        using var second = await AdminScopeAsync();
        var split = await ReturnAsync(second, CreateDbContext(second), sale.Value.SaleInvoiceId, 5m, (Cash, 1m), (Visa, 49m));
        Assert.True(split.IsSuccess, split.Error?.Message);

        // الكاش خلص: المرة التانية ولا فلس كاش.
        using var third = await AdminScopeAsync();
        Assert.True((await ReturnAsync(third, CreateDbContext(third), sale.Value.SaleInvoiceId, 5m, (Cash, 1m), (Visa, 49m))).IsFailure);
    }

    // ===== تكلفة كل فرع =====

    [Fact]
    public async Task تكلفة_البيعة_من_مشتريات_نفس_الفرع_والنقل_بياخد_تكلفة_لحظة_الإرسال()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var other = await TestDataBuilder.CreateBranchAsync(db, "فرع شرطة", "POLICE-2");
        await TestDataBuilder.EnsureDocumentSequencesProvisionedAsync(db, other.Id);
        var (productId, unitId) = await ProductAsync(db, 5m, stock: 0m);
        await TestDataBuilder.CreateProductBranchAsync(db, productId, other.Id, 5m);
        await BuyAsync(scope, Fixture.TestBranchId, productId, unitId, 10m, 1m);
        await BuyAsync(scope, other.Id, productId, unitId, 10m, 3m);

        async Task<decimal?> SoldCostAsync(Guid branchId)
        {
            var sale = await TrySellAsync(scope, new[] { Item(productId, unitId, 1m) }, new[] { Pay(Cash, 5m) }, branchId: branchId);
            Assert.True(sale.IsSuccess, sale.Error?.Message);
            return await db.SaleInvoiceItems.IgnoreQueryFilters().AsNoTracking()
                .Where(i => i.SaleInvoiceId == sale.Value.SaleInvoiceId).Select(i => i.UnitCostSnapshot).SingleAsync();
        }

        // الأدمن شايف كل الفروع: كانت تطلع 2.000 (متوسط الفرعين) للاتنين.
        Assert.Equal(1m, await SoldCostAsync(Fixture.TestBranchId));
        Assert.Equal(3m, await SoldCostAsync(other.Id));

        // نقل 9 حبات بـ1.000، والمصدر انشرى عليه بسعر تاني قبل الاستلام: الموجود 9×3 (انباعت حبة) + 9×1 ÷ 18.
        var sent = await Get<CreateStockTransferHandler>(scope).HandleAsync(new CreateStockTransferCommand(
            Fixture.TestBranchId, other.Id, new[] { new CreateStockTransferItemDto(productId, unitId, 9m, null) }), CancellationToken.None);
        Assert.True(sent.IsSuccess, sent.Error?.Message);
        await BuyAsync(scope, Fixture.TestBranchId, productId, unitId, 10m, 9m);
        using var receiving = await AdminScopeAsync();
        var received = await Get<ReceiveStockTransferHandler>(receiving).HandleAsync(
            new ReceiveStockTransferCommand(sent.Value.StockTransferId), CancellationToken.None);
        Assert.True(received.IsSuccess, received.Error?.Message);
        Assert.Equal(2m, await SoldCostAsync(other.Id));
    }

    // ===== قرارات صاحب المشروع 23/12/2026: متوسط الرف، مرتجع الدين، البيع للموظف =====

    private static Task<decimal?> SoldCostAsync(AppDbContext db, Guid saleId) => db.SaleInvoiceItems.IgnoreQueryFilters().AsNoTracking()
        .Where(i => i.SaleInvoiceId == saleId).Select(i => i.UnitCostSnapshot).SingleAsync();

    private async Task<Guid> SellOneLineAsync(IServiceScope scope, Guid productId, Guid unitId, decimal quantity, decimal price)
    {
        var sale = await TrySellAsync(scope, new[] { Item(productId, unitId, quantity) }, new[] { Pay(Cash, quantity * price) });
        Assert.True(sale.IsSuccess, sale.Error?.Message);
        return sale.Value.SaleInvoiceId;
    }

    [Fact]
    public async Task التكلفة_متوسط_اللي_على_الرف_مش_كل_اللي_انشرى_من_أول_يوم()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 5m, stock: 0m);

        // 100 بدينار انباعوا كلهم، بعدين 100 بدينارين انباعوا: التكلفة 100 + 200 = 300 (قبل كانت 250).
        await BuyAsync(scope, Fixture.TestBranchId, productId, unitId, 100m, 1m);
        Assert.Equal(1m, await SoldCostAsync(db, await SellOneLineAsync(scope, productId, unitId, 100m, 5m)));
        await BuyAsync(scope, Fixture.TestBranchId, productId, unitId, 100m, 2m);
        Assert.Equal(2m, await SoldCostAsync(db, await SellOneLineAsync(scope, productId, unitId, 60m, 5m)));

        // ضل 40 بدينارين + 10 بسبعة = 3.000.
        await BuyAsync(scope, Fixture.TestBranchId, productId, unitId, 10m, 7m);
        var sale = await SellOneLineAsync(scope, productId, unitId, 20m, 5m);
        Assert.Equal(3m, await SoldCostAsync(db, sale));

        // ضل 30 بـ3 + 30 بـ5 = 4، وبعدها بيرجعوا الـ20 بتكلفتهم هم (3): (60×4 + 20×3) ÷ 80 = 3.75.
        await BuyAsync(scope, Fixture.TestBranchId, productId, unitId, 30m, 5m);
        var refund = await ReturnAsync(scope, db, sale, 20m, (Cash, 100m));
        Assert.True(refund.IsSuccess, refund.Error?.Message);
        Assert.Equal(3.75m, await SoldCostAsync(db, await SellOneLineAsync(scope, productId, unitId, 1m, 5m)));
    }

    [Fact]
    public async Task مرتجع_فاتورة_دين_بينزّل_الدين_أول_والكاش_بس_للزيادة()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 10m);
        var customer = await TestDataBuilder.CreateCustomerAsync(db, "زبون دين", "0791112223");
        // 5 حبات = 50، دفع 20 وعليه 30.
        var sale = await Get<CompleteSaleHandler>(scope).HandleAsync(new CompleteSaleCommand(
            Fixture.TestBranchId, Guid.NewGuid(), customer.Id, 0m, new[] { Item(productId, unitId, 5m) }, new[] { Pay(Cash, 20m) },
            AllowCreditSale: true), CancellationToken.None);
        Assert.True(sale.IsSuccess, sale.Error?.Message);
        var admin = await CreateAuthenticatedClientAsync();
        async Task<decimal> DebtAsync() => D(await JsonAsync(await admin.GetAsync($"/api/v1/sales/{sale.Value.SaleInvoiceId}")), "remainingDebt");
        Assert.Equal(30m, await DebtAsync());

        // رجّع حبة: بلا كاش أبدًا، والدين 20.
        var cash = await ReturnAsync(scope, db, sale.Value.SaleInvoiceId, 1m, (Cash, 1m));
        Assert.Equal("Return.RefundExceedsAmountPaid", cash.Error?.Code);
        using (var next = await AdminScopeAsync())
        {
            var one = await ReturnAsync(next, CreateDbContext(next), sale.Value.SaleInvoiceId, 1m);
            Assert.True(one.IsSuccess, one.Error?.Message);
        }

        Assert.Equal(20m, await DebtAsync());

        // رجّع 3 (30): 20 بتسكّر الدين و10 كاش - 11 مرفوضة.
        using (var next = await AdminScopeAsync())
        {
            var tooMuch = await ReturnAsync(next, CreateDbContext(next), sale.Value.SaleInvoiceId, 3m, (Cash, 11m));
            Assert.Equal("Return.RefundExceedsAmountPaid", tooMuch.Error?.Code);
        }

        using (var next = await AdminScopeAsync())
        {
            var three = await ReturnAsync(next, CreateDbContext(next), sale.Value.SaleInvoiceId, 3m, (Cash, 10m));
            Assert.True(three.IsSuccess, three.Error?.Message);
        }

        Assert.Equal(0m, await DebtAsync());
        var debts = await JsonAsync(await admin.GetAsync("/api/v1/sales/customer-debts"));
        Assert.Equal(0m, D(debts, "grandTotalDebt"));
    }

    [Fact]
    public async Task بيع_للموظف_بدفعها_أو_من_راتبه_والنسبة_من_الإعدادات()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 5m, stock: 0m);
        await BuyAsync(scope, Fixture.TestBranchId, productId, unitId, 100m, 2m);
        var admin = await CreateAuthenticatedClientAsync();
        var employee = await JsonAsync(await admin.PostAsJsonAsync("/api/v1/employees", new
        {
            branchId = Fixture.TestBranchId, fullName = "موظف شرطة", phone = (string?)null, monthlySalary = 300m, notes = (string?)null
        }));
        var employeeId = (employee.TryGetProperty("employeeId", out var e) ? e : employee.GetProperty("id")).GetGuid();

        async Task<JsonElement> TakeAsync(bool deduct, decimal quantity) => await JsonAsync(await admin.PostAsJsonAsync("/api/v1/sales/at-cost", new
        {
            branchId = Fixture.TestBranchId, clientRequestId = Guid.NewGuid(), deductFromShare = deduct,
            paymentMethodId = deduct ? (Guid?)null : Cash, employeeId, items = new[] { new { productId, productUnitId = unitId, quantity } }
        }));
        async Task<JsonElement> EmployeeAsync() => (await JsonAsync(await admin.GetAsync($"/api/v1/employees?branchId={Fixture.TestBranchId}")))
            .EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == employeeId);

        // دفعها: بالتكلفة بالضبط (الافتراضي)، وما بينزل عليه إشي.
        var paid = await TakeAsync(deduct: false, 3m);
        Assert.Equal((6m, 6m), (D(paid, "totalAmount"), D(paid, "totalPaidAmount")));
        Assert.Equal(0m, D(await EmployeeAsync(), "outstandingAdvance"));

        // من راتبه بنسبة 10%: 5 × 2.200 = 11.
        var settings = await admin.PutAsJsonAsync("/api/v1/system/admin-settings", new { key = "Employees.SaleMarkupPercent", value = "10" });
        Assert.True(settings.IsSuccessStatusCode, await settings.Content.ReadAsStringAsync());
        var onSalary = await TakeAsync(deduct: true, 5m);
        Assert.Equal((11m, 0m), (D(onSalary, "totalAmount"), D(onSalary, "totalPaidAmount")));
        Assert.Equal((11m, 11m), (D(await EmployeeAsync(), "outstandingAdvance"), D(await EmployeeAsync(), "goodsOnAccount")));

        // ما بينقبض عليها دفعة كأنها دين زبون، ومش محسوبة على شريك.
        var invoiceId = onSalary.GetProperty("saleInvoiceId").GetGuid();
        var payment = await admin.PostAsJsonAsync($"/api/v1/sales/{invoiceId}/payments",
            new { paymentMethodId = Cash, amount = 1m, externalReference = (string?)null, clientRequestId = Guid.NewGuid() });
        Assert.False(payment.IsSuccessStatusCode);
        Assert.Contains("Payment.DeductedFromSalary", await payment.Content.ReadAsStringAsync());

        // رجّع حبتين: بينزل اللي عليه لـ6.600 بلا كاش. وبعدها خصم أكتر من اللي عليه مرفوض، والمزبوط بيصفّر.
        using (var next = await AdminScopeAsync())
        {
            var back = await ReturnAsync(next, CreateDbContext(next), invoiceId, 2m);
            Assert.True(back.IsSuccess, back.Error?.Message);
        }

        Assert.Equal(6.6m, D(await EmployeeAsync(), "outstandingAdvance"));
        async Task<HttpResponseMessage> SalaryAsync(decimal deducted) => await admin.PostAsJsonAsync($"/api/v1/employees/{employeeId}/payments", new
        {
            type = "Salary", amount = 300m, advanceDeducted = deducted, periodYear = 2026, periodMonth = 11, paidFromDrawer = false,
            occurredAtUtc = (DateTime?)null, notes = (string?)null, clientRequestId = Guid.NewGuid()
        });
        Assert.False((await SalaryAsync(6.601m)).IsSuccessStatusCode);
        var salary = await JsonAsync(await SalaryAsync(6.6m));
        Assert.Equal((293.4m, 0m), (D(salary, "netPaid"), D(salary, "outstandingAdvance")));
    }

    // ===== مسودة الشراء =====

    private async Task<PurchaseInvoiceDraft> DraftAsync(AppDbContext db, decimal? unitCost, decimal? paidNow)
    {
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, $"مسودة {Guid.NewGuid():N}");
        var supplier = await TestDataBuilder.CreateSupplierAsync(db);
        var items = new[] { new PurchaseInvoiceDraftItemDto("مستخرَج", 4m, "حبة", unitCost, null, product.Id, product.Name, unit.Id, false, null, null) };
        var draft = new PurchaseInvoiceDraft(
            Fixture.TestBranchId, "test/police.webp", "Test", "مورد", null, null, null, "JOD", null, "High",
            PurchaseInvoiceDraftItemsSerializer.SerializeWarnings(Array.Empty<string>()), PurchaseInvoiceDraftItemsSerializer.Serialize(items),
            paidNow, paidNow is null ? null : Cash);
        draft.UpdateForReview(supplier.Id, "REF-POLICE", draft.ItemsJson);
        db.PurchaseInvoiceDrafts.Add(draft);
        await db.SaveChangesAsync();
        return draft;
    }

    [Fact]
    public async Task مسودة_بسطر_بلا_سعر_بتنرفض_بدل_ما_تتسجل_بصفر()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var draft = await DraftAsync(db, unitCost: null, paidNow: null);

        var result = await Get<CompletePurchaseInvoiceDraftHandler>(scope).HandleAsync(new CompletePurchaseInvoiceDraftCommand(draft.Id), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("PurchaseInvoiceDraft.UnitCostRequired", result.Error!.Code);
        Assert.Equal(0, await db.PurchaseInvoices.CountAsync());
    }

    [Fact]
    public async Task مسودة_مدفوع_فيها_أكتر_من_قيمتها_بتتسدّد_كاملة_وبيوصل_تنبيه_بالزيادة()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var draft = await DraftAsync(db, unitCost: 3m, paidNow: 20m);

        var result = await Get<CompletePurchaseInvoiceDraftHandler>(scope).HandleAsync(new CompletePurchaseInvoiceDraftCommand(draft.Id), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(12m, (await db.PurchaseInvoices.AsNoTracking().SingleAsync(i => i.Id == result.Value.PurchaseInvoiceId)).TotalPaidAmount);
        Assert.True(await db.Notifications.AsNoTracking().AnyAsync(n => n.Message.Contains("8.000")));
    }

    // ===== الطلبات =====

    private async Task<(Guid OrderId, JsonElement Placed, HttpClient Customer, Guid CustomerId)> OrderAsync(
        string phone, Guid productId, Guid unitId, decimal quantity, string? coupon = null, Guid? requestId = null)
    {
        var (customer, customerId) = await OrderingTestDataHelper.CustomerClientAsync(Fixture, phone);
        var placed = await JsonAsync(await customer.PostAsJsonAsync("/api/v1/orders", new
        {
            branchId = Fixture.TestBranchId, items = new[] { new { productId, productUnitId = unitId, quantity } }, couponCode = coupon, clientRequestId = requestId
        }));
        return (placed.GetProperty("orderId").GetGuid(), placed, customer, customerId);
    }

    [Fact]
    public async Task مبلغ_الطلب_بكل_الشاشات_بعد_عرض_الكمية_ونفسه_مبلغ_الفاتورة()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 0.5m);
        var promotion = new Promotion(productId, "3 بدينار", 3, 1m, null, DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddDays(1));
        promotion.AddBranch(Fixture.TestBranchId);
        db.Promotions.Add(promotion);
        await db.SaveChangesAsync();
        var admin = await CreateAuthenticatedClientAsync();

        var (orderId, placed, customer, _) = await OrderAsync("0793000001", productId, unitId, 3m);
        Assert.Equal(1m, D(placed, "estimatedTotal"));
        Assert.Equal(1m, D((await JsonAsync(await customer.GetAsync($"/api/v1/orders/{orderId}/customer-view"))), "estimatedTotal"));

        await JsonAsync(await admin.PostAsync($"/api/v1/orders/{orderId}/accept", null));
        var (driverId, username) = await UsersTestDataHelper.CreateUserWithRoleReturningUsernameAsync(
            Fixture.Factory.Services, Fixture.TestBranchId, UsersTestDataHelper.DriverRoleId, "driver.police");
        await JsonAsync(await admin.PostAsJsonAsync($"/api/v1/orders/{orderId}/assign-driver", new { driverId }));
        var driver = await LoginHelper.LoginAsAsync(Fixture, username, UsersTestDataHelper.DefaultPassword, "Cashier");
        var due = D((await JsonAsync(await driver.GetAsync("/api/v1/driver/my-deliveries")))[0], "estimatedTotal");
        Assert.Equal(1m, due);

        await JsonAsync(await driver.PostAsJsonAsync($"/api/v1/driver/deliveries/{orderId}/complete",
            new { paymentMethodId = Cash, amountCollected = due, clientRequestId = Guid.NewGuid() }));
        // الرد ضاع والسائق أعاد: نفس الطلعة.
        await JsonAsync(await driver.PostAsJsonAsync($"/api/v1/driver/deliveries/{orderId}/complete",
            new { paymentMethodId = Cash, amountCollected = due, clientRequestId = Guid.NewGuid() }));
        // العرض خلص والسائق بالطريق: الفاتورة بالسعر اللي قبض عليه.
        await db.Promotions.Where(p => p.ProductId == productId).ExecuteUpdateAsync(x => x.SetProperty(p => p.EndAtUtc, DateTime.UtcNow.AddMinutes(-1)));
        await JsonAsync(await admin.PostAsJsonAsync($"/api/v1/orders/{orderId}/complete",
            new { payments = new[] { new { paymentMethodId = Cash, amount = due } }, clientRequestId = orderId }));
        Assert.Equal(1m, (await db.SaleInvoices.AsNoTracking().SingleAsync(s => s.ClientRequestId == orderId)).TotalPaidAmount);
    }

    [Fact]
    public async Task بيعة_تانية_برقم_الطلب_ما_بتسكّره_وبعد_إلغائها_بينرفض()
    {
        using var scope = await AdminScopeAsync();
        var (productId, unitId) = await ProductAsync(CreateDbContext(scope), 1m);
        var admin = await CreateAuthenticatedClientAsync();
        var (orderId, _, _, _) = await OrderAsync("0793000006", productId, unitId, 50m);
        await JsonAsync(await admin.PostAsync($"/api/v1/orders/{orderId}/accept", null));
        var fake = await Get<CompleteSaleHandler>(scope).HandleAsync(new CompleteSaleCommand(
            Fixture.TestBranchId, orderId, null, 0m, new[] { Item(productId, unitId, 0.1m) }, new[] { Pay(Cash, 0.1m) }), CancellationToken.None);
        Assert.True(fake.IsSuccess, fake.Error?.Message);

        var complete = await admin.PostAsJsonAsync($"/api/v1/orders/{orderId}/complete",
            new { payments = new[] { new { paymentMethodId = Cash, amount = 50m } }, clientRequestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, complete.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/v1/orders/{orderId}/reject", new { reason = "تجربة" })).StatusCode);

        await JsonAsync(await admin.PostAsJsonAsync($"/api/v1/sales/{fake.Value.SaleInvoiceId}/void", new { reason = (int)VoidReason.CustomerCancelled, notes = (string?)null }));
        await JsonAsync(await admin.PostAsJsonAsync($"/api/v1/orders/{orderId}/reject", new { reason = "تجربة" }));
    }

    [Fact]
    public async Task كوبون_غطّى_الطلب_كله_السائق_بيسلّم_بصفر()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 1m);
        var admin = await CreateAuthenticatedClientAsync();
        await JsonAsync(await admin.PostAsJsonAsync("/api/v1/coupons", new
        {
            code = "FREE-1", title = "مجاني", discountType = (int)CouponDiscountType.FixedAmount, value = 5m, maxDiscountAmount = (decimal?)null, minOrderAmount = 0m,
            startAtUtc = DateTime.UtcNow.AddHours(-1), endAtUtc = DateTime.UtcNow.AddDays(1), customerId = (Guid?)null, maxUsesPerCustomer = 1, maxTotalUses = (int?)null
        }));
        var (orderId, _, _, _) = await OrderAsync("0793000002", productId, unitId, 1m, coupon: "FREE-1");
        await JsonAsync(await admin.PostAsync($"/api/v1/orders/{orderId}/accept", null));
        var (driverId, username) = await UsersTestDataHelper.CreateUserWithRoleReturningUsernameAsync(
            Fixture.Factory.Services, Fixture.TestBranchId, UsersTestDataHelper.DriverRoleId, "driver.free");
        await JsonAsync(await admin.PostAsJsonAsync($"/api/v1/orders/{orderId}/assign-driver", new { driverId }));
        var driver = await LoginHelper.LoginAsAsync(Fixture, username, UsersTestDataHelper.DefaultPassword, "Cashier");

        await JsonAsync(await driver.PostAsJsonAsync($"/api/v1/driver/deliveries/{orderId}/complete",
            new { paymentMethodId = Cash, amountCollected = 0m, clientRequestId = Guid.NewGuid() }));
        await JsonAsync(await admin.PostAsJsonAsync($"/api/v1/orders/{orderId}/complete", new { payments = Array.Empty<object>(), clientRequestId = orderId }));
        var free = await db.SaleInvoices.AsNoTracking().SingleAsync(s => s.ClientRequestId == orderId);
        Assert.Equal(0m, free.TotalAmount);

        // إرجاع بضاعته: بلا أي مبلغ، والمخزون بيرجع.
        using var returning = await AdminScopeAsync();
        var back = await ReturnAsync(returning, CreateDbContext(returning), free.Id, 1m);
        Assert.True(back.IsSuccess, back.Error?.Message);
        Assert.Equal(100m, await db.Stocks.AsNoTracking().Where(s => s.ProductId == productId).SumAsync(s => s.QuantityOnHand));
    }

    [Fact]
    public async Task نفس_الطلب_بنفس_الرقم_مرتين_طلب_واحد_ورقم_زبون_تاني_ما_بيكشف_طلبه()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 1.5m);
        var requestId = Guid.NewGuid();

        var first = await OrderAsync("0793000003", productId, unitId, 2m, requestId: requestId);
        var again = await OrderAsync("0793000003", productId, unitId, 2m, requestId: requestId);
        Assert.Equal(requestId, first.OrderId);
        Assert.Equal(requestId, again.OrderId);
        Assert.Equal(3m, D(again.Placed, "estimatedTotal"));

        var (stranger, _) = await OrderingTestDataHelper.CustomerClientAsync(Fixture, "0793000004");
        var response = await stranger.PostAsJsonAsync("/api/v1/orders", new
        {
            branchId = Fixture.TestBranchId, items = new[] { new { productId, productUnitId = unitId, quantity = 1m } }, clientRequestId = requestId
        });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1, await db.Orders.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task تسليم_ورفض_نفس_الطلب_بنفس_اللحظة_يا_بيعة_كاملة_يا_رفض_بلا_فاتورة()
    {
        Guid productId, unitId;
        using (var setup = await AdminScopeAsync())
        {
            (productId, unitId) = await ProductAsync(CreateDbContext(setup), 1m, 1000m);
        }

        var admin = await CreateAuthenticatedClientAsync();
        for (var round = 0; round < 8; round++)
        {
            var (orderId, _, _, _) = await OrderAsync("0793000005", productId, unitId, 1m);
            await JsonAsync(await admin.PostAsync($"/api/v1/orders/{orderId}/accept", null));

            await Task.WhenAll(
                Task.Run(async () =>
                {
                    using var scope = await AdminScopeAsync();
                    await Get<CompleteOrderHandler>(scope).HandleAsync(
                        new CompleteOrderCommand(orderId, new[] { new CompleteOrderPaymentDto(Cash, 1m, null) }, Guid.NewGuid()), CancellationToken.None);
                }),
                Task.Run(async () =>
                {
                    using var scope = await AdminScopeAsync();
                    try
                    {
                        await Get<RejectOrderHandler>(scope).HandleAsync(new RejectOrderCommand(orderId, "تجربة"), CancellationToken.None);
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        // 409 من الـmiddleware: التسليم سبق.
                    }
                }));

            using var check = await AdminScopeAsync();
            var db = CreateDbContext(check);
            var order = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId);
            var sold = await db.SaleInvoices.AsNoTracking().AnyAsync(s => s.ClientRequestId == orderId);
            Assert.True(order.Status == (sold ? OrderStatus.Completed : OrderStatus.Rejected), $"الطلب {order.Status} وفاتورته موجودة: {sold}");
        }
    }

    // ===== التقارير =====

    [Fact]
    public async Task التقارير_بتوزّع_خصم_الفاتورة_وبتطرح_المرتجع_وما_بتعد_الملغاة()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (a, au) = await ProductAsync(db, 6m);
        var (b, bu) = await ProductAsync(db, 4m);
        var sale = await TrySellAsync(scope, new[] { Item(a, au, 1m, 0.5m), Item(b, bu, 1m) }, new[] { Pay(Cash, 8.55m) }, invoiceDiscount: 0.95m);
        Assert.True(sale.IsSuccess, sale.Error?.Message);
        var single = await TrySellAsync(scope, new[] { Item(b, bu, 2m) }, new[] { Pay(Cash, 8m) });
        Assert.True((await ReturnAsync(scope, db, single.Value.SaleInvoiceId, 1m, (Cash, 4m))).IsSuccess);

        var http = await CreateAuthenticatedClientAsync();
        var range = $"branchId={Fixture.TestBranchId}&fromUtc={DateTime.UtcNow.AddDays(-1):O}&toUtc={DateTime.UtcNow.AddDays(1):O}";
        var summary = (await JsonAsync(await http.GetAsync($"/api/v1/reports/sales/summary?{range}"))).GetProperty("period");
        Assert.Equal(1.45m, D(summary, "totalDiscounts"));

        var margins = (await JsonAsync(await http.GetAsync($"/api/v1/reports/product-margin?{range}"))).GetProperty("items").GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("productId").GetGuid(), i => D(i, "netRevenue"));
        Assert.Equal(4.95m, margins[a]);       // 5.5 − 10%
        Assert.Equal(7.6m, margins[b]);        // (4 − 10%) + 8 − 4 مرتجع

        var cashiers = (await JsonAsync(await http.GetAsync($"/api/v1/reports/cashiers/best?{range}"))).GetProperty("items").EnumerateArray();
        Assert.Equal(12.55m, cashiers.Sum(c => D(c, "totalSales")));

        Assert.Equal(2, (await JsonAsync(await http.GetAsync($"/api/v1/reports/discounts/manual?{range}"))).GetProperty("totalCount").GetInt32());
        await JsonAsync(await http.PostAsJsonAsync($"/api/v1/sales/{sale.Value.SaleInvoiceId}/void", new { reason = (int)VoidReason.CustomerCancelled, notes = (string?)null }));
        Assert.Equal(0, (await JsonAsync(await http.GetAsync($"/api/v1/reports/discounts/manual?{range}"))).GetProperty("totalCount").GetInt32());
    }

    // ===== عطل عابر بنص المعاملة =====

    private sealed class FailOnce : DbTransactionInterceptor
    {
        public int Failures { get; private set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            Failures++ == 0 ? throw new TimeoutException("عطل تجريبي") : ValueTask.FromResult(result);
    }

    private static AppDbContext FaultyContext(IServiceScope scope, FailOnce fault) => new(
        new DbContextOptionsBuilder<AppDbContext>(Get<DbContextOptions<AppDbContext>>(scope)).AddInterceptors(fault).Options,
        Get<ICurrentUserContext>(scope));

    [Fact]
    public async Task عطل_وقت_الحفظ_النهائي_الإعادة_بتسجّل_كل_شي_مرة_وحدة()
    {
        using var scope = await AdminScopeAsync();
        var setup = CreateDbContext(scope);
        var (existing, _) = await TestDataBuilder.CreateActiveProductAsync(setup, "صنف موجود");
        var supplier = await TestDataBuilder.CreateSupplierAsync(setup, "قبل");
        var fault = new FailOnce();
        await using var db = FaultyContext(scope, fault);
        var tracked = await db.Suppliers.SingleAsync(s => s.Id == supplier.Id);
        var before = new ProductBatchHolder(existing.Id);

        var result = await new TransactionalExecutor(db).ExecuteAsync<bool>(async ct =>
        {
            db.ProductBatches.Add(before.New(Fixture.TestBranchId));
            tracked.UpdateDetails("بعد", null, null, null);
            await db.SaveChangesAsync(ct);
            return Result.Success(true);
        }, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, fault.Failures);
        using var check = await AdminScopeAsync();
        var fresh = CreateDbContext(check);
        Assert.Equal(1, await fresh.ProductBatches.CountAsync(b => b.ProductId == existing.Id));
        Assert.Equal("بعد", (await fresh.Suppliers.SingleAsync(s => s.Id == supplier.Id)).Name);
    }

    [Fact]
    public async Task عطل_وقت_الحفظ_واللي_مضاف_قبل_المعاملة_بينحفظ_بالإعادة()
    {
        using var scope = await AdminScopeAsync();
        var (existing, _) = await TestDataBuilder.CreateActiveProductAsync(CreateDbContext(scope), "صنف تاني");
        var fault = new FailOnce();
        await using var db = FaultyContext(scope, fault);
        db.ProductBatches.Add(new ProductBatchHolder(existing.Id).New(Fixture.TestBranchId));

        var result = await new TransactionalExecutor(db).ExecuteAsync<bool>(async ct =>
        {
            // قبل الإصلاح: EF كان يفكّر إن الدفعة انحفظت بالمحاولة الأولى، فالإعادة بتنجح وما بتحفظ إشي.
            await db.SaveChangesAsync(ct);
            return Result.Success(true);
        }, CancellationToken.None);

        Assert.True(result.IsSuccess);
        using var check = await AdminScopeAsync();
        Assert.Equal(1, await CreateDbContext(check).ProductBatches.CountAsync(b => b.ProductId == existing.Id));
    }

    private sealed record ProductBatchHolder(Guid ProductId)
    {
        public SupermarketSystem.Domain.Inventory.ProductBatch New(Guid branchId) => new(ProductId, branchId, $"B-{Guid.NewGuid():N}"[..12], null, 1m);
    }
}
