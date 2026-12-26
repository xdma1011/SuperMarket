using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Application.Catalog.CreateProduct;
using SupermarketSystem.Application.Catalog.CreateProductBranch;
using SupermarketSystem.Application.Catalog.CreateProductCategory;

namespace SupermarketSystem.IntegrationTests.Ordering;

/// <summary>
/// يبني منتجًا جاهزًا للبيع بفرع الاختبار (تصنيف + منتج بوحدة أساسية +
/// سطر ProductBranches فعلي - راجع CLAUDE.md §1.8: بلا هذا السطر الأخير
/// المنتج غير مرئي كليًا لأي عملية طلب/بيع) - يخدم كل اختبارات Ordering
/// اللي محتاجة صنف قابل للطلب فعليًا.
/// </summary>
internal static class OrderingTestDataHelper
{
    /// <summary>عميل HTTP داخل بهوية زبون التطبيق (زي ما بيرجع من verify-otp) - بينشئ الزبون لو مش موجود.</summary>
    public static async Task<(HttpClient Client, Guid CustomerId)> CustomerClientAsync(DatabaseFixture fixture, string phone)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SupermarketSystem.Infrastructure.Persistence.AppDbContext>();
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Phone == phone);
        if (customer is null)
        {
            customer = new SupermarketSystem.Domain.Customers.Customer(phone, phone, email: null);
            db.Customers.Add(customer);
            await db.SaveChangesAsync();
        }

        var token = scope.ServiceProvider
            .GetRequiredService<SupermarketSystem.Application.Common.Interfaces.ICustomerAuthTokenService>().CreateAccessToken(customer.Id, phone);
        var client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token.Token);
        return (client, customer.Id);
    }

    public static async Task<(Guid ProductId, Guid ProductUnitId, decimal SellingPrice)> CreateSellableProductAsync(
        IServiceProvider services, Guid branchId, decimal sellingPrice = 2.5m)
    {
        var categoryHandler = services.GetRequiredService<CreateProductCategoryHandler>();
        var categoryResult = await categoryHandler.HandleAsync(
            new CreateProductCategoryCommand($"تصنيف-{Guid.NewGuid():N}", ParentCategoryId: null), CancellationToken.None);

        var productHandler = services.GetRequiredService<CreateProductHandler>();
        var productResult = await productHandler.HandleAsync(new CreateProductCommand(
            $"منتج-{Guid.NewGuid():N}", Description: null, categoryResult.Value.CategoryId,
            IsBatchTracked: false, SuggestedRetailPrice: null, ExpectedShelfLifeDays: null,
            Units: new[] { new CreateProductUnitDto("قطعة", 1m, true) },
            Barcodes: Array.Empty<CreateProductBarcodeDto>()), CancellationToken.None);

        var branchHandler = services.GetRequiredService<CreateProductBranchHandler>();
        var branchResult = await branchHandler.HandleAsync(new CreateProductBranchCommand(
            productResult.Value.ProductId, branchId, sellingPrice, MinimumStock: null, MaximumStock: null),
            CancellationToken.None);

        Xunit.Assert.True(branchResult.IsSuccess, branchResult.Error?.Message);

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SupermarketSystem.Infrastructure.Persistence.AppDbContext>();

        // ✅ Product الجديد يبلش Active مباشرة من الآن (كانت فجوة حقيقية:
        // PendingApproval للأبد بلا أي Handler يرفّعه - راجع تعليق
        // PublicCatalogTests.cs للتفاصيل الكاملة والإصلاح). الاستدعاء هون
        // بقي (no-op الآن) توثيقًا للنية بس.
        var product = await db.Products.FirstAsync(p => p.Id == productResult.Value.ProductId);
        product.ChangeStatus(SupermarketSystem.Domain.Catalog.ProductStatus.Active);
        await db.SaveChangesAsync();

        // جِب معرّف الوحدة الأساسية فعليًا (Product.AddUnit ما بيرجّع معرّفها بالـresponse).
        var unit = await db.ProductUnits
            .Where(u => u.ProductId == productResult.Value.ProductId && u.IsBaseUnit)
            .Select(u => u.Id)
            .FirstAsync();

        return (productResult.Value.ProductId, unit, sellingPrice);
    }
}
