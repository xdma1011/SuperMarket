using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Users;

[Collection(DatabaseCollection.Name)]
public sealed class UserEndpointsAuthTests : IntegrationTestBase
{
    public UserEndpointsAuthTests(DatabaseFixture fixture) : base(fixture) { }

    [Fact]
    public async Task مجموعة_المستخدمين_محمية_401_بلا_توكن_ومسموحة_بتوكن_صحيح()
    {
        var anonymous = CreateAnonymousClient();
        var anonymousResponse = await anonymous.GetAsync("/api/v1/users");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        var authenticated = await CreateAuthenticatedClientAsync();
        var authenticatedResponse = await authenticated.GetAsync("/api/v1/users");
        Assert.Equal(HttpStatusCode.OK, authenticatedResponse.StatusCode);
    }

    [Fact]
    public async Task كاشير_بلا_صلاحية_Users_Manage_يُرفض_بـ403()
    {
        var (_, username) = await UsersTestDataHelper.CreateUserWithRoleReturningUsernameAsync(
            Fixture.Factory.Services, Fixture.TestBranchId, UsersTestDataHelper.CashierRoleId, "cashier.usersendpoint.test");

        var cashierClient = await LoginHelper.LoginAsAsync(Fixture, username, UsersTestDataHelper.DefaultPassword);

        var response = await cashierClient.GetAsync("/api/v1/users");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task كلمة_سر_المستخدم_الجديد_ست_خانات_على_الأقل()
    {
        var admin = await CreateAuthenticatedClientAsync();
        Task<HttpResponseMessage> Create(string username, string password) => admin.PostAsJsonAsync("/api/v1/users", new
        {
            fullName = "موظف", username, email = $"{username}@local.test", password, roleId = UsersTestDataHelper.CashierRoleId, branchId = Fixture.TestBranchId
        });

        // المستخدمين بيضلوا بين التشغيلات (Respawn ما بيمسحهم): اسم ثابت بيوقع تاني مرة.
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var tooShort = await Create($"short.{suffix}", "12345");
        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
        Assert.Contains("6 خانات", await tooShort.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, (await Create($"ok.{suffix}", "123456")).StatusCode);
    }
}
