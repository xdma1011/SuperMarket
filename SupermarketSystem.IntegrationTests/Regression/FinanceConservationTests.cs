using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Application.CashManagement.CompleteCashClosing;
using SupermarketSystem.Application.Common.Pagination;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Common.Time;
using SupermarketSystem.Application.Finance.GetMonthlyProfitStatement;
using SupermarketSystem.Application.Inventory.RecordWasteIssue;
using SupermarketSystem.Application.Purchasing.CompletePurchaseInvoice;
using SupermarketSystem.Application.Reporting.GetCurrentCapitalValue;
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

    private sealed record Store(Guid ProductId, Guid UnitId, Guid SupplierId, Guid? BatchId);

    /// <summary>صنف دفعات: 10 حبات × 1.000، وسعر البيع 5.</summary>
    private async Task<Store> BatchStoreAsync(AppDbContext db)
    {
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, $"صنف {Guid.NewGuid():N}", isBatchTracked: true);
        await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, 5m);
        var supplier = await TestDataBuilder.CreateSupplierAsync(db);
        await BuyAsync(new CompletePurchaseInvoiceItemDto(product.Id, unit.Id, 10m, 1m, null, "L1", new DateOnly(2099, 1, 1)), supplier.Id);
        return new Store(product.Id, unit.Id, supplier.Id, await db.ProductBatches.Where(b => b.ProductId == product.Id).Select(b => b.Id).SingleAsync());
    }

    /// <summary>صنف عادي بلا أي شراء، وسعر البيع 3.</summary>
    private async Task<Store> PlainStoreAsync(AppDbContext db)
    {
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, $"صنف {Guid.NewGuid():N}");
        await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, 3m);
        return new Store(product.Id, unit.Id, (await TestDataBuilder.CreateSupplierAsync(db)).Id, null);
    }

    private async Task BuyAsync(CompletePurchaseInvoiceItemDto item, Guid supplierId)
    {
        using var own = await AdminScopeAsync();
        var result = await Get<CompletePurchaseInvoiceHandler>(own).HandleAsync(
            new CompletePurchaseInvoiceCommand(Fixture.TestBranchId, supplierId, null, new[] { item }), CancellationToken.None);
        Assert.True(result.IsSuccess, result.Error?.Message);
    }

    private Task RestockAsync(Store store, decimal quantity, decimal unitCost) =>
        BuyAsync(new CompletePurchaseInvoiceItemDto(store.ProductId, store.UnitId, quantity, unitCost, store.BatchId, null, null), store.SupplierId);

    private async Task<Result<CompleteSaleResponse>> SellAsync(Store store, decimal quantity, decimal paid)
    {
        using var own = await AdminScopeAsync();
        return await Get<CompleteSaleHandler>(own).HandleAsync(new CompleteSaleCommand(
            Fixture.TestBranchId, Guid.NewGuid(), null, 0m,
            new[] { new CompleteSaleItemDto(store.ProductId, store.UnitId, quantity, 0m, store.BatchId) },
            paid > 0 ? new[] { new CompleteSalePaymentDto(TestDataBuilder.CashPaymentMethodId, paid, null, Guid.NewGuid()) } : Array.Empty<CompleteSalePaymentDto>()),
            CancellationToken.None);
    }

    private async Task ReturnAsync(Guid saleInvoiceId, decimal quantity, decimal refund)
    {
        using var own = await AdminScopeAsync();
        var itemId = await CreateDbContext(own).SaleInvoiceItems.Where(i => i.SaleInvoiceId == saleInvoiceId).Select(i => i.Id).SingleAsync();
        var returned = await Get<ProcessReturnHandler>(own).HandleAsync(new ProcessReturnCommand(
            saleInvoiceId, Guid.NewGuid(), ReturnReason.CustomerChangedMind, null,
            new[] { new ProcessReturnItemDto(itemId, quantity) },
            new[] { new ProcessReturnPaymentDto(TestDataBuilder.CashPaymentMethodId, refund, null, Guid.NewGuid()) }), CancellationToken.None);
        Assert.True(returned.IsSuccess, returned.Error?.Message);
    }

    /// <summary>الرصيد وقيمته بتقرير رأس مال المخزون (بيستثني السالب).</summary>
    private async Task<(decimal OnHand, decimal Value)> ShelfAsync(Store store)
    {
        using var own = await AdminScopeAsync();
        var onHand = await CreateDbContext(own).Stocks.AsNoTracking().Where(s => s.ProductId == store.ProductId).SumAsync(s => s.QuantityOnHand);
        var report = await Get<GetCurrentCapitalValueHandler>(own).HandleAsync(
            new GetCurrentCapitalValueQuery(new PagedRequest(), Fixture.TestBranchId), CancellationToken.None);
        return (onHand, Math.Round(report.TotalCapitalValue, 3));
    }

    private async Task WasteAsync(Store store, decimal quantity)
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

    private async Task<(decimal OnHand, decimal UnitCost)> BatchAsync(Store store)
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

    [Fact]
    public async Task بيع_بالسالب_ثم_شراء_بسعر_تاني_الربح_بيطلع_بالتكلفة_الفعلية()
    {
        using var scope = await AdminScopeAsync();
        var store = await PlainStoreAsync(CreateDbContext(scope));
        await RestockAsync(store, 10m, 1m);
        var sale = await SellAsync(store, 30m, 90m);
        Assert.Equal(60m, (await StatementAsync()).NetProfit); // لسا ما وصلت الـ20 الباقية

        await RestockAsync(store, 5m, 2m);  // السالب 20 صار بـ2 ← +20
        await RestockAsync(store, 25m, 3m); // الباقي 15 بـ3 ← +15، ومعنا 10 عالرف

        // تكلفة الـ30: ‏10×1 + 5×2 + 15×3 = 65 ← الربح 25.
        var statement = await StatementAsync();
        Assert.Equal((30m, 35m, 25m), (statement.CostOfGoodsSold, statement.NegativeStockCostCorrection, statement.NetProfit));
        Assert.Equal((10m, 30m), await ShelfAsync(store));

        // البيعة نفسها ما تغيّرت، وإرجاعها كاملة بيرجّع كل اللي اندفع للموردين (10+10+75) عالرف وبلا ربح.
        await ReturnAsync(sale.Value.SaleInvoiceId, 30m, 90m);
        statement = await StatementAsync();
        var shelf = await ShelfAsync(store);
        Assert.Equal((40m, 95m), (shelf.OnHand, Math.Round(shelf.Value - statement.NetProfit, 2)));
    }

    [Fact]
    public async Task بيع_قبل_أول_فاتورة_شراء_بيتصحّح_من_التقدير_للتكلفة_الفعلية()
    {
        using var scope = await AdminScopeAsync();
        var store = await PlainStoreAsync(CreateDbContext(scope));
        var sale = await SellAsync(store, 10m, 30m); // تقدير 85%: ‏2.550
        await RestockAsync(store, 12m, 1m);

        var statement = await StatementAsync();
        Assert.Equal((-15.5m, 20m), (statement.NegativeStockCostCorrection, statement.NetProfit));

        await ReturnAsync(sale.Value.SaleInvoiceId, 10m, 30m);
        statement = await StatementAsync();
        var shelf = await ShelfAsync(store);
        Assert.Equal((12m, 12m), (shelf.OnHand, Math.Round(shelf.Value - statement.NetProfit, 2)));
    }

    [Fact]
    public async Task مرتجع_والمخزون_سالب_ما_بيعيد_تسعير_باقي_السالب_بتكلفة_قديمة()
    {
        using var scope = await AdminScopeAsync();
        var store = await PlainStoreAsync(CreateDbContext(scope));
        await RestockAsync(store, 10m, 1m);
        var old = await SellAsync(store, 10m, 30m); // بـ1
        await RestockAsync(store, 5m, 2m);
        await SellAsync(store, 25m, 75m);           // بـ2، والرصيد -20

        await ReturnAsync(old.Value.SaleInvoiceId, 1m, 3m);
        Assert.Equal(-1m, (await StatementAsync()).NegativeStockCostCorrection); // حبة وحدة: ‏1 − 2، مش 20 حبة

        await RestockAsync(store, 19m, 2m);
        var statement = await StatementAsync();
        Assert.Equal((0m, 0m), await ShelfAsync(store));
        // قبض 30+75−3، ودفع 10+10+38.
        Assert.Equal(102m - 58m, statement.NetProfit);
    }

    [Fact]
    public async Task بيع_دفعة_بالسالب_بيتصحّح_كمان()
    {
        using var scope = await AdminScopeAsync();
        var store = await BatchStoreAsync(CreateDbContext(scope));
        await SellAsync(store, 15m, 75m);
        await RestockAsync(store, 5m, 3m);

        var statement = await StatementAsync();
        Assert.Equal((15m, 10m, 50m), (statement.CostOfGoodsSold, statement.NegativeStockCostCorrection, statement.NetProfit));
    }

    [Fact]
    public async Task المستبدَل_من_الشركة_ما_بينقص_المخزون_وما_بيغيّر_الربح_ونفس_الطلب_مرتين_مرة_وحدة()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var store = await PlainStoreAsync(db);
        await RestockAsync(store, 100m, 1m);
        var requestId = Guid.NewGuid();

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            using var own = await AdminScopeAsync();
            return await Get<RecordWasteIssueHandler>(own).HandleAsync(new RecordWasteIssueCommand(
                store.ProductId, store.UnitId, Fixture.TestBranchId, 10m, WasteReason.Expired, null, IsReplacedBySupplier: true, ClientRequestId: requestId),
                CancellationToken.None);
        }));

        Assert.All(results, r => Assert.True(r.IsSuccess, r.Error?.Message));
        Assert.Equal((100m, 100m), await ShelfAsync(store));
        Assert.Equal((0m, 0m), ((await StatementAsync()).WasteLossValue, (await StatementAsync()).NetProfit));
        Assert.Equal(1, await db.StockMovements.CountAsync(m => m.ProductId == store.ProductId && m.MovementType == MovementType.WasteOut && m.IsReplacedBySupplier));
        Assert.Equal(1, await db.StockMovements.CountAsync(m => m.ProductId == store.ProductId && m.MovementType == MovementType.AdjustmentIn));

        await SellAsync(store, 100m, 300m);
        Assert.Equal(200m, (await StatementAsync()).NetProfit); // دفعنا 100 وقبضنا 300
    }
}
