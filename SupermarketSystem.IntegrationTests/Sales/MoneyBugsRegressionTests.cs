using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Application.Purchasing.PurchaseInvoiceDrafts;
using SupermarketSystem.Application.Sales.CompleteSale;
using SupermarketSystem.Application.Sales.GetSaleInvoiceById;
using SupermarketSystem.Application.Sales.ProcessReturn;
using SupermarketSystem.Domain.Branches;
using SupermarketSystem.Domain.Purchasing;
using SupermarketSystem.Domain.Sales;
using SupermarketSystem.IntegrationTests.Common;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Sales;

/// <summary>
/// ثلاث أغلاط مصاري انمسكت بمراجعة الكود (23/12/2026): دفعة مسودة الشراء المدفوعة، الإرجاع اللي بيتجاهل الخصم،
/// وتقفيل صندوق لفرع غير فرع المستخدم.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class MoneyBugsRegressionTests : IntegrationTestBase
{
    public MoneyBugsRegressionTests(DatabaseFixture fixture) : base(fixture) { }

    [Fact]
    public async Task اعتماد_مسودة_مدفوعة_نقدًا_يسجّل_الدفعة_ويكمل_المسودة_مرة_واحدة()
    {
        using var scope = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
        var db = CreateDbContext(scope);
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, "منتج مسودة مدفوعة");
        var supplier = await TestDataBuilder.CreateSupplierAsync(db);

        var items = new[]
        {
            new PurchaseInvoiceDraftItemDto("مستخرَج", 4m, "حبة", 3m, 12m, product.Id, product.Name, unit.Id, false, null, null)
        };
        var draft = new PurchaseInvoiceDraft(
            Fixture.TestBranchId, "test/paid.webp", "Test", "مورد", null, null, null, "JOD", null, "High",
            PurchaseInvoiceDraftItemsSerializer.SerializeWarnings(Array.Empty<string>()),
            PurchaseInvoiceDraftItemsSerializer.Serialize(items),
            paidNowAmount: 5m, paidNowPaymentMethodId: TestDataBuilder.CashPaymentMethodId);
        draft.UpdateForReview(supplier.Id, "REF-PAID", draft.ItemsJson);
        db.PurchaseInvoiceDrafts.Add(draft);
        await db.SaveChangesAsync();

        var handler = scope.ServiceProvider.GetRequiredService<CompletePurchaseInvoiceDraftHandler>();
        var result = await handler.HandleAsync(new CompletePurchaseInvoiceDraftCommand(draft.Id), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message);

        using var check = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(check, Fixture);
        var fresh = CreateDbContext(check);
        var invoice = await fresh.PurchaseInvoices.AsNoTracking().Include(i => i.Payments)
            .SingleAsync(i => i.Id == result.Value.PurchaseInvoiceId);
        Assert.Equal(5m, invoice.TotalPaidAmount);
        Assert.Equal(5m, Assert.Single(invoice.Payments).Amount);
        var savedDraft = await fresh.PurchaseInvoiceDrafts.AsNoTracking().SingleAsync(d => d.Id == draft.Id);
        Assert.Equal(PurchaseInvoiceDraftStatus.Completed, savedDraft.Status);
        Assert.Equal(4m, (await fresh.Stocks.AsNoTracking().SingleAsync(s => s.ProductId == product.Id)).QuantityOnHand);
    }

    [Fact]
    public async Task إرجاع_فاتورة_عليها_خصم_سطر_وخصم_فاتورة_يرجّع_المدفوع_فعلًا_بالضبط()
    {
        using var scope = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
        var db = CreateDbContext(scope);
        await TestDataBuilder.EnsureDocumentSequencesProvisionedAsync(db, Fixture.TestBranchId);
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, "منتج مخصوم");
        await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, 1.000m);
        await TestDataBuilder.SetStockAsync(db, product.Id, Fixture.TestBranchId, 100m);

        // 3 × 1.000 - خصم سطر 0.200 = 2.800، ثم خصم فاتورة 0.200 = 2.600 مدفوعة (ضمن حد الخصم اليدوي).
        var sale = await scope.ServiceProvider.GetRequiredService<CompleteSaleHandler>().HandleAsync(
            new CompleteSaleCommand(
                Fixture.TestBranchId, Guid.NewGuid(), null, 0.200m,
                new[] { new CompleteSaleItemDto(product.Id, unit.Id, 3m, 0.200m, null) },
                new[] { new CompleteSalePaymentDto(TestDataBuilder.CashPaymentMethodId, 2.600m, null, Guid.NewGuid()) }),
            CancellationToken.None);
        Assert.True(sale.IsSuccess, sale.Error?.Message);

        var detail = await ReadSaleAsync(sale.Value.SaleInvoiceId);
        var line = Assert.Single(detail.Items);
        Assert.Equal(2.600m, line.NetLineTotal);

        // السعر قبل الخصم (3 × 1.000) ما بقى مقبول.
        var tooMuch = await ReturnAsync(sale.Value.SaleInvoiceId, line.SaleInvoiceItemId, 3m, 3.000m);
        Assert.True(tooMuch.IsFailure);
        Assert.Equal("Return.RefundExceedsReturnTotal", tooMuch.Error!.Code);

        // حبة حبة: 0.867 ثم 0.866 ثم 0.867 = 2.600 بلا زيادة ولا نقصان فلس من التقريب.
        var expected = new[] { 0.867m, 0.866m, 0.867m };
        foreach (var amount in expected)
        {
            var partial = await ReturnAsync(sale.Value.SaleInvoiceId, line.SaleInvoiceItemId, 1m, amount);
            Assert.True(partial.IsSuccess, partial.Error?.Message);
            Assert.Equal(amount, partial.Value.TotalAmount);
        }

        var after = await ReadSaleAsync(sale.Value.SaleInvoiceId);
        Assert.Equal(2.600m, after.TotalReturnedAmount);
        Assert.Equal((int)SaleInvoiceStatus.FullyReturned, after.StatusCode);
    }

    [Fact]
    public async Task كاشير_ما_بيقدر_يقفّل_صندوق_فرع_غير_فرعه()
    {
        Guid otherBranchId;
        using (var scope = CreateScope())
        {
            var db = CreateDbContext(scope);
            var other = new Branch("فرع تاني", "B" + Guid.NewGuid().ToString("N")[..6], null, null);
            db.Set<Branch>().Add(other);
            await db.SaveChangesAsync();
            otherBranchId = other.Id;
        }

        var (_, username) = await UsersTestDataHelper.CreateUserWithRoleReturningUsernameAsync(
            Fixture.Factory.Services, Fixture.TestBranchId, UsersTestDataHelper.CashierRoleId, "closing.cashier");
        var cashier = await LoginHelper.LoginAsAsync(Fixture, username, UsersTestDataHelper.DefaultPassword, appType: "Cashier");

        object Body(Guid branchId) => new
        {
            branchId, businessDate = DateOnly.FromDateTime(DateTime.UtcNow), countedCash = 0m, countedDetails = Array.Empty<object>()
        };

        var foreign = await cashier.PostAsJsonAsync("/api/v1/cash-closings", Body(otherBranchId));
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);

        var own = await cashier.PostAsJsonAsync("/api/v1/cash-closings", Body(Fixture.TestBranchId));
        Assert.True(own.IsSuccessStatusCode, await own.Content.ReadAsStringAsync());
    }

    private async Task<SaleInvoiceDetailDto> ReadSaleAsync(Guid saleId)
    {
        using var scope = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
        var result = await scope.ServiceProvider.GetRequiredService<GetSaleInvoiceByIdHandler>()
            .HandleAsync(new GetSaleInvoiceByIdQuery(saleId), CancellationToken.None);
        return result.Value;
    }

    private async Task<SupermarketSystem.Application.Common.Results.Result<ProcessReturnResponse>> ReturnAsync(
        Guid saleId, Guid saleItemId, decimal quantity, decimal refund)
    {
        using var scope = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
        return await scope.ServiceProvider.GetRequiredService<ProcessReturnHandler>().HandleAsync(
            new ProcessReturnCommand(
                saleId, Guid.NewGuid(), ReturnReason.CustomerChangedMind, null,
                new[] { new ProcessReturnItemDto(saleItemId, quantity) },
                new[] { new ProcessReturnPaymentDto(TestDataBuilder.CashPaymentMethodId, refund, null, Guid.NewGuid()) }),
            CancellationToken.None);
    }
}
