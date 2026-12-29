using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using SupermarketSystem.IntegrationTests.Common;
using Xunit;

namespace SupermarketSystem.IntegrationTests.AdminWebHosting;

/// <summary>لوحة الإدارة والـAPI من عنوان واحد (28/12/2026).</summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminWebHostingTests : IntegrationTestBase
{
    private const string Page = "<html>admin-panel</html>";

    public AdminWebHostingTests(DatabaseFixture fixture) : base(fixture) { }

    private WebApplicationFactory<Program> CreateSite()
    {
        var root = Directory.CreateTempSubdirectory("adminweb").FullName;
        File.WriteAllText(Path.Combine(root, "index.html"), Page);
        File.WriteAllText(Path.Combine(root, "main.js"), "1");
        return Fixture.Factory.WithWebHostBuilder(b => b.UseWebRoot(root));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/sales")]
    [InlineData("/purchases/drafts")]
    public async Task صفحات_اللوحة_بتفتح_للزائر_من_نفس_عنوان_السيرفر(string path)
    {
        await using var site = CreateSite();
        var response = await site.CreateClient().GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Page, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl!.NoCache);
    }

    [Fact]
    public async Task مسارات_السيرفر_بتضل_محمية_وما_بترجع_صفحة_اللوحة()
    {
        await using var site = CreateSite();
        var client = site.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/main.js")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/partners")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/branches")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/no-such-thing")).StatusCode);
        // ملف ناقص = خطأ (401 من سياسة الدخول العامة)، مش صفحة اللوحة مكان ملف JavaScript.
        Assert.False((await client.GetAsync("/missing.js")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/swagger/v1/swagger.json")).StatusCode);
    }

    [Fact]
    public async Task بلا_ملفات_اللوحة_السيرفر_زي_قبل()
    {
        var response = await CreateAnonymousClient().GetAsync("/sales");
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }
}
