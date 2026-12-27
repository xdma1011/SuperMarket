using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Application.CashManagement.CompleteCashClosing;
using SupermarketSystem.Application.CashManagement.RecordDrawerOpen;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Partners;
using SupermarketSystem.Application.Purchasing.PurchaseInvoiceDrafts;
using SupermarketSystem.Application.Sales.CompleteSale;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.IntegrationTests.Common;
using Xunit;

namespace SupermarketSystem.IntegrationTests.CashManagement;

/// <summary>حيل الكاشير اللي ما بتبين بفرق الصندوق (27/12/2026) لازم توصل لصاحب المحل مع التقفيل أو فورًا.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class ShiftWatchTests : IntegrationTestBase
{
    public ShiftWatchTests(DatabaseFixture fixture) : base(fixture) { }

    private async Task<(CompleteSaleHandler Sales, Guid ProductId, Guid UnitId)> ArrangeAsync(IServiceScope scope)
    {
        await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
        var db = CreateDbContext(scope);
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, "منتج رقابة");
        await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, 10m);
        await TestDataBuilder.SetStockAsync(db, product.Id, Fixture.TestBranchId, 100m);
        return (scope.ServiceProvider.GetRequiredService<CompleteSaleHandler>(), product.Id, unit.Id);
    }

    private CompleteSaleCommand Sale(Guid product, Guid unit, Guid method, decimal paid, decimal discount = 0m, Guid? customer = null) => new(
        Fixture.TestBranchId, Guid.NewGuid(), customer, discount,
        new[] { new CompleteSaleItemDto(product, unit, 1m, 0m, null) },
        paid == 0 ? Array.Empty<CompleteSalePaymentDto>() : new[] { new CompleteSalePaymentDto(method, paid, null, Guid.NewGuid()) },
        AllowCreditSale: customer is not null);

    private async Task CloseAsync(IServiceScope scope, decimal counted)
    {
        var result = await scope.ServiceProvider.GetRequiredService<CompleteCashClosingHandler>().HandleAsync(
            new CompleteCashClosingCommand(Fixture.TestBranchId, DateOnly.FromDateTime(DateTime.UtcNow), counted, Array.Empty<CompleteCashClosingCountDto>()),
            CancellationToken.None);
        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(0m, result.Value.Variance);
    }

    private Task<List<Notification>> WatchAsync(IServiceScope scope) =>
        CreateDbContext(scope).Notifications.AsNoTracking()
            .Where(n => n.Channel == NotificationChannel.InApp && n.Title.StartsWith("رقابة وردية"))
            .OrderBy(n => n.CreatedAtUtc).ToListAsync();

    [Fact]
    public async Task صندوق_مطابق_وفيه_دين_وفيزا_وخصم_وفتح_درج_بيوصل_ملخّص_رقابة_وحركات_الوردية_الجاية_ما_بتتكرر()
    {
        using var scope = CreateScope();
        var (sales, product, unit) = await ArrangeAsync(scope);
        var customer = await TestDataBuilder.CreateCustomerAsync(CreateDbContext(scope), "أبو علي");
        foreach (var sale in new[]
                 {
                     Sale(product, unit, TestDataBuilder.CashPaymentMethodId, 10m),
                     Sale(product, unit, TestDataBuilder.VisaPaymentMethodId, 10m),
                     Sale(product, unit, TestDataBuilder.CashPaymentMethodId, 9.5m, discount: 0.5m),
                     Sale(product, unit, TestDataBuilder.CashPaymentMethodId, 0m, customer: customer.Id),
                 })
        {
            var result = await sales.HandleAsync(sale, CancellationToken.None);
            Assert.True(result.IsSuccess, result.Error?.Message);
        }

        await scope.ServiceProvider.GetRequiredService<RecordDrawerOpenHandler>().HandleAsync(new RecordDrawerOpenCommand(Fixture.TestBranchId, null), CancellationToken.None);
        await CloseAsync(scope, 19.5m);

        var watch = Assert.Single(await WatchAsync(scope));
        Assert.Equal(NotificationSeverity.Warning, watch.Severity);
        Assert.Contains("الكاش اللي لازم يوصلك: 19.500", watch.Message);
        Assert.Contains("أبو علي: 10.000", watch.Message);
        Assert.Contains("1 خصم بـ0.500", watch.Message);
        Assert.Contains("1 عملية بـ10.000", watch.Message);
        Assert.Contains("1 مرة، منها 1 بلا سبب", watch.Message);

        // وردية نظيفة بعدها: ولا ملخّص، وحركات الأولى ما بتنعاد.
        Assert.True((await sales.HandleAsync(Sale(product, unit, TestDataBuilder.CashPaymentMethodId, 10m), CancellationToken.None)).IsSuccess);
        await CloseAsync(scope, 10m);
        Assert.Single(await WatchAsync(scope));
    }

    [Fact]
    public async Task فيزا_بس_ملخّص_معلومة_مش_تنبيه_مهم()
    {
        using var scope = CreateScope();
        var (sales, product, unit) = await ArrangeAsync(scope);
        Assert.True((await sales.HandleAsync(Sale(product, unit, TestDataBuilder.VisaPaymentMethodId, 10m), CancellationToken.None)).IsSuccess);
        await CloseAsync(scope, 0m);
        Assert.Equal(NotificationSeverity.Info, Assert.Single(await WatchAsync(scope)).Severity);
    }

    [Theory]
    [InlineData(null, 40, NotificationSeverity.Critical)]   // ولا مورد ولا صنف انعرف
    [InlineData("مورد معروف", 40, NotificationSeverity.Critical)] // المدفوع أكبر من الفاتورة (30)
    [InlineData("مورد معروف", 25, NotificationSeverity.Warning)]
    public async Task دفعة_مورد_من_الكاشير_بتوصل_تنبيه_فوري(string? supplierName, int paid, NotificationSeverity expected)
    {
        using var scope = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
        var db = CreateDbContext(scope);
        await TestDataBuilder.CreateSupplierAsync(db, "مورد معروف");
        var handler = new CreatePurchaseInvoiceDraftFromImageHandler(
            db, new FakeImages(), new FakeReader(supplierName ?? "ورقة ما إلها معنى", 30m),
            scope.ServiceProvider.GetRequiredService<ICurrentUserContext>(), scope.ServiceProvider.GetRequiredService<IDateTimeProvider>(),
            scope.ServiceProvider.GetRequiredService<INotificationDispatcher>());

        var command = new CreatePurchaseInvoiceDraftFromImageCommand(Fixture.TestBranchId, new byte[] { 1 }, "image/jpeg", paid, TestDataBuilder.CashPaymentMethodId, Guid.NewGuid());
        Assert.True((await handler.HandleAsync(command, CancellationToken.None)).IsSuccess);
        Assert.True((await handler.HandleAsync(command, CancellationToken.None)).IsSuccess); // إعادة إرسال: بلا تنبيه تاني

        var alert = Assert.Single(await db.Notifications.AsNoTracking()
            .Where(n => n.Channel == NotificationChannel.InApp && n.Title.StartsWith("دفعة لمورد")).ToListAsync());
        Assert.Equal(expected, alert.Severity);
        Assert.Contains($"{paid}.000", alert.Title);

        // وبتنذكر بملخّص الوردية كمان، والمتوقع بالصندوق نازل فيها.
        await scope.ServiceProvider.GetRequiredService<CompleteCashClosingHandler>().HandleAsync(
            new CompleteCashClosingCommand(Fixture.TestBranchId, DateOnly.FromDateTime(DateTime.UtcNow), 0m, Array.Empty<CompleteCashClosingCountDto>()), CancellationToken.None);
        var watch = Assert.Single(await WatchAsync(scope));
        Assert.Contains("دفعات لموردين طلعت من الصندوق", watch.Message);
        Assert.Contains($"{paid}.000", watch.Message);
    }

    [Fact]
    public async Task تخمين_كلمة_سر_الشريك_من_الكاشير_تنبيه_خطير_مرة_وحدة_لما_ينقفل_الحساب()
    {
        using var scope = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
        var (_, username) = await UsersTestDataHelper.CreateUserWithRoleReturningUsernameAsync(
            Fixture.Factory.Services, Fixture.TestBranchId, UsersTestDataHelper.CashierRoleId, "partner.guess");
        var handler = scope.ServiceProvider.GetRequiredService<RecordVerifiedPartnerWithdrawalHandler>();
        for (var i = 0; i < 7; i++)
        {
            var result = await handler.HandleAsync(
                new RecordVerifiedPartnerWithdrawalCommand(Fixture.TestBranchId, username, $"guess{i}", 100m, null, Guid.NewGuid()), CancellationToken.None);
            Assert.True(result.IsFailure);
        }

        var alert = Assert.Single(await CreateDbContext(scope).Notifications.AsNoTracking()
            .Where(n => n.Channel == NotificationChannel.InApp && n.Title.StartsWith("محاولات سحب باسم")).ToListAsync());
        Assert.Equal(NotificationSeverity.Critical, alert.Severity);
        Assert.Contains("100.000", alert.Message);
    }

    private sealed class FakeImages : IImageStorageService
    {
        public Task<Result<string>> SaveAsWebPAsync(byte[] imageBytes, CancellationToken cancellationToken) => Task.FromResult(Result.Success("test/x.webp"));
    }

    private sealed class FakeReader(string supplier, decimal total) : IInvoiceExtractionService
    {
        public Task<Result<InvoiceExtractionOutcome>> ExtractAsync(byte[] imageBytes, string mimeType, CancellationToken cancellationToken) => 
            Task.FromResult(Result.Success(new InvoiceExtractionOutcome("Test", new InvoiceExtractionResult(
                supplier, null, null, "JOD", Array.Empty<InvoiceExtractionItem>(), total, "High", Array.Empty<string>()))));
    }
}
