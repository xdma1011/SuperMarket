using System.Net.Http.Json;
using System.Text.Json;
using SupermarketSystem.IntegrationTests.Common;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Search;

[Collection(DatabaseCollection.Name)]
public sealed class GlobalSearchHttpTests : IntegrationTestBase
{
    public GlobalSearchHttpTests(DatabaseFixture fixture) : base(fixture) { }

    private static async Task<List<(string Type, string Title, string Link)>> SearchAsync(HttpClient client, string text, bool documents = false)
    {
        var response = await client.GetAsync($"/api/v1/search?q={Uri.EscapeDataString(text)}&documents={documents}");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("hits").EnumerateArray()
            .Select(h => (h.GetProperty("type").GetString()!, h.GetProperty("title").GetString()!, h.GetProperty("link").GetString()!)).ToList();
    }

    [Fact]
    public async Task البحث_العام_بيلاقي_كل_الأنواع_والمستندات_لحالها_وبيتجاهل_الهمزة()
    {
        using var scope = CreateScope();
        var db = CreateDbContext(scope);
        await TestDataBuilder.EnsureDocumentSequencesProvisionedAsync(db, Fixture.TestBranchId);
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, "أرز زنبقة");
        await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, 5m);
        await TestDataBuilder.SetStockAsync(db, product.Id, Fixture.TestBranchId, 10m);
        var customer = await TestDataBuilder.CreateCustomerAsync(db, "زبونة زنبقة", "0795550001");
        var supplier = await TestDataBuilder.CreateSupplierAsync(db, "شركة زنبقة");
        await TestDataBuilder.CreateBranchAsync(db, "فرع زنبقة", "ZNB");
        var admin = await CreateAuthenticatedClientAsync();
        (await admin.PostAsJsonAsync("/api/v1/employees", new { branchId = Fixture.TestBranchId, fullName = "موظف زنبقة", monthlySalary = 100m })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync("/api/v1/purchase-invoices", new
        {
            branchId = Fixture.TestBranchId, supplierId = supplier.Id, supplierInvoiceReference = "REF-ZNB",
            items = new[] { new { productId = product.Id, productUnitId = unit.Id, quantity = 1m, unitCost = 1m } }
        })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync("/api/v1/sales", new
        {
            branchId = Fixture.TestBranchId, clientRequestId = Guid.NewGuid(), customerId = customer.Id, invoiceDiscountAmount = 0m,
            items = new[] { new { productId = product.Id, productUnitId = unit.Id, quantity = 1m, manualDiscountAmount = 0m } },
            payments = new[] { new { paymentMethodId = TestDataBuilder.CashPaymentMethodId, amount = 5m, clientRequestId = Guid.NewGuid() } }
        })).EnsureSuccessStatusCode();

        // ة/ه: "زنبقه" بتلاقي "زنبقة"، و"ارز" بتلاقي "أرز".
        var records = await SearchAsync(admin, "زنبقه");
        Assert.Superset(new HashSet<string> { "product", "customer", "supplier", "branch", "employee" }, records.Select(r => r.Type).ToHashSet());
        Assert.DoesNotContain(records, r => r.Type is "sale" or "purchase");
        Assert.Contains(await SearchAsync(admin, "ارز"), r => r.Title == "أرز زنبقة" && r.Link.StartsWith("/catalog?search="));
        Assert.Contains(await SearchAsync(admin, "هامش الربح"), r => r.Type == "setting");

        var documents = await SearchAsync(admin, "زنبقه", documents: true);
        Assert.Equal(new[] { "purchase", "sale" }, documents.Select(d => d.Type).Order().ToArray());
        Assert.Contains(await SearchAsync(admin, "REF-ZNB", documents: true), d => d.Type == "purchase");
        var invoice = documents.Single(d => d.Type == "purchase").Title;
        var list = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/purchase-invoices?search={invoice}");
        Assert.Equal(1, list.GetProperty("totalCount").GetInt32());

        // حرف واحد أو رموز LIKE: ولا شي.
        Assert.Empty(await SearchAsync(admin, "ز"));
        Assert.Empty(await SearchAsync(admin, "%%%"));

        // الكاشير: بلا موردين ولا موظفين ولا أسعار شراء - فواتير البيع بس.
        var (_, cashierName) = await UsersTestDataHelper.CreateUserWithRoleReturningUsernameAsync(
            Fixture.Factory.Services, Fixture.TestBranchId, UsersTestDataHelper.CashierRoleId, "search.cashier");
        var cashier = await LoginHelper.LoginAsAsync(Fixture, cashierName, UsersTestDataHelper.DefaultPassword);
        Assert.Empty(await SearchAsync(cashier, "زنبقه"));
        Assert.Equal(new[] { "sale" }, (await SearchAsync(cashier, "زنبقه", documents: true)).Select(d => d.Type).ToArray());
    }
}
