using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Application.CashManagement.CompleteCashClosing;
using SupermarketSystem.Application.Catalog.CreatePromotion;
using SupermarketSystem.Application.Catalog.UpdatePromotion;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Inventory.ApproveStocktake;
using SupermarketSystem.Application.Inventory.CompleteStocktake;
using SupermarketSystem.Application.Inventory.CreateStocktake;
using SupermarketSystem.Application.Inventory.CreateStockTransfer;
using SupermarketSystem.Application.Inventory.GetStockTransferDetail;
using SupermarketSystem.Application.Inventory.ReceiveStockTransfer;
using SupermarketSystem.Application.Inventory.RecordComplimentaryIssue;
using SupermarketSystem.Application.Inventory.RecordStocktakeCount;
using SupermarketSystem.Application.Inventory.RecordWasteIssue;
using SupermarketSystem.Application.Purchasing.CompletePurchaseInvoice;
using SupermarketSystem.Application.Purchasing.PurchaseInvoiceDrafts;
using SupermarketSystem.Application.Sales.CompleteSale;
using SupermarketSystem.Application.Sales.ProcessReturn;
using SupermarketSystem.Application.Sales.VoidSale;
using SupermarketSystem.Domain.Catalog;
using SupermarketSystem.Domain.Inventory;
using SupermarketSystem.Domain.Sales;
using SupermarketSystem.Infrastructure.Persistence;
using SupermarketSystem.IntegrationTests.Common;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Regression;

/// <summary>أغلاط مصاري ومخزون انلقت بفحص 23/12/2026 - اختبار لكل إصلاح.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class MoneyAndStockFixesTests : IntegrationTestBase
{
    public MoneyAndStockFixesTests(DatabaseFixture fixture) : base(fixture) { }

    private async Task<IServiceScope> AdminScopeAsync()
    {
        var scope = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
        return scope;
    }

    private static T Get<T>(IServiceScope scope) where T : notnull => scope.ServiceProvider.GetRequiredService<T>();

    private async Task<(Guid ProductId, Guid UnitId)> ProductAsync(AppDbContext db, decimal stock, decimal price = 1m)
    {
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, $"صنف {Guid.NewGuid():N}");
        await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, price);
        await TestDataBuilder.SetStockAsync(db, product.Id, Fixture.TestBranchId, stock);
        return (product.Id, unit.Id);
    }

    private async Task<CompleteSaleResponse> SellAsync(IServiceScope scope, Guid productId, Guid unitId, decimal quantity, decimal paid, Guid methodId)
    {
        var sale = await Get<CompleteSaleHandler>(scope).HandleAsync(new CompleteSaleCommand(
            Fixture.TestBranchId, Guid.NewGuid(), null, 0m,
            new[] { new CompleteSaleItemDto(productId, unitId, quantity, 0m, null) },
            new[] { new CompleteSalePaymentDto(methodId, paid, methodId == TestDataBuilder.VisaPaymentMethodId ? "T-1" : null, Guid.NewGuid()) }),
            CancellationToken.None);
        Assert.True(sale.IsSuccess, sale.Error?.Message);
        return sale.Value;
    }

    private static async Task<decimal> OnHandAsync(AppDbContext db, Guid productId, Guid branchId, Guid? batchId = null) =>
        await db.Stocks.AsNoTracking().IgnoreQueryFilters()
            .Where(s => s.ProductId == productId && s.BranchId == branchId && s.ProductBatchId == batchId).SumAsync(s => s.QuantityOnHand);

    // ===== تقفيل الصندوق =====

    [Fact]
    public async Task التقفيل_بيطرح_المرتجع_من_مبيعات_نفس_طريقة_الدفع_وإعادة_الإرسال_بترجّع_نفس_التقفيل()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 100m);
        var visa = TestDataBuilder.VisaPaymentMethodId;
        var sale = await SellAsync(scope, productId, unitId, 10m, 10m, visa);
        var saleItemId = await db.SaleInvoiceItems.AsNoTracking().Where(i => i.SaleInvoiceId == sale.SaleInvoiceId).Select(i => i.Id).SingleAsync();
        var refund = await Get<ProcessReturnHandler>(scope).HandleAsync(new ProcessReturnCommand(
            sale.SaleInvoiceId, Guid.NewGuid(), ReturnReason.WrongItem, null,
            new[] { new ProcessReturnItemDto(saleItemId, 3m) },
            new[] { new ProcessReturnPaymentDto(visa, 3m, "T-2", Guid.NewGuid()) }), CancellationToken.None);
        Assert.True(refund.IsSuccess, refund.Error?.Message);

        var command = new CompleteCashClosingCommand(
            Fixture.TestBranchId, DateOnly.FromDateTime(DateTime.UtcNow), 0m,
            new[] { new CompleteCashClosingCountDto(visa, 7m) }, ClientRequestId: Guid.NewGuid());
        var first = await Get<CompleteCashClosingHandler>(scope).HandleAsync(command, CancellationToken.None);
        Assert.True(first.IsSuccess, first.Error?.Message);
        var detail = first.Value.Details.Single(d => d.PaymentMethodId == visa);
        Assert.Equal(7m, detail.ExpectedAmount);
        Assert.Equal(0m, detail.Variance);

        using var retryScope = await AdminScopeAsync();
        var retry = await Get<CompleteCashClosingHandler>(retryScope).HandleAsync(command, CancellationToken.None);
        Assert.True(retry.IsSuccess, retry.Error?.Message);
        Assert.True(retry.Value.WasReplay);
        Assert.Equal(first.Value.CashClosingId, retry.Value.CashClosingId);
        Assert.Equal(1, await db.CashClosings.CountAsync());
    }

    [Fact]
    public async Task إلغاء_بيعة_فيزا_من_وردية_مقفّلة_بينطرح_من_الوردية_اللي_صار_فيها()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 100m);
        var visa = TestDataBuilder.VisaPaymentMethodId;
        var sale = await SellAsync(scope, productId, unitId, 10m, 10m, visa);
        Assert.Equal(10m, await CloseAsync(visa));

        var voided = await Get<VoidSaleHandler>(scope).HandleAsync(
            new VoidSaleCommand(sale.SaleInvoiceId, VoidReason.CustomerCancelled, null), CancellationToken.None);
        Assert.True(voided.IsSuccess, voided.Error?.Message);
        Assert.Equal(-10m, await CloseAsync(visa));
        Assert.Equal(0m, await CloseAsync(visa));
    }

    [Fact]
    public async Task تقفيل_والكاشير_لسا_بيبيع_كل_مبلغ_بينحسب_بتقفيل_واحد_بالزبط()
    {
        const int cashiers = 4, salesEach = 40;
        var cash = TestDataBuilder.CashPaymentMethodId;
        Guid productId, unitId;
        using (var setup = await AdminScopeAsync())
        {
            (productId, unitId) = await ProductAsync(CreateDbContext(setup), 1000m);
        }

        var selling = Task.WhenAll(Enumerable.Range(0, cashiers).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < salesEach; i++)
            {
                using var scope = await AdminScopeAsync();
                await SellAsync(scope, productId, unitId, 1m, 1m, cash);
            }
        })));

        var total = 0m;
        while (!selling.IsCompleted)
        {
            total += await CloseAsync(cash);
        }

        await selling;
        total += await CloseAsync(cash);
        Assert.Equal(cashiers * salesEach * 1m, total);
    }

    private async Task<decimal> CloseAsync(Guid paymentMethodId)
    {
        using var scope = await AdminScopeAsync();
        var closing = await Get<CompleteCashClosingHandler>(scope).HandleAsync(new CompleteCashClosingCommand(
            Fixture.TestBranchId, DateOnly.FromDateTime(DateTime.UtcNow), 0m,
            Array.Empty<CompleteCashClosingCountDto>(), ClientRequestId: Guid.NewGuid()), CancellationToken.None);
        Assert.True(closing.IsSuccess, closing.Error?.Message);
        return closing.Value.Details.Single(d => d.PaymentMethodId == paymentMethodId).ExpectedAmount;
    }

    // ===== الجرد =====

    private async Task<(Guid StocktakeId, Guid ItemId)> StartStocktakeAsync(IServiceScope scope, Guid productId)
    {
        var created = await Get<CreateStocktakeHandler>(scope).HandleAsync(
            new CreateStocktakeCommand(Fixture.TestBranchId, false, new[] { productId }), CancellationToken.None);
        Assert.True(created.IsSuccess, created.Error?.Message);
        var itemId = await CreateDbContext(scope).StocktakeItems.AsNoTracking()
            .Where(i => i.StocktakeId == created.Value.StocktakeId).Select(i => i.Id).SingleAsync();
        return (created.Value.StocktakeId, itemId);
    }

    private static async Task CountAsync(IServiceScope scope, (Guid StocktakeId, Guid ItemId) stocktake, decimal counted)
    {
        var result = await Get<RecordStocktakeCountHandler>(scope).HandleAsync(
            new RecordStocktakeCountCommand(stocktake.StocktakeId, stocktake.ItemId, counted), CancellationToken.None);
        Assert.True(result.IsSuccess, result.Error?.Message);
    }

    private static async Task ApproveAsync(IServiceScope scope, (Guid StocktakeId, Guid ItemId) stocktake)
    {
        var completed = await Get<CompleteStocktakeHandler>(scope).HandleAsync(new CompleteStocktakeCommand(stocktake.StocktakeId), CancellationToken.None);
        Assert.True(completed.IsSuccess, completed.Error?.Message);
        var approved = await Get<ApproveStocktakeHandler>(scope).HandleAsync(new ApproveStocktakeCommand(stocktake.StocktakeId), CancellationToken.None);
        Assert.True(approved.IsSuccess, approved.Error?.Message);
    }

    [Fact]
    public async Task بيعة_بين_فتح_الجرد_والعدّ_وبيعة_بعد_العدّ_ما_بتخرّب_الرصيد()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 30m);
        var stocktake = await StartStocktakeAsync(scope, productId);

        await SellAsync(scope, productId, unitId, 5m, 5m, TestDataBuilder.CashPaymentMethodId);
        await CountAsync(scope, stocktake, 25m); // الرف فيه 25 فعلًا - ما في فرق
        await SellAsync(scope, productId, unitId, 2m, 2m, TestDataBuilder.CashPaymentMethodId);
        await ApproveAsync(scope, stocktake);

        Assert.Equal(23m, await OnHandAsync(db, productId, Fixture.TestBranchId));
    }

    [Fact]
    public async Task جردين_متداخلين_على_نفس_الصنف_ما_بيصححوا_نفس_الفرق_مرتين()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, _) = await ProductAsync(db, 30m);
        var first = await StartStocktakeAsync(scope, productId);
        var second = await StartStocktakeAsync(scope, productId);
        await CountAsync(scope, first, 25m);
        await CountAsync(scope, second, 25m);

        using (var approve1 = await AdminScopeAsync()) await ApproveAsync(approve1, first);
        using (var approve2 = await AdminScopeAsync()) await ApproveAsync(approve2, second);

        Assert.Equal(25m, await OnHandAsync(db, productId, Fixture.TestBranchId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task جرد_أقدم_بينعتمد_بعد_الأحدث_ما_بيرجّع_اللي_صحّحه_الأحدث(bool newerFindsShortage)
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, _) = await ProductAsync(db, 100m);
        var older = await StartStocktakeAsync(scope, productId);
        var newer = await StartStocktakeAsync(scope, productId);
        // الأحدث لقى نقص 5، أو لقى الرصيد صح والقديم كان غلطان بالعدّ: بالحالتين الأحدث هو الصح.
        await CountAsync(scope, older, newerFindsShortage ? 100m : 95m);
        await CountAsync(scope, newer, newerFindsShortage ? 95m : 100m);

        using (var approve1 = await AdminScopeAsync()) await ApproveAsync(approve1, newer);
        using (var approve2 = await AdminScopeAsync()) await ApproveAsync(approve2, older);

        Assert.Equal(newerFindsShortage ? 95m : 100m, await OnHandAsync(db, productId, Fixture.TestBranchId));
        Assert.Equal(newerFindsShortage ? 1 : 0, await db.StockMovements.CountAsync(m => m.ProductId == productId
            && (m.MovementType == MovementType.StocktakeCorrectionIncrease || m.MovementType == MovementType.StocktakeCorrectionDecrease)));
    }

    [Fact]
    public async Task اعتماد_جردين_بنفس_اللحظة_بيطبّق_الفرق_مرة_وحدة()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        for (var round = 0; round < 5; round++)
        {
            var (productId, _) = await ProductAsync(db, 30m);
            var first = await StartStocktakeAsync(scope, productId);
            var second = await StartStocktakeAsync(scope, productId);
            await CountAsync(scope, first, 25m);
            await CountAsync(scope, second, 25m);

            await Task.WhenAll(new[] { first, second }.Select(async stocktake =>
            {
                using var own = await AdminScopeAsync();
                await ApproveAsync(own, stocktake);
            }));

            Assert.Equal(25m, await OnHandAsync(db, productId, Fixture.TestBranchId));
        }
    }

    [Fact]
    public async Task إعادة_إرسال_نفس_النقل_بترجّع_نفسه_وما_بتخصم_مرتين()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 50m);
        var destination = await TestDataBuilder.CreateBranchAsync(db, "فرع وجهة الإعادة", "RETRYDST");
        var command = new CreateStockTransferCommand(Fixture.TestBranchId, destination.Id,
            new[] { new CreateStockTransferItemDto(productId, unitId, 10m, null) }, Guid.NewGuid());

        var first = await Get<CreateStockTransferHandler>(scope).HandleAsync(command, CancellationToken.None);
        Assert.True(first.IsSuccess, first.Error?.Message);
        using var retryScope = await AdminScopeAsync();
        var retry = await Get<CreateStockTransferHandler>(retryScope).HandleAsync(command, CancellationToken.None);

        Assert.Equal(first.Value, retry.Value);
        Assert.Equal(command.ClientRequestId, first.Value.StockTransferId);
        Assert.Equal(40m, await OnHandAsync(db, productId, Fixture.TestBranchId));
    }

    // ===== التلف والضيافة =====

    private async Task<(Guid ProductId, Guid UnitId, Guid Early, Guid Late)> BatchProductAsync(AppDbContext db, decimal early, decimal late)
    {
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, $"صنف دفعات {Guid.NewGuid():N}", isBatchTracked: true);
        await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, 1m);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var lateBatch = await TestDataBuilder.CreateBatchAsync(db, product.Id, Fixture.TestBranchId, "LATE", 1m, today.AddDays(90));
        var earlyBatch = await TestDataBuilder.CreateBatchAsync(db, product.Id, Fixture.TestBranchId, "EARLY", 1m, today.AddDays(5));
        await TestDataBuilder.SetStockAsync(db, product.Id, Fixture.TestBranchId, early, earlyBatch.Id);
        await TestDataBuilder.SetStockAsync(db, product.Id, Fixture.TestBranchId, late, lateBatch.Id);
        return (product.Id, unit.Id, earlyBatch.Id, lateBatch.Id);
    }

    [Fact]
    public async Task تلف_صنف_متتبَّع_دفعات_بينزل_من_الدفعات_الأقرب_انتهاء_ومش_من_صف_بلا_دفعة()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var p = await BatchProductAsync(db, early: 3m, late: 10m);

        var waste = await Get<RecordWasteIssueHandler>(scope).HandleAsync(
            new RecordWasteIssueCommand(p.ProductId, p.UnitId, Fixture.TestBranchId, 5m, Enum.GetValues<WasteReason>()[0], "تلف"), CancellationToken.None);
        Assert.True(waste.IsSuccess, waste.Error?.Message);
        Assert.Equal(0m, await OnHandAsync(db, p.ProductId, Fixture.TestBranchId, p.Early));
        Assert.Equal(8m, await OnHandAsync(db, p.ProductId, Fixture.TestBranchId, p.Late));
        Assert.Equal(0m, await OnHandAsync(db, p.ProductId, Fixture.TestBranchId));

        // دفعة محددة بالاسم = منها هي بس
        var chosen = await Get<RecordWasteIssueHandler>(scope).HandleAsync(
            new RecordWasteIssueCommand(p.ProductId, p.UnitId, Fixture.TestBranchId, 1m, Enum.GetValues<WasteReason>()[0], "تلف", ProductBatchId: p.Late), CancellationToken.None);
        Assert.True(chosen.IsSuccess, chosen.Error?.Message);
        Assert.Equal(7m, await OnHandAsync(db, p.ProductId, Fixture.TestBranchId, p.Late));

        // دفعة صنف تاني = مرفوض
        var other = await BatchProductAsync(db, 1m, 1m);
        var mismatch = await Get<RecordWasteIssueHandler>(scope).HandleAsync(
            new RecordWasteIssueCommand(p.ProductId, p.UnitId, Fixture.TestBranchId, 1m, Enum.GetValues<WasteReason>()[0], "تلف", ProductBatchId: other.Early), CancellationToken.None);
        Assert.Equal("Waste.BatchMismatch", mismatch.Error?.Code);
    }

    [Fact]
    public async Task ضيافة_صنف_متتبَّع_دفعات_بتنزل_من_الأقرب_انتهاء()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var p = await BatchProductAsync(db, early: 3m, late: 10m);
        await db.Products.Where(x => x.Id == p.ProductId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsComplimentaryAllowed, true));

        var issue = await Get<RecordComplimentaryIssueHandler>(scope).HandleAsync(
            new RecordComplimentaryIssueCommand(p.ProductId, p.UnitId, Fixture.TestBranchId, 2m, "ضيافة"), CancellationToken.None);
        Assert.True(issue.IsSuccess, issue.Error?.Message);
        Assert.Equal(1m, await OnHandAsync(db, p.ProductId, Fixture.TestBranchId, p.Early));
        Assert.Equal(10m, await OnHandAsync(db, p.ProductId, Fixture.TestBranchId, p.Late));
    }

    // ===== العروض =====

    [Fact]
    public async Task تعديل_سعر_عرض_شغّال_ما_بيغيّر_سعر_بيعة_أوفلاين_انباعت_بالعرض_القديم()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 100m);
        var starts = DateTime.UtcNow.AddDays(-1);
        var ends = DateTime.UtcNow.AddDays(10);
        var promo = await Get<CreatePromotionHandler>(scope).HandleAsync(new CreatePromotionCommand(
            productId, "3 بـ2.500", 3, 2.500m, null, starts, ends, new[] { Fixture.TestBranchId }), CancellationToken.None);
        Assert.True(promo.IsSuccess, promo.Error?.Message);
        var updated = await Get<UpdatePromotionHandler>(scope).HandleAsync(new UpdatePromotionCommand(
            promo.Value.PromotionId, "3 بـ2.800", 3, 2.800m, null, starts, ends), CancellationToken.None);
        Assert.True(updated.IsSuccess, updated.Error?.Message);

        using var saleScope = await AdminScopeAsync();
        async Task<Result<CompleteSaleResponse>> Sell(Guid promotionId, decimal paid) =>
            await Get<CompleteSaleHandler>(saleScope).HandleAsync(new CompleteSaleCommand(
                Fixture.TestBranchId, Guid.NewGuid(), null, 0m,
                new[] { new CompleteSaleItemDto(productId, unitId, 3m, 0m, null, 1, promotionId) },
                new[] { new CompleteSalePaymentDto(TestDataBuilder.CashPaymentMethodId, paid, null, Guid.NewGuid()) }), CancellationToken.None);

        var old = await Sell(promo.Value.PromotionId, 2.500m);
        Assert.True(old.IsSuccess, old.Error?.Message);
        Assert.Equal(2.500m, old.Value.TotalAmount);

        var replacement = await db.Promotions.AsNoTracking().SingleAsync(x => x.ProductId == productId && x.Id != promo.Value.PromotionId);
        var current = await Sell(replacement.Id, 2.800m);
        Assert.True(current.IsSuccess, current.Error?.Message);
        Assert.Equal(2.800m, current.Value.TotalAmount);
    }

    // ===== الشراء والنقل =====

    [Fact]
    public async Task شراء_على_دفعة_موجودة_بتكلفة_جديدة_بيعطي_متوسط_مرجّح_وبيرفع_نسخة_الكتالوج()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var p = await BatchProductAsync(db, early: 10m, late: 1m); // تكلفة 1.000
        var supplier = await TestDataBuilder.CreateSupplierAsync(db);
        var versionBefore = await Get<ICatalogVersionService>(scope).GetCurrentVersionAsync(CancellationToken.None);

        var purchase = await Get<CompletePurchaseInvoiceHandler>(scope).HandleAsync(new CompletePurchaseInvoiceCommand(
            Fixture.TestBranchId, supplier.Id, "S-1",
            new[] { new CompletePurchaseInvoiceItemDto(p.ProductId, p.UnitId, 30m, 2m, p.Early, null, null) }), CancellationToken.None);
        Assert.True(purchase.IsSuccess, purchase.Error?.Message);

        var cost = await db.ProductBatches.AsNoTracking().Where(b => b.Id == p.Early).Select(b => b.UnitCost).SingleAsync();
        Assert.Equal(1.75m, cost); // (10×1 + 30×2) ÷ 40
        Assert.Equal(40m, await OnHandAsync(db, p.ProductId, Fixture.TestBranchId, p.Early));
        Assert.True(await Get<ICatalogVersionService>(scope).GetCurrentVersionAsync(CancellationToken.None) > versionBefore);
    }

    [Fact]
    public async Task نقل_بضاعة_بينزل_من_المصدر_وبيوصل_الوجهة_وبينعرض_بوحدته_وفوق_الرصيد_بينرفض()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, _) = await ProductAsync(db, 30m);
        var product = await db.Products.Include(p => p.Units).FirstAsync(p => p.Id == productId);
        var carton = product.AddUnit("كرتونة", 12m, isBaseUnit: false);
        db.ProductUnits.Add(carton);
        await db.SaveChangesAsync();
        var destination = await TestDataBuilder.CreateBranchAsync(db, "فرع وجهة الإصلاحات", "FIXDST");
        await TestDataBuilder.EnsureDocumentSequencesProvisionedAsync(db, destination.Id);

        Task<Result<CreateStockTransferResponse>> Transfer(decimal cartons) => Get<CreateStockTransferHandler>(scope).HandleAsync(
            new CreateStockTransferCommand(Fixture.TestBranchId, destination.Id,
                new[] { new CreateStockTransferItemDto(productId, carton.Id, cartons, null) }), CancellationToken.None);

        var sent = await Transfer(2m);
        Assert.True(sent.IsSuccess, sent.Error?.Message);
        Assert.Equal(6m, await OnHandAsync(db, productId, Fixture.TestBranchId));

        var detail = await Get<GetStockTransferDetailHandler>(scope).HandleAsync(new GetStockTransferDetailQuery(sent.Value.StockTransferId), CancellationToken.None);
        var line = Assert.Single(detail.Value.Items);
        Assert.Equal(("كرتونة", 2m, 24m), (line.UnitName, line.Quantity, line.QuantityBase));

        Assert.True((await Transfer(1m)).IsFailure);
        Assert.Equal(6m, await OnHandAsync(db, productId, Fixture.TestBranchId));

        using var receiveScope = await AdminScopeAsync();
        var received = await Get<ReceiveStockTransferHandler>(receiveScope).HandleAsync(new ReceiveStockTransferCommand(sent.Value.StockTransferId), CancellationToken.None);
        Assert.True(received.IsSuccess, received.Error?.Message);
        Assert.Equal(24m, await OnHandAsync(db, productId, destination.Id));
    }

    [Fact]
    public async Task نقلين_متزامنين_ما_بيطلّعوا_أكتر_من_الرصيد()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 10m);
        var destination = await TestDataBuilder.CreateBranchAsync(db, "فرع وجهة الإصلاحات", "FIXDST");

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            using var own = await AdminScopeAsync();
            return await Get<CreateStockTransferHandler>(own).HandleAsync(new CreateStockTransferCommand(
                Fixture.TestBranchId, destination.Id, new[] { new CreateStockTransferItemDto(productId, unitId, 6m, null) }), CancellationToken.None);
        }));

        Assert.Equal(1, results.Count(r => r.IsSuccess));
        Assert.Equal(4m, await OnHandAsync(db, productId, Fixture.TestBranchId));
    }

    // ===== مسودة فاتورة من صورة =====

    private sealed class FakeImageStorage : IImageStorageService
    {
        public Task<Result<string>> SaveAsWebPAsync(byte[] imageBytes, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Success("test/fake.webp"));
    }

    private sealed class FakeExtraction : IInvoiceExtractionService
    {
        public Task<Result<InvoiceExtractionOutcome>> ExtractAsync(byte[] imageBytes, string mimeType, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Success(new InvoiceExtractionOutcome("Fake", new InvoiceExtractionResult(
                "مورد", "R-1", null, "JOD", Array.Empty<InvoiceExtractionItem>(), 5m, "High", Array.Empty<string>()))));
    }

    [Fact]
    public async Task رفع_نفس_الصورة_مرتين_بنفس_المفتاح_مسودة_وحدة()
    {
        var command = new CreatePurchaseInvoiceDraftFromImageCommand(
            Fixture.TestBranchId, new byte[] { 1, 2, 3 }, "image/png", null, null, ClientRequestId: Guid.NewGuid());

        async Task<Guid> UploadAsync()
        {
            using var scope = await AdminScopeAsync();
            var handler = new CreatePurchaseInvoiceDraftFromImageHandler(
                Get<IApplicationDbContext>(scope), new FakeImageStorage(), new FakeExtraction(),
                Get<ICurrentUserContext>(scope), Get<IDateTimeProvider>(scope), Get<INotificationDispatcher>(scope));
            var result = await handler.HandleAsync(command, CancellationToken.None);
            Assert.True(result.IsSuccess, result.Error?.Message);
            return result.Value.DraftId;
        }

        Assert.Equal(await UploadAsync(), await UploadAsync());
        using var check = await AdminScopeAsync();
        Assert.Equal(1, await CreateDbContext(check).PurchaseInvoiceDrafts.CountAsync());
    }
}
