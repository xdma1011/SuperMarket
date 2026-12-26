using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Application.CashManagement.CompleteCashClosing;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Common.Time;
using SupermarketSystem.Application.Finance.GetMonthlyProfitStatement;
using SupermarketSystem.Application.Inventory.RecordWasteIssue;
using SupermarketSystem.Application.Purchasing.CompletePurchaseInvoice;
using SupermarketSystem.Application.Sales.CompleteSale;
using SupermarketSystem.Application.Sales.ProcessReturn;
using SupermarketSystem.Application.Sales.VoidSale;
using SupermarketSystem.Domain.Inventory;
using SupermarketSystem.Domain.Sales;
using SupermarketSystem.Infrastructure.Persistence;
using SupermarketSystem.IntegrationTests.Common;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Regression;

/// <summary>
/// أغلاط انلقت بدفتر حسابات مستقل فيه معادلة حفظ القيمة (26/12/2026): كل بضاعة دخلت بتكلفتها لازم تطلع تكلفة مبيعات أو خسارة أو تضل عالرف.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class FinanceConservationTests : IntegrationTestBase
{
    public FinanceConservationTests(DatabaseFixture fixture) : base(fixture) { }

    private async Task<IServiceScope> AdminScopeAsync()
    {
        var scope = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
        return scope;
    }

    private static T Get<T>(IServiceScope scope) where T : notnull => scope.ServiceProvider.GetRequiredService<T>();

    private sealed record BatchStore(Guid ProductId, Guid UnitId, Guid SupplierId, Guid BatchId);

    /// <summary>صنف دفعات: 10 حبات × 1.000، وسعر البيع 5.</summary>
    private async Task<BatchStore> BatchStoreAsync(AppDbContext db)
    {
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, $"صنف {Guid.NewGuid():N}", isBatchTracked: true);
        await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, 5m);
        var supplier = await TestDataBuilder.CreateSupplierAsync(db);
        await BuyAsync(new CompletePurchaseInvoiceItemDto(product.Id, unit.Id, 10m, 1m, null, "L1", new DateOnly(2099, 1, 1)), supplier.Id);
        return new BatchStore(product.Id, unit.Id, supplier.Id, await db.ProductBatches.Where(b => b.ProductId == product.Id).Select(b => b.Id).SingleAsync());
    }

    private async Task BuyAsync(CompletePurchaseInvoiceItemDto item, Guid supplierId)
    {
        using var own = await AdminScopeAsync();
        var result = await Get<CompletePurchaseInvoiceHandler>(own).HandleAsync(
            new CompletePurchaseInvoiceCommand(Fixture.TestBranchId, supplierId, null, new[] { item }), CancellationToken.None);
        Assert.True(result.IsSuccess, result.Error?.Message);
    }

    private Task RestockAsync(BatchStore store, decimal quantity, decimal unitCost) =>
        BuyAsync(new CompletePurchaseInvoiceItemDto(store.ProductId, store.UnitId, quantity, unitCost, store.BatchId, null, null), store.SupplierId);

    private async Task<Result<CompleteSaleResponse>> SellAsync(BatchStore store, decimal quantity, decimal paid)
    {
        using var own = await AdminScopeAsync();
        return await Get<CompleteSaleHandler>(own).HandleAsync(new CompleteSaleCommand(
            Fixture.TestBranchId, Guid.NewGuid(), null, 0m,
            new[] { new CompleteSaleItemDto(store.ProductId, store.UnitId, quantity, 0m, store.BatchId) },
            paid > 0 ? new[] { new CompleteSalePaymentDto(TestDataBuilder.CashPaymentMethodId, paid, null, Guid.NewGuid()) } : Array.Empty<CompleteSalePaymentDto>()),
            CancellationToken.None);
    }

    private async Task WasteAsync(BatchStore store, decimal quantity)
    {
        using var own = await AdminScopeAsync();
        var result = await Get<RecordWasteIssueHandler>(own).HandleAsync(
            new RecordWasteIssueCommand(store.ProductId, store.UnitId, Fixture.TestBranchId, quantity, WasteReason.Expired, null, ProductBatchId: store.BatchId),
            CancellationToken.None);
        Assert.True(result.IsSuccess, result.Error?.Message);
    }

    private async Task<GetMonthlyProfitStatementResponse> StatementAsync()
    {
        using var own = await AdminScopeAsync();
        var today = BusinessTime.Default.LocalDate(DateTime.UtcNow);
        var result = await Get<GetMonthlyProfitStatementHandler>(own).HandleAsync(
            new GetMonthlyProfitStatementQuery(Fixture.TestBranchId, today.Year, today.Month), CancellationToken.None);
        return result.Value;
    }

    private async Task<(decimal OnHand, decimal UnitCost)> BatchAsync(BatchStore store)
    {
        using var own = await AdminScopeAsync();
        var db = CreateDbContext(own);
        return (await db.Stocks.AsNoTracking().Where(s => s.ProductBatchId == store.BatchId).Select(s => s.QuantityOnHand).SingleAsync(),
            await db.ProductBatches.AsNoTracking().Where(b => b.Id == store.BatchId).Select(b => b.UnitCost).SingleAsync());
    }

    [Fact]
    public async Task شراء_جديد_على_نفس_الدفعة_ما_بيغيّر_خسارة_تلف_قديم()
    {
        using var scope = await AdminScopeAsync();
        var store = await BatchStoreAsync(CreateDbContext(scope));

        await WasteAsync(store, 5m);
        Assert.Equal(5m, (await StatementAsync()).WasteLossValue);

        // الباقي 5 × 1.000 + 15 × 3.000 = متوسط 2.500.
        await RestockAsync(store, 15m, 3m);
        Assert.Equal(5m, (await StatementAsync()).WasteLossValue);

        await WasteAsync(store, 2m);
        Assert.Equal(10m, (await StatementAsync()).WasteLossValue);
        Assert.Equal((18m, 2.5m), await BatchAsync(store));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task مرتجع_أو_إلغاء_صنف_دفعات_بيرجع_بتكلفته_وقت_البيع(bool isVoid)
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var store = await BatchStoreAsync(db);

        var sale = await SellAsync(store, 5m, 25m); // تكلفتها 5.000
        await RestockAsync(store, 5m, 3m);          // عالرف 10 × 2.000

        if (isVoid)
        {
            var voided = await Get<VoidSaleHandler>(scope).HandleAsync(
                new VoidSaleCommand(sale.Value.SaleInvoiceId, VoidReason.CashierError, null), CancellationToken.None);
            Assert.True(voided.IsSuccess, voided.Error?.Message);
        }
        else
        {
            var itemId = await db.SaleInvoiceItems.Where(i => i.SaleInvoiceId == sale.Value.SaleInvoiceId).Select(i => i.Id).SingleAsync();
            var returned = await Get<ProcessReturnHandler>(scope).HandleAsync(new ProcessReturnCommand(
                sale.Value.SaleInvoiceId, Guid.NewGuid(), ReturnReason.CustomerChangedMind, null,
                new[] { new ProcessReturnItemDto(itemId, 5m) },
                new[] { new ProcessReturnPaymentDto(TestDataBuilder.CashPaymentMethodId, 25m, null, Guid.NewGuid()) }), CancellationToken.None);
            Assert.True(returned.IsSuccess, returned.Error?.Message);
        }

        // دخل 10 + 15 = 25.000، وما انباع شي: لازم كلها عالرف (كانت 30.000 = خمس دنانير من العدم).
        var (onHand, unitCost) = await BatchAsync(store);
        Assert.Equal(0m, (await StatementAsync()).CostOfGoodsSold);
        Assert.Equal(25m, Math.Round(onHand * unitCost, 2));

        // تلف بعد المرتجع بتكلفة الدفعة بعد المزج (التاريخ المُعاد حسابه = المخزَّن).
        await WasteAsync(store, 3m);
        await RestockAsync(store, 12m, 9m);
        Assert.Equal(3m * unitCost, (await StatementAsync()).WasteLossValue);
    }

    [Fact]
    public async Task تقفيلات_بنفس_اللحظة_ما_بتحسب_نفس_المبيعات_مرتين()
    {
        using var scope = await AdminScopeAsync();
        var store = await BatchStoreAsync(CreateDbContext(scope));
        Assert.True((await SellAsync(store, 6m, 30m)).IsSuccess);
        var today = BusinessTime.Default.LocalDate(DateTime.UtcNow);

        var closings = await Task.WhenAll(new[] { today, today.AddDays(-1), today }.Select(async day =>
        {
            using var own = await AdminScopeAsync();
            return await Get<CompleteCashClosingHandler>(own).HandleAsync(new CompleteCashClosingCommand(
                Fixture.TestBranchId, day, 0m, Array.Empty<CompleteCashClosingCountDto>()), CancellationToken.None);
        }));

        Assert.All(closings, c => Assert.True(c.IsSuccess, c.Error?.Message));
        Assert.Equal(new[] { 0m, 0m, 30m }, closings.Select(c => c.Value.ExpectedCash).Order());
        Assert.Equal(30m, closings.Sum(c => c.Value.Details.Single(d => d.PaymentMethodId == TestDataBuilder.CashPaymentMethodId).ExpectedAmount));
    }

    [Fact]
    public async Task كمية_بتنحفظ_صفر_مرفوضة_وأصغر_كمية_مقبولة_بتنلغى_عادي()
    {
        using var scope = await AdminScopeAsync();
        var store = await BatchStoreAsync(CreateDbContext(scope));

        Assert.Equal("Sale.ItemQuantityInvalid", (await SellAsync(store, 0.00004m, 0m)).Error?.Code);

        var smallest = await SellAsync(store, 0.0001m, 0.001m); // 0.0005 بتتقرّب لفلس
        Assert.True(smallest.IsSuccess, smallest.Error?.Message);
        var voided = await Get<VoidSaleHandler>(scope).HandleAsync(
            new VoidSaleCommand(smallest.Value.SaleInvoiceId, VoidReason.CashierError, null), CancellationToken.None);
        Assert.True(voided.IsSuccess, voided.Error?.Message);
    }
}
