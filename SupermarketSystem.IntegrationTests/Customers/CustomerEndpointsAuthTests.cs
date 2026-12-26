using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupermarketSystem.IntegrationTests.Ordering;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Customers;

/// <summary>
/// endpoints تطبيق الزبائن بهوية الزبون نفسه حصرًا، وإدارة الزبائن للموظف صاحب الصلاحية.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class CustomerEndpointsAuthTests : IntegrationTestBase
{
    public CustomerEndpointsAuthTests(DatabaseFixture fixture) : base(fixture) { }

    [Fact]
    public async Task قائمة_الزبائن_محمية_401_بلا_توكن_ومسموحة_بتوكن_صحيح()
    {
        var anonymous = CreateAnonymousClient();
        var anonymousResponse = await anonymous.GetAsync("/api/v1/customers");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        var authenticated = await CreateAuthenticatedClientAsync();
        var authenticatedResponse = await authenticated.GetAsync("/api/v1/customers");
        Assert.Equal(HttpStatusCode.OK, authenticatedResponse.StatusCode);
    }

    [Fact]
    public async Task زبون_بيوصل_لبياناته_هو_بس_وبيانات_غيره_وتوكن_مزوّر_أو_توكن_موظف_مرفوضين()
    {
        var (productId, unitId, _) = await OrderingTestDataHelper.CreateSellableProductAsync(Fixture.Factory.Services, Fixture.TestBranchId);
        var (mine, myId) = await OrderingTestDataHelper.CustomerClientAsync(Fixture, "0793330001");
        var (other, otherId) = await OrderingTestDataHelper.CustomerClientAsync(Fixture, "0793330002");

        // رقم زبون تاني بجسم الطلب ما بيغيّر شي: الطلب بينسجل على صاحب التوكن.
        var placed = await mine.PostAsJsonAsync("/api/v1/orders", new
        {
            CustomerPhone = "0793330002", CustomerId = otherId, CustomerName = "أبو سامي", BranchId = Fixture.TestBranchId,
            Items = new[] { new { ProductId = productId, ProductUnitId = unitId, Quantity = 1m } }
        });
        Assert.Equal(HttpStatusCode.Created, placed.StatusCode);
        var orderId = JsonDocument.Parse(await placed.Content.ReadAsStringAsync()).RootElement.GetProperty("orderId").GetGuid();
        using (var scope = CreateScope())
        {
            var db = CreateDbContext(scope);
            Assert.Equal(myId, await db.Orders.IgnoreQueryFilters().Where(o => o.Id == orderId).Select(o => o.CustomerId).SingleAsync());
            Assert.Equal("أبو سامي", await db.Customers.Where(c => c.Id == myId).Select(c => c.FullName).SingleAsync());
        }

        string[] own = [$"/api/v1/orders/customers/{myId}", $"/api/v1/customers/{myId}/qr-token", $"/api/v1/customers/{myId}/loyalty-balance", $"/api/v1/customers/{myId}/coupons"];
        var admin = await CreateAuthenticatedClientAsync();
        var forged = CreateAnonymousClient();
        var token = mine.DefaultRequestHeaders.Authorization!.Parameter!;
        forged.DefaultRequestHeaders.Authorization = new("Bearer", (token[0] == 'A' ? 'B' : 'A') + token[1..]);
        foreach (var url in own.Append($"/api/v1/orders/{orderId}/customer-view"))
        {
            Assert.Equal(HttpStatusCode.OK, (await mine.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await CreateAnonymousClient().GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await forged.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync(url)).StatusCode);
        }

        foreach (var url in own) Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/orders/{orderId}/customer-view")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/api/v1/orders/{orderId}/rate", new { Rating = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync("/api/v1/complaints", new { OrderId = orderId, Text = "مش طلبي" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await mine.PostAsJsonAsync("/api/v1/complaints", new { OrderId = orderId, Text = "تأخر" })).StatusCode);

        // والعكس: توكن الزبون ما بيفتح شي للموظفين.
        foreach (var url in new[] { "/api/v1/orders", "/api/v1/customers", "/api/v1/branches", $"/api/v1/orders/{orderId}" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await mine.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task مسح_باركود_الزبون_محمي_بصلاحية_Sales_Create_401_بلا_توكن()
    {
        var client = CreateAnonymousClient();
        var response = await client.PostAsJsonAsync("/api/v1/customers/resolve-qr", new { QrToken = "x" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
