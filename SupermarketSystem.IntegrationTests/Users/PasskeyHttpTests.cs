using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SupermarketSystem.IntegrationTests.Common;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Users;

/// <summary>دخول بالبصمة: جهاز وهمي بيوقّع زي المتصفح بالضبط، وكل محاولة تزوير لازم تنرفض.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class PasskeyHttpTests : IntegrationTestBase
{
    private const string Origin = "http://localhost:4200";

    public PasskeyHttpTests(DatabaseFixture fixture) : base(fixture) { }

    private sealed class FakeDevice : IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly byte[] _id = RandomNumberGenerator.GetBytes(32);
        public uint Counter { get; set; }
        public string Id => Base64Url.EncodeToString(_id);

        private static string ClientData(string type, string challenge, string origin) =>
            JsonSerializer.Serialize(new { type, challenge, origin, crossOrigin = false });

        private byte[] AuthData(byte flags, bool attested, string rpId = "localhost")
        {
            using var ms = new MemoryStream();
            ms.Write(SHA256.HashData(Encoding.UTF8.GetBytes(rpId)));
            ms.WriteByte(flags);
            var counter = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(counter, Counter);
            ms.Write(counter);
            if (attested)
            {
                ms.Write(new byte[16]);
                ms.Write([0, (byte)_id.Length]);
                ms.Write(_id);
            }

            return ms.ToArray();
        }

        public object Register(string challenge, string origin = Origin) => new
        {
            challenge, credentialId = Id, publicKey = Base64Url.EncodeToString(_key.ExportSubjectPublicKeyInfo()), algorithm = -7,
            clientDataJson = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(ClientData("webauthn.create", challenge, origin))),
            authenticatorData = Base64Url.EncodeToString(AuthData(0x45, true)), deviceName = "تلفون المدير"
        };

        public object Login(string challenge, string origin = Origin, byte flags = 0x05, string type = "webauthn.get", string? signedChallenge = null, string rpId = "localhost")
        {
            Counter++;
            var client = Encoding.UTF8.GetBytes(ClientData(type, signedChallenge ?? challenge, origin));
            var auth = AuthData(flags, false, rpId);
            var signature = _key.SignData([.. auth, .. SHA256.HashData(client)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            return new
            {
                challenge, credentialId = Id, clientDataJson = Base64Url.EncodeToString(client),
                authenticatorData = Base64Url.EncodeToString(auth), signature = Base64Url.EncodeToString(signature), branchId = (Guid?)null
            };
        }

        public void Dispose() => _key.Dispose();
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    private async Task<(HttpClient Client, string Username)> AssistantAsync()
    {
        var (_, username) = await UsersTestDataHelper.CreateUserWithRoleReturningUsernameAsync(
            Fixture.Factory.Services, Fixture.TestBranchId, UsersTestDataHelper.AssistantAdminRoleId, "passkey");
        return (await LoginHelper.LoginAsAsync(Fixture, username, UsersTestDataHelper.DefaultPassword), username);
    }

    private static async Task<string> RegistrationChallengeAsync(HttpClient client) =>
        (await JsonAsync(await client.PostAsJsonAsync("/api/v1/auth/passkeys/options", new { password = UsersTestDataHelper.DefaultPassword })))
        .GetProperty("challenge").GetString()!;

    private async Task<HttpResponseMessage> LoginAsync(FakeDevice device, Func<string, object>? body = null)
    {
        var client = CreateAnonymousClient();
        var challenge = (await JsonAsync(await client.PostAsync("/api/v1/auth/passkeys/login/options", null))).GetProperty("challenge").GetString()!;
        return await client.PostAsJsonAsync("/api/v1/auth/passkeys/login", (body ?? (c => device.Login(c)))(challenge));
    }

    [Fact]
    public async Task تفعيل_ودخول_بالبصمة_بيعطي_جلسة_شغالة_وتغيير_كلمة_السر_بيوقفها()
    {
        var (client, _) = await AssistantAsync();
        using var device = new FakeDevice();
        Assert.Equal(HttpStatusCode.Forbidden, (await LoginAsync(device)).StatusCode);

        var wrong = await client.PostAsJsonAsync("/api/v1/auth/passkeys/options", new { password = "غلط" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        await JsonAsync(await client.PostAsJsonAsync("/api/v1/auth/passkeys", device.Register(await RegistrationChallengeAsync(client))));

        var login = await JsonAsync(await LoginAsync(device));
        var phone = CreateAnonymousClient();
        phone.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.GetProperty("accessToken").GetString());
        var mine = await JsonAsync(await phone.GetAsync("/api/v1/auth/passkeys"));
        Assert.Equal("تلفون المدير", Assert.Single(mine.EnumerateArray()).GetProperty("deviceName").GetString());
        Assert.Equal(Fixture.TestBranchId, login.GetProperty("branchId").GetGuid());

        (await phone.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = UsersTestDataHelper.DefaultPassword, newPassword = "New_P@ss_987" }))
            .EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await LoginAsync(device)).StatusCode);
    }

    [Fact]
    public async Task كل_محاولات_التزوير_مرفوضة()
    {
        var (client, _) = await AssistantAsync();
        using var device = new FakeDevice();
        using var thief = new FakeDevice();

        // تفعيل: موقع غريب، أو تحدّي مستخدم تاني، أو نفس التحدّي مرتين.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/v1/auth/passkeys", device.Register(await RegistrationChallengeAsync(client), "https://evil.example"))).StatusCode);
        var (other, _) = await AssistantAsync();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/v1/auth/passkeys", device.Register(await RegistrationChallengeAsync(other)))).StatusCode);
        var challenge = await RegistrationChallengeAsync(client);
        await JsonAsync(await client.PostAsJsonAsync("/api/v1/auth/passkeys", device.Register(challenge)));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/auth/passkeys", thief.Register(challenge))).StatusCode);

        // دخول: موقع غريب، بلا تأكيد بصمة، نوع غلط، تحدّي مش إله، عنوان موقع غلط ببيانات الجهاز، ومفتاح تاني بنفس المعرّف.
        Func<string, object>[] forged =
        [
            c => device.Login(c, origin: "https://evil.example"),
            c => device.Login(c, flags: 0x01),
            c => device.Login(c, type: "webauthn.create"),
            c => device.Login(c, signedChallenge: "AAAA"),
            c => device.Login(c, rpId: "evil.example"),
            c => JsonSerializer.SerializeToNode(thief.Login(c)) is { } node && Swap(node, device.Id) ? node : throw new InvalidOperationException(),
            _ => device.Login("not-issued"),
        ];
        for (var i = 0; i < forged.Length; i++)
        {
            Assert.True((await LoginAsync(device, forged[i])).StatusCode == HttpStatusCode.Forbidden, $"تزوير رقم {i} مرق");
        }

        // نفس الرد مرتين، وعدّاد راجع لورا (نسخة من المفتاح).
        object? sent = null;
        await JsonAsync(await LoginAsync(device, c => sent = device.Login(c)));
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAnonymousClient().PostAsJsonAsync("/api/v1/auth/passkeys/login", sent)).StatusCode);
        device.Counter = 0;
        Assert.Equal(HttpStatusCode.Forbidden, (await LoginAsync(device)).StatusCode);

        // الحذف لصاحبه بس.
        device.Counter = 100;
        var login = await JsonAsync(await LoginAsync(device));
        var owner = CreateAnonymousClient();
        owner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.GetProperty("accessToken").GetString());
        var id = (await JsonAsync(await owner.GetAsync("/api/v1/auth/passkeys")))[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/v1/auth/passkeys/{id}")).StatusCode);
        Assert.True((await owner.DeleteAsync($"/api/v1/auth/passkeys/{id}")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await LoginAsync(device)).StatusCode);
    }

    private static bool Swap(System.Text.Json.Nodes.JsonNode node, string id)
    {
        node["credentialId"] = id;
        return true;
    }
}
